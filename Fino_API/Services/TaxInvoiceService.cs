using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Helpers;
using FintechApp.Interfaces.Repositories;
using FintechApp.Interfaces.Services;
using FintechApp.Requests.TaxEngine;
using FintechApp.Requests.TaxInvoice;
using FintechApp.Responses.TaxEngine;
using FintechApp.Responses.TaxInvoice;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Services
{
    /// <summary>
    /// See <see cref="ITaxInvoiceService"/>.
    ///
    /// The engine decides the tax; this decides WHAT gets a document and WHO it is addressed to.
    /// It never computes a rate itself.
    /// </summary>
    public class TaxInvoiceService : ITaxInvoiceService
    {

        private readonly ApplicationDbContext _context;
        private readonly ITaxEngineService _engine;
        private readonly ITaxDocumentNumberService _numbers;
        private readonly ITaxConfigurationRepository _config;

        private readonly IPartyStateResolver _partyStates;

        public TaxInvoiceService(ApplicationDbContext context, ITaxEngineService engine,
                                 ITaxDocumentNumberService numbers, ITaxConfigurationRepository config,
                                 IPartyStateResolver partyStates)
        {
            _context = context;
            _engine = engine;
            _numbers = numbers;
            _config = config;
            _partyStates = partyStates;
        }

        // ── Wallet top-ups ──────────────────────────────────────────────────────────────

        /// <summary>
        /// The install's standing answer to "how should we invoice top-ups", from the Key Setting.
        ///
        /// A settings read that fails returns AUTO — the shipped behaviour — rather than throwing:
        /// a month should not go uninvoiced because a settings row could not be read, and AUTO is
        /// exactly what the system did before anybody was asked.
        /// </summary>
        private async Task<string> ResolveConsolidationSetting()
        {
            try
            {
                var row = await _context.SettingMasters.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Key == InvoiceConsolidation.SettingKey && !s.IsDeleted);
                return row == null ? InvoiceConsolidation.Auto : InvoiceConsolidation.Normalise(row.Value);
            }
            catch
            {
                return InvoiceConsolidation.Auto;
            }
        }

        /// <summary>
        /// One successful credit into a party's wallet. A named shape rather than an anonymous
        /// one because the batches below are built in a switch, and a switch cannot produce an
        /// anonymous type from more than one arm.
        /// </summary>
        private sealed record TopUpRow(
            int FundTransactionID, int ReceiverID, int WalletID, decimal Amount, DateTime DateTime, string Status);

        public async Task<InvoiceGenerationResult> GenerateWalletTopUpInvoices(InvoiceGenerationRequest request)
        {
            var result = NewResult(request);
            DateTime periodStart = request.PeriodFrom.Date;  // not "from": that is a C# query keyword
            DateTime periodEnd = request.PeriodTo.Date.AddDays(1);

            // How many documents a party's top-ups become. Resolved once, here, so every party in
            // the run is grouped the same way: an explicit choice on the request wins, otherwise
            // the install's standing answer, otherwise the shipped per-registration rule.
            string requestedConsolidation = InvoiceConsolidation.Normalise(request.Consolidation);
            if (string.IsNullOrWhiteSpace(request.Consolidation))
                requestedConsolidation = await ResolveConsolidationSetting();

            var grossWallets = await ResolveGrossBasisWallets(request.PeriodTo, result.Warnings);
            if (grossWallets.Count == 0)
            {
                result.Warnings.Add("No wallet qualifies for gross top-up invoicing, so nothing was generated here. "
                                  + "Commission and charge revenue is invoiced by GenerateCommissionInvoices instead.");
                return result;
            }

            // Successful credits INTO a non-admin party. A credit to the admin is funding coming
            // in, not a supply going out.
            var topUps = await (from f in _context.FundTransactions.AsNoTracking()
                                join u in _context.UserMasters.AsNoTracking() on f.ReceiverID equals u.UserMasterID
                                where !f.IsDeleted
                                   && f.DateTime >= periodStart && f.DateTime < periodEnd
                                   && grossWallets.Contains(f.WalletID)
                                   && u.UserTypeID != UserTypeCode.Admin
                                   && (request.OnlyPartyUserID == 0 || f.ReceiverID == request.OnlyPartyUserID)
                                select new TopUpRow(f.FundTransactionID, f.ReceiverID, f.WalletID, f.Amount, f.DateTime, f.Status))
                               .ToListAsync();

            topUps = topUps.Where(t => string.Equals(t.Status, StatusType.Success, StringComparison.OrdinalIgnoreCase)).ToList();
            if (topUps.Count == 0) return result;

            // A credit to an exchange partner is ALSO a wallet top-up, so without this both this
            // generator and the exchange path would claim the same movement. The unique index
            // would stop the duplicate, but whichever ran first would own it — and if this one
            // won, the supply would be billed as an ordinary B2C sale while its exchange leg sat
            // awaiting a document that could never be raised, because its source was spent.
            // Exchange supplies belong to IExchangeLegService, which links the document to the leg.
            var exchangePartners = (await _context.PartyTaxProfiles.AsNoTracking()
                .Where(p => !p.IsDeleted && p.IsExchangePartner)
                .Select(p => p.UserID).ToListAsync()).ToHashSet();

            if (exchangePartners.Count > 0)
            {
                int before = topUps.Count;
                topUps = topUps.Where(t => !exchangePartners.Contains(t.ReceiverID)).ToList();
                int handedOver = before - topUps.Count;
                if (handedOver > 0)
                    result.Warnings.Add($"{handedOver} credit(s) to exchange partner(s) were left to the exchange "
                                      + "register, which invoices them against their leg. They are supplies under "
                                      + "GST s.7(1)(a), not ordinary top-ups.");
            }
            if (topUps.Count == 0) return result;

            var alreadyDone = await InvoicedFundTransactionIds(topUps.Select(t => t.FundTransactionID).ToList());
            var pending = topUps.Where(t => !alreadyDone.Contains(t.FundTransactionID)).ToList();
            result.SkippedAlreadyInvoiced += topUps.Count - pending.Count;
            if (pending.Count == 0) return result;

            // A wallet serves several services; the invoice needs one to carry the SAC, so take
            // the lowest-numbered active service mapped to it. They all resolve to GROSS or the
            // wallet would not have qualified above, so the SAC is the only thing at stake.
            var walletService = await WalletRepresentativeService();

            foreach (var partyGroup in pending.GroupBy(t => t.ReceiverID))
            {
                var party = await LoadParty(partyGroup.Key);
                if (party == null)
                {
                    result.SkippedUnresolved += partyGroup.Count();
                    result.Warnings.Add($"User {partyGroup.Key} not found; {partyGroup.Count()} top-up(s) not invoiced.");
                    continue;
                }

                // How many documents this party's top-ups become. AUTO is the shipped rule:
                // registered buyers get one per top-up (they match it line by line against their
                // own purchase register), unregistered get one per day (what GST contemplates for
                // B2C, and what stops a busy counter producing forty documents a day).
                string grouping = InvoiceConsolidation.Normalise(requestedConsolidation);
                if (grouping == InvoiceConsolidation.Auto)
                    grouping = party.RegistrationStatus == PartyRegistrationStatus.Registered
                        ? InvoiceConsolidation.Transaction
                        : InvoiceConsolidation.Daily;

                // A month rolled into one document for a REGISTERED buyer is defensible only as a
                // continuous supply (s.31(5)). That may well be the right reading for a wallet a
                // distributor funds all month, but it is a position the business is taking rather
                // than arithmetic, so it is stated on the run instead of passing silently.
                if (grouping == InvoiceConsolidation.Monthly
                    && party.RegistrationStatus == PartyRegistrationStatus.Registered)
                    result.Warnings.Add(
                        $"{party.Name} (user {party.UserID}) is REGISTERED and is being invoiced once for the whole "
                      + "period. That is a continuous-supply treatment (s.31(5)); if their wallet top-ups are "
                      + "discrete supplies, they need an invoice each and this party should be set to per-transaction.");

                bool consolidate = grouping != InvoiceConsolidation.Transaction;

                var batches = grouping switch
                {
                    // One document for the whole period, dated its last day — the month-end
                    // invoice most people mean by "monthly billing".
                    InvoiceConsolidation.Monthly =>
                        new List<(DateTime Date, List<TopUpRow> Items)>
                        {
                            (request.PeriodTo.Date, partyGroup.ToList()),
                        },
                    InvoiceConsolidation.Daily =>
                        partyGroup.GroupBy(t => t.DateTime.Date)
                                  .Select(g => (Date: g.Key, Items: g.ToList())).ToList(),
                    _ => partyGroup.Select(t => (Date: t.DateTime.Date, Items: new List<TopUpRow> { t })).ToList(),
                };

                foreach (var batch in batches)
                {
                    int serviceId = walletService.TryGetValue(batch.Items[0].WalletID, out int s) ? s : 0;
                    decimal gross = batch.Items.Sum(i => i.Amount);

                    var tax = await _engine.Resolve(new TaxResolutionContext
                    {
                        Direction = TaxDirection.Sale,
                        ServiceID = serviceId,
                        PartyUserID = party.UserID,
                        UserTypeID = party.UserTypeID,
                        PartyRegistrationStatus = party.RegistrationStatus,
                        TransactionDate = batch.Date,
                        GrossValue = gross,
                        // A wallet top-up is collected inclusive of tax: the retailer pays
                        // Rs 10,000 and gets Rs 10,000 of balance, exactly as Ezytm charged
                        // Rs 5,50,000 for Rs 5,50,000 of talktime.
                        IsTaxInclusive = true,
                        SupplierStateCode = request.SupplierStateCode,
                        PlaceOfSupplyStateCode = party.StateCode,
                    });

                    if (!string.Equals(tax.BillingBasis, BillingBasis.Gross, StringComparison.OrdinalIgnoreCase))
                    {
                        result.SkippedUnresolved += batch.Items.Count;
                        result.Warnings.Add($"Service {serviceId} on wallet {batch.Items[0].WalletID} resolved to "
                                          + $"'{tax.BillingBasis}', not GROSS, so {batch.Items.Count} top-up(s) for "
                                          + $"party {party.UserID} were not invoiced. {tax.Warning}");
                        continue;
                    }

                    await WriteDocument(request, result, party, tax, serviceId, batch.Date, consolidate,
                        documentType: DocumentTypeFor(tax),
                        // The line has to say what period it covers, because that is the whole
                        // difference between the three groupings on the face of the document.
                        description: grouping switch
                        {
                            InvoiceConsolidation.Monthly =>
                                $"Wallet top-ups, {request.PeriodFrom:dd-MMM-yyyy} to {request.PeriodTo:dd-MMM-yyyy}"
                                + $" ({batch.Items.Count} top-up{(batch.Items.Count == 1 ? "" : "s")})",
                            InvoiceConsolidation.Daily =>
                                $"Wallet top-ups, {batch.Date:dd-MMM-yyyy}",
                            _ => "Wallet top-up",
                        },
                        sources: batch.Items.Select(i => (TxnId: 0, FundId: i.FundTransactionID, i.DateTime,
                                                          Reference: string.Empty, Gross: i.Amount)).ToList());
                }
            }

            return result;
        }

        // ── Commission and charge ───────────────────────────────────────────────────────

        public async Task<InvoiceGenerationResult> GenerateCommissionInvoices(InvoiceGenerationRequest request)
        {
            var result = NewResult(request);
            DateTime periodStart = request.PeriodFrom.Date;  // not "from": that is a C# query keyword
            DateTime periodEnd = request.PeriodTo.Date.AddDays(1);

            var txns = await _context.TransactionMasters.AsNoTracking()
                .Where(t => !t.IsDeleted
                         && t.DateTime >= periodStart && t.DateTime < periodEnd
                         && (request.OnlyPartyUserID == 0 || t.UserID == request.OnlyPartyUserID))
                .Select(t => new
                {
                    t.TransactionMasterID, t.UserID, t.ServiceID, t.OperatorID, t.ProviderID,
                    t.Amount, t.AdminCommission, t.AdminGST, t.ProviderCommission, t.Status, t.DateTime, t.ReferenceNo,
                    t.NetCommission, t.RetailerTotalCharge, t.RetailerBaseCharge, t.RetailerGST,
                })
                .ToListAsync();

            txns = txns.Where(t => string.Equals(t.Status, StatusType.Success, StringComparison.OrdinalIgnoreCase)).ToList();
            if (txns.Count == 0) return result;

            var alreadyDone = await InvoicedTransactionIds(txns.Select(t => t.TransactionMasterID).ToList());
            var pending = txns.Where(t => !alreadyDone.Contains(t.TransactionMasterID)).ToList();
            result.SkippedAlreadyInvoiced += txns.Count - pending.Count;
            if (pending.Count == 0) return result;

            // One document per party per service for the period. Per service, not just per party,
            // because the SAC and the rate belong to the service and a single line cannot carry two.
            foreach (var group in pending.GroupBy(t => new { t.UserID, t.ServiceID }))
            {
                var party = await LoadParty(group.Key.UserID);
                if (party == null)
                {
                    result.SkippedUnresolved += group.Count();
                    result.Warnings.Add($"User {group.Key.UserID} not found; {group.Count()} transaction(s) not invoiced.");
                    continue;
                }

                decimal gross = group.Sum(t => t.Amount);
                // What WE charge this party. ProviderCommission is money the provider pays US and
                // is a different document to a different counterparty — see the note in the
                // service's remark below; it is deliberately not mixed in here.
                decimal ourCharge = group.Sum(t => t.AdminCommission + t.AdminGST);

                // CHARGE basis (DMT, payout, verification): the supply is the fee THIS party paid
                // per transaction — the charge debited from their wallet, GST included. It used to
                // be AdminCommission + AdminGST, which is the admin's margin after the provider's
                // own charge (e.g. ₹13 charged, ₹12.52 paid to the provider, ₹0.48 margin), so a
                // month of ₹4,566.60 in charges was invoiced as ₹26.05.
                //
                // Each settled transaction already carries the charge split the retailer was
                // shown (RetailerBaseCharge + RetailerGST = RetailerTotalCharge, negative = paid).
                // A transaction from before that stamp falls back to its net debit (a negative
                // NetCommission is a charge, GST-inclusive).
                decimal ChargePaid(decimal total, decimal net) =>
                    total < 0m ? -total : (net < 0m ? -net : 0m);
                decimal chargeGross = group.Sum(t => ChargePaid(t.RetailerTotalCharge, t.NetCommission));
                bool allStamped = group.All(t => t.RetailerTotalCharge >= 0m && t.NetCommission >= 0m
                                              || (t.RetailerTotalCharge < 0m && t.RetailerBaseCharge < 0m));
                decimal stampedBase = group.Where(t => t.RetailerTotalCharge < 0m).Sum(t => -t.RetailerBaseCharge);
                decimal stampedGst = group.Where(t => t.RetailerTotalCharge < 0m).Sum(t => -t.RetailerGST);

                var tax = await _engine.Resolve(new TaxResolutionContext
                {
                    Direction = TaxDirection.Sale,
                    ServiceID = group.Key.ServiceID,
                    PartyUserID = party.UserID,
                    UserTypeID = party.UserTypeID,
                    PartyRegistrationStatus = party.RegistrationStatus,
                    TransactionDate = request.PeriodTo.Date,
                    GrossValue = gross,
                    CommissionValue = ourCharge,
                    ChargeValue = chargeGross,
                    // A per-transaction charge is deducted from the wallet inclusive of tax, the
                    // same way a top-up is collected inclusive of it.
                    IsTaxInclusive = true,
                    SupplierStateCode = request.SupplierStateCode,
                    PlaceOfSupplyStateCode = party.StateCode,
                });

                // GROSS belongs to the top-up generator; invoicing it here as well would bill the
                // same throughput twice.
                if (string.Equals(tax.BillingBasis, BillingBasis.Gross, StringComparison.OrdinalIgnoreCase))
                {
                    result.SkippedAlreadyInvoiced += group.Count();
                    continue;
                }

                // Print the split each transaction was actually settled at, so the invoice agrees
                // with the retailer's own ledger to the paisa (the engine backing 18% out of the
                // month's total lands a few paise away from the sum of per-transaction splits).
                Dictionary<int, (decimal Taxable, decimal Tax)>? perTxn = null;
                if (string.Equals(tax.BillingBasis, BillingBasis.Charge, StringComparison.OrdinalIgnoreCase)
                    && allStamped && stampedBase > 0m && tax.TotalTax > 0m)
                {
                    ApplyStampedSplit(tax, Math.Round(stampedBase, 2), Math.Round(stampedGst, 2), Math.Round(chargeGross, 2));
                    perTxn = group.ToDictionary(t => t.TransactionMasterID,
                        t => t.RetailerTotalCharge < 0m
                            ? (Math.Round(-t.RetailerBaseCharge, 2), Math.Round(-t.RetailerGST, 2))
                            : (0m, 0m));
                }

                if (tax.TaxableValue <= 0m)
                {
                    result.SkippedUnresolved += group.Count();
                    result.Warnings.Add($"Service {group.Key.ServiceID} for party {party.UserID}: nothing to bill "
                                      + $"(basis {tax.BillingBasis}, taxable 0 from {group.Count()} transaction(s)). "
                                      + "No charge was levied on these transactions (a charge-basis service bills the fee the party paid; a commission-basis one bills AdminCommission).");
                    continue;
                }

                await WriteDocument(request, result, party, tax, group.Key.ServiceID, request.PeriodTo.Date,
                    consolidated: true,
                    documentType: DocumentTypeFor(tax),
                    description: $"{tax.BillingBasis.ToLowerInvariant()} for {request.PeriodFrom:dd-MMM} to {request.PeriodTo:dd-MMM-yyyy}",
                    sources: group.Select(t => (TxnId: t.TransactionMasterID, FundId: 0, t.DateTime,
                                                Reference: t.ReferenceNo ?? string.Empty, Gross: t.Amount)).ToList(),
                    perTransaction: perTxn);
            }

            return result;
        }

        /// <summary>
        /// Replace the engine's back-calculated figures with the sum of the per-transaction
        /// splits, keeping the engine's decision on WHICH tax applies (CGST+SGST or IGST) and its
        /// rate. Any paisa left between total and base+tax becomes the round-off, as before.
        /// </summary>
        private static void ApplyStampedSplit(TaxResolutionResult tax, decimal taxable, decimal gst, decimal total)
        {
            tax.TaxableValue = taxable;
            if (tax.IGSTRate > 0m || tax.IGSTAmount > 0m)
            {
                tax.IGSTAmount = gst;
                tax.CGSTAmount = 0m;
                tax.SGSTAmount = 0m;
            }
            else
            {
                tax.CGSTAmount = Math.Round(gst / 2m, 2);
                tax.SGSTAmount = gst - tax.CGSTAmount;
                tax.IGSTAmount = 0m;
            }
            tax.TotalTax = Math.Round(tax.CGSTAmount + tax.SGSTAmount + tax.IGSTAmount + tax.CessAmount, 2);
            tax.RoundOff = Math.Round(total - taxable - tax.TotalTax, 2);
            tax.InvoiceValue = Math.Round(taxable + tax.TotalTax + tax.RoundOff, 2);
        }

        // ── Shared ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Which document a supply needs.
        ///
        /// An exempt or non-GST supply cannot go on a tax invoice — there is no tax to show — so it
        /// takes a bill of supply, on its own series. The turnover is still reported either way;
        /// only the document and the series differ.
        /// </summary>
        private static string DocumentTypeFor(TaxResolutionResult tax) =>
            tax.BillingBasis.Equals(BillingBasis.Exempt, StringComparison.OrdinalIgnoreCase)
            || tax.BillingBasis.Equals(BillingBasis.NonGst, StringComparison.OrdinalIgnoreCase)
                ? TaxDocumentType.BillOfSupply
                : TaxDocumentType.TaxInvoice;

        private static InvoiceGenerationResult NewResult(InvoiceGenerationRequest r) => new()
        {
            DryRun = r.DryRun,
            PeriodFrom = r.PeriodFrom.Date,
            PeriodTo = r.PeriodTo.Date,
        };

        /// <summary>
        /// Which wallets may be invoiced on top-up.
        ///
        /// A wallet qualifies only when EVERY active service mapped to it resolves to GROSS. A
        /// wallet carrying both a gross service and a charge service cannot be invoiced on its
        /// top-up, because the same throughput would then be billed twice — once as the top-up and
        /// again as the charge. That is a configuration problem, not something to average over, so
        /// the wallet is skipped and named.
        /// </summary>
        private async Task<HashSet<int>> ResolveGrossBasisWallets(DateTime asOf, List<string> warnings)
        {
            var qualifying = new HashSet<int>();

            var mappings = await (from m in _context.WalletServiceMappings.AsNoTracking()
                                  join s in _context.ServiceMasters.AsNoTracking() on m.ServiceID equals s.ServiceID
                                  where !m.IsDeleted && !s.IsDeleted && s.IsActive
                                  select new { m.WalletID, m.ServiceID, s.Name }).ToListAsync();

            foreach (var wallet in mappings.GroupBy(m => m.WalletID))
            {
                var nonGross = new List<string>();
                foreach (var m in wallet)
                {
                    var probe = await _engine.Resolve(new TaxResolutionContext
                    {
                        Direction = TaxDirection.Sale,
                        ServiceID = m.ServiceID,
                        TransactionDate = asOf,
                        GrossValue = 0m,
                    });
                    if (!string.Equals(probe.BillingBasis, BillingBasis.Gross, StringComparison.OrdinalIgnoreCase))
                        nonGross.Add($"{m.Name} ({probe.BillingBasis})");
                }

                if (nonGross.Count == 0) qualifying.Add(wallet.Key);
                else
                    warnings.Add($"Wallet {wallet.Key} is not invoiced on top-up: {nonGross.Count} of "
                               + $"{wallet.Count()} mapped services are not GROSS — {string.Join(", ", nonGross.Take(5))}"
                               + (nonGross.Count > 5 ? ", ..." : string.Empty)
                               + ". Billing a mixed wallet on its top-up would charge the same throughput twice. "
                               + "Separate the services onto their own wallets, or invoice this wallet's revenue as commission.");
            }

            return qualifying;
        }

        private async Task<Dictionary<int, int>> WalletRepresentativeService()
        {
            var rows = await (from m in _context.WalletServiceMappings.AsNoTracking()
                              join s in _context.ServiceMasters.AsNoTracking() on m.ServiceID equals s.ServiceID
                              where !m.IsDeleted && !s.IsDeleted && s.IsActive
                              select new { m.WalletID, m.ServiceID }).ToListAsync();
            return rows.GroupBy(r => r.WalletID).ToDictionary(g => g.Key, g => g.Min(x => x.ServiceID));
        }

        /// <summary>
        /// Which of these sources is already carried by a live document.
        ///
        /// "Live" is expressed by the annexure line NOT being soft-deleted, and that is the same
        /// thing the database says: both unique indexes on this table are filtered
        /// <c>WHERE … AND IsDeleted = 0</c>, so one source can have exactly one live line and any
        /// number of withdrawn ones. Releasing a source is therefore soft-deleting its line, which
        /// is what <see cref="ReleaseAnnexureLines"/> does when a document is cancelled.
        ///
        /// Worth stating because the obvious alternative — asking whether the HEADER is cancelled
        /// — looks equivalent and is not: it would let the generator try to re-invoice a source
        /// the unique index still holds, and the insert would fail at the end of the run.
        /// </summary>
        private async Task<HashSet<int>> InvoicedFundTransactionIds(List<int> ids) =>
            (await _context.TaxInvoiceAnnexureLines.AsNoTracking()
                .Where(a => !a.IsDeleted && a.FundTransactionID > 0 && ids.Contains(a.FundTransactionID))
                .Select(a => a.FundTransactionID).ToListAsync()).ToHashSet();

        /// <inheritdoc cref="InvoicedFundTransactionIds"/>
        private async Task<HashSet<int>> InvoicedTransactionIds(List<int> ids) =>
            (await _context.TaxInvoiceAnnexureLines.AsNoTracking()
                .Where(a => !a.IsDeleted && a.TransactionMasterID > 0 && ids.Contains(a.TransactionMasterID))
                .Select(a => a.TransactionMasterID).ToListAsync()).ToHashSet();

        private sealed class PartyInfo
        {
            public int UserID { get; init; }
            public int UserTypeID { get; init; }
            public string Name { get; init; } = string.Empty;
            public string GSTIN { get; init; } = string.Empty;
            public string RegistrationStatus { get; init; } = string.Empty;
            public string StateCode { get; init; } = string.Empty;
        }

        /// <summary>
        /// The party's billing identity. The tax profile wins where one exists, because that is
        /// the verified record; UserMaster's own fields are what onboarding typed in and nothing
        /// there says whether anybody checked them.
        /// </summary>
        private async Task<PartyInfo?> LoadParty(int userId)
        {
            var user = await _context.UserMasters.AsNoTracking()
                .Where(u => u.UserMasterID == userId)
                .Select(u => new { u.UserMasterID, u.UserTypeID, u.FirmName, u.PersonName, u.GSTNo, u.BusinessGSTStateCode })
                .FirstOrDefaultAsync();
            if (user == null) return null;

            var profile = await _config.GetPartyTaxProfile(userId);

            string gstin = !string.IsNullOrWhiteSpace(profile?.GSTIN) ? profile!.GSTIN.Trim()
                         : (user.GSTNo ?? string.Empty).Trim();

            string status = !string.IsNullOrWhiteSpace(profile?.RegistrationStatus)
                ? profile!.RegistrationStatus.Trim().ToUpperInvariant()
                // No profile yet, so fall back to whether a GSTIN is even present. Unregistered is
                // the safe reading: it routes the turnover to B2C rather than claiming a party is
                // registered on the strength of a string nobody verified.
                : (gstin.Length == 15 ? PartyRegistrationStatus.Registered : PartyRegistrationStatus.Unregistered);

            string state = await _partyStates.Resolve(userId, profile, gstin, user.BusinessGSTStateCode);

            return new PartyInfo
            {
                UserID = user.UserMasterID,
                UserTypeID = user.UserTypeID ?? 0,
                Name = !string.IsNullOrWhiteSpace(user.FirmName) ? user.FirmName : (user.PersonName ?? string.Empty),
                GSTIN = gstin,
                RegistrationStatus = status,
                // NOT PadLeft'd. An empty state used to become the string "00", which looks like a
                // real code, is never equal to the supplier's, and therefore sent every supply to
                // IGST instead of CGST + SGST — and is rejected outright by the portal. Empty has
                // to stay empty so the engine's own "no place of supply" path can warn and fall
                // back to intra-state. PartyStateResolver pads a SHORT code ("7" → "07"); it never
                // invents one.
                StateCode = state,
            };
        }

        // ── Exchange legs ───────────────────────────────────────────────────────────────

        public async Task<(GeneratedDocument? Document, string FailureMessage)> IssueExchangeLegInvoice(
            int exchangePartnerLegID, InvoiceGenerationRequest request)
        {
            var leg = await _context.ExchangePartnerLegs
                .FirstOrDefaultAsync(l => l.ExchangePartnerLegID == exchangePartnerLegID && !l.IsDeleted);
            if (leg == null) return (null, $"Exchange leg {exchangePartnerLegID} not found.");

            if (!string.Equals(leg.Direction, ExchangeLegDirection.Outward, StringComparison.OrdinalIgnoreCase))
                return (null, $"Leg {exchangePartnerLegID} is {leg.Direction}. An inward leg is the PARTNER's supply; "
                            + "their invoice has to be obtained and entered, not generated by us.");

            if (leg.TaxInvoiceHeaderID.HasValue)
                return (null, $"Leg {exchangePartnerLegID} already carries document {leg.TaxInvoiceHeaderID}.");

            var party = await LoadParty(leg.PartnerUserID);
            if (party == null) return (null, $"Partner {leg.PartnerUserID} not found.");

            var walletService = await WalletRepresentativeService();
            int serviceId = walletService.TryGetValue(leg.WalletID, out int s) ? s : 0;

            var tax = await _engine.Resolve(new TaxResolutionContext
            {
                Direction = TaxDirection.Sale,
                ServiceID = serviceId,
                PartyUserID = party.UserID,
                UserTypeID = party.UserTypeID,
                PartyRegistrationStatus = party.RegistrationStatus,
                TransactionDate = leg.LegDate.Date,
                GrossValue = leg.Amount,
                // Open market value of the supply, which for a wallet credit is the credited
                // amount, inclusive of tax exactly as an ordinary top-up is.
                IsTaxInclusive = true,
                SupplierStateCode = request.SupplierStateCode,
                PlaceOfSupplyStateCode = party.StateCode,
            });

            var result = NewResult(request);
            var doc = await WriteDocument(request, result, party, tax, serviceId, leg.LegDate.Date,
                consolidated: false,
                documentType: DocumentTypeFor(tax),
                description: $"Exchange supply to {party.Name}, {leg.LegDate:dd-MMM-yyyy}",
                sources: new List<(int, int, DateTime, string, decimal)>
                {
                    (0, leg.FundTransactionID, leg.LegDate, $"EXCH-{leg.ExchangePartnerLegID}", leg.Amount),
                });

            if (doc == null || doc.TaxInvoiceHeaderID == 0)
                return (null, result.Warnings.Count > 0 ? string.Join(" | ", result.Warnings) : "Document was not written.");

            if (!request.DryRun)
            {
                // Link both ways. The header knows it is an exchange supply so a barter can never
                // be read back as an ordinary sale and lose its other half; the leg knows it is
                // settled so the awaiting-document queue clears.
                var header = await _context.TaxInvoiceHeaders.FirstAsync(h => h.TaxInvoiceHeaderID == doc.TaxInvoiceHeaderID);
                header.ExchangePartnerLegID = leg.ExchangePartnerLegID;
                header.UpdatedateTime = DateTime.UtcNow;

                leg.TaxInvoiceHeaderID = doc.TaxInvoiceHeaderID;
                leg.DocumentStatus = ExchangeDocumentStatus.Invoiced;
                leg.UpdatedateTime = DateTime.UtcNow;
                await _context.SaveChangesAsync();
            }

            return (doc, string.Empty);
        }

        // ── Queries ─────────────────────────────────────────────────────────────────────

        public async Task<List<TaxInvoiceHeader>> GetDocuments(DateTime periodFrom, DateTime periodTo,
                                                               string direction, string documentType, int partyUserID)
        {
            DateTime start = periodFrom.Date;
            DateTime end = periodTo.Date.AddDays(1);

            var q = _context.TaxInvoiceHeaders.AsNoTracking()
                .Where(h => !h.IsDeleted && h.DocumentDate >= start && h.DocumentDate < end);

            if (!string.IsNullOrWhiteSpace(direction)) q = q.Where(h => h.Direction == direction);
            if (!string.IsNullOrWhiteSpace(documentType)) q = q.Where(h => h.DocumentType == documentType);
            if (partyUserID > 0) q = q.Where(h => h.PartyUserID == partyUserID);

            return await q.OrderByDescending(h => h.DocumentDate)
                          .ThenByDescending(h => h.TaxInvoiceHeaderID)
                          .ToListAsync();
        }

        public async Task<object?> GetDocument(int taxInvoiceHeaderID)
        {
            var header = await _context.TaxInvoiceHeaders.AsNoTracking()
                .FirstOrDefaultAsync(h => h.TaxInvoiceHeaderID == taxInvoiceHeaderID && !h.IsDeleted);
            if (header == null) return null;

            return new
            {
                Header = header,
                Lines = await _context.TaxInvoiceLines.AsNoTracking()
                    .Where(l => l.TaxInvoiceHeaderID == taxInvoiceHeaderID && !l.IsDeleted)
                    .OrderBy(l => l.LineNo).ToListAsync(),
                Annexure = await _context.TaxInvoiceAnnexureLines.AsNoTracking()
                    .Where(a => a.TaxInvoiceHeaderID == taxInvoiceHeaderID && !a.IsDeleted)
                    .OrderBy(a => a.TransactionDate).ToListAsync(),
                // A provider-commission invoice keeps its bills here instead (commission, GST, TDS per bill).
                ProviderLines = await _context.ProviderInvoiceLines.AsNoTracking()
                    .Where(a => a.TaxInvoiceHeaderID == taxInvoiceHeaderID && !a.IsDeleted)
                    .OrderBy(a => a.TransactionDate).ToListAsync(),
                EInvoice = await _context.EInvoiceLogs.AsNoTracking()
                    .Where(e => e.TaxInvoiceHeaderID == taxInvoiceHeaderID && !e.IsDeleted)
                    .OrderByDescending(e => e.EInvoiceLogID).FirstOrDefaultAsync(),
                CreditNotes = await _context.TaxInvoiceHeaders.AsNoTracking()
                    .Where(h => !h.IsDeleted && h.OriginalInvoiceHeaderID == taxInvoiceHeaderID)
                    .OrderBy(h => h.DocumentDate).ToListAsync(),
            };
        }

        // ── Cancel ──────────────────────────────────────────────────────────────────────

        /// <inheritdoc />
        public async Task<(bool Ok, string Message)> CancelDocument(CancelDocumentRequest request)
        {
            if (request.TaxInvoiceHeaderID <= 0) return (false, "A document is required.");
            string reason = (request.Reason ?? string.Empty).Trim();
            if (reason.Length == 0) return (false, "Say why the document is being cancelled; it is kept on record.");

            var header = await _context.TaxInvoiceHeaders
                .FirstOrDefaultAsync(h => h.TaxInvoiceHeaderID == request.TaxInvoiceHeaderID && !h.IsDeleted);
            if (header == null) return (false, "That document does not exist.");
            if (header.Direction != TaxDirection.Sale) return (false, "Only a sale document can be cancelled here; a purchase bill is corrected on Purchase Invoice.");
            if (header.Status == TaxDocumentStatus.Cancelled) return (false, "This document is already cancelled.");
            if (header.DocumentType == TaxDocumentType.CreditNote) return (false, "A credit note cannot be cancelled; raise a debit note instead.");

            // Once the portal has registered the invoice (IRN) it exists in the government's
            // books; the only lawful reversal is a credit note.
            bool registered = await _context.EInvoiceLogs.AsNoTracking()
                .AnyAsync(e => e.TaxInvoiceHeaderID == header.TaxInvoiceHeaderID && !e.IsDeleted && e.IRN != string.Empty && e.IRN != null);
            if (registered) return (false, "This invoice already has an IRN from the portal, so it cannot be cancelled — issue a credit note against it.");
            bool credited = await _context.TaxInvoiceHeaders.AsNoTracking()
                .AnyAsync(h => !h.IsDeleted && h.OriginalInvoiceHeaderID == header.TaxInvoiceHeaderID && h.Status != TaxDocumentStatus.Cancelled);
            if (credited) return (false, "A credit note already stands against this document; it cannot also be cancelled.");

            string originalNo = header.DocumentNo;
            bool numberReleased = false;

            await using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                await DocumentCancellation.Cancel(_context, new[] { header }, $"Cancelled: {reason} (was {originalNo})");

                // The number stays on record under a DEL- prefix — GSTR-1 table 13 still counts it
                // as issued-and-cancelled (Gstr1Service strips the prefix) — and the plain number
                // is freed from the unique index. When it was the LAST number the series issued,
                // the counter is handed it back, so the next document reuses it rather than
                // leaving a hole in the sequence.
                header.DocumentNo = $"DEL-{originalNo}";

                int slash = originalNo.LastIndexOf('/');
                if (slash > 0 && int.TryParse(originalNo[(slash + 1)..], out int n) && n > 0)
                {
                    string fy = _numbers.FinancialYearOf(header.DocumentDate);
                    var series = header.TaxDocumentSeriesID.HasValue
                        ? await _context.TaxDocumentSeries.FirstOrDefaultAsync(s => s.TaxDocumentSeriesID == header.TaxDocumentSeriesID.Value && !s.IsDeleted)
                        : await _context.TaxDocumentSeries.FirstOrDefaultAsync(s => !s.IsDeleted && s.IsActive
                            && s.SeriesCode == TaxDocumentSeriesCode.For(header.DocumentType)
                            && s.CompanyGSTIN == header.CompanyGSTIN && s.FinancialYear == fy);
                    if (series != null && series.CurrentNumber == n)
                    {
                        bool laterExists = await _context.TaxInvoiceHeaders.AsNoTracking()
                            .AnyAsync(h => !h.IsDeleted && h.TaxInvoiceHeaderID != header.TaxInvoiceHeaderID
                                        && h.CompanyGSTIN == header.CompanyGSTIN && h.DocumentType == header.DocumentType
                                        && h.DocumentNo == originalNo);
                        if (!laterExists)
                        {
                            series.CurrentNumber = n - 1;
                            series.UpdatedateTime = DateTime.UtcNow;
                            numberReleased = true;
                        }
                    }
                }

                await _context.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                new Logger().Write(ex);
                return (false, "The document could not be cancelled. Nothing was changed.");
            }

            return (true, numberReleased
                ? $"{originalNo} cancelled and kept on record as DEL-{originalNo}. The number {originalNo} will be used by the next document issued."
                : $"{originalNo} cancelled and kept on record as DEL-{originalNo}. Later numbers already exist, so this one stays as a cancelled entry in the series.");
        }

        // ── Self-invoice (reverse charge) ───────────────────────────────────────────────

        public async Task<(GeneratedDocument? Document, string FailureMessage)> IssueSelfInvoice(
            SelfInvoiceRequest request)
        {
            if (request.Amount <= 0m) return (null, "Amount must be greater than zero.");
            if (request.ServiceID <= 0) return (null, "A service is required, to pick the SAC and the rate.");

            var party = await LoadParty(request.SupplierUserID);
            if (party == null) return (null, $"Supplier {request.SupplierUserID} not found.");

            DateTime documentDate = (request.DocumentDate ?? DateTime.Today).Date;

            // Resolved on the PURCHASE side: this is an inward supply. The rule's ReverseCharge
            // flag is what says the liability is ours.
            var tax = await _engine.Resolve(new TaxResolutionContext
            {
                Direction = TaxDirection.Purchase,
                ServiceID = request.ServiceID,
                PartyUserID = party.UserID,
                UserTypeID = party.UserTypeID,
                PartyRegistrationStatus = party.RegistrationStatus,
                TransactionDate = documentDate,
                GrossValue = request.Amount,
                CommissionValue = request.Amount,
                ChargeValue = request.Amount,
                IsTaxInclusive = request.IsTaxInclusive,
                SupplierStateCode = request.SupplierStateCode,
                PlaceOfSupplyStateCode = party.StateCode,
            });

            if (!tax.ReverseCharge)
                return (null, $"The rule that matched service {request.ServiceID} on the purchase side does not set "
                            + "ReverseCharge, so no self-invoice is due. If this supply does attract reverse charge, "
                            + "set the flag on the rule rather than raising the document by hand.");

            var result = NewResult(new InvoiceGenerationRequest
            {
                PeriodFrom = documentDate, PeriodTo = documentDate,
                CompanyGSTIN = request.CompanyGSTIN, SupplierStateCode = request.SupplierStateCode,
                DryRun = request.DryRun, CreatedByUserID = request.CreatedByUserID,
            });

            var doc = await WriteDocument(
                new InvoiceGenerationRequest
                {
                    PeriodFrom = documentDate, PeriodTo = documentDate,
                    CompanyGSTIN = request.CompanyGSTIN, SupplierStateCode = request.SupplierStateCode,
                    DryRun = request.DryRun, CreatedByUserID = request.CreatedByUserID,
                },
                result, party, tax, request.ServiceID, documentDate,
                consolidated: false,
                documentType: TaxDocumentType.SelfInvoice,
                description: string.IsNullOrWhiteSpace(request.Description)
                    ? $"Reverse charge on inward supply from {party.Name}"
                    : request.Description.Trim(),
                sources: new List<(int, int, DateTime, string, decimal)>());

            if (doc == null)
                return (null, result.Warnings.Count > 0 ? string.Join(" | ", result.Warnings) : "Document was not written.");

            if (!request.DryRun)
            {
                // A self-invoice is an INWARD supply recorded on our own document, so its line
                // carries the ITC eligibility the rule granted - the tax we pay under reverse
                // charge is also the tax we may claim back, and that link has to be on the row.
                var line = await _context.TaxInvoiceLines
                    .FirstAsync(l => l.TaxInvoiceHeaderID == doc.TaxInvoiceHeaderID);
                line.ITCEligible = tax.ITCEligible;
                line.ReverseCharge = true;
                line.UpdatedateTime = DateTime.UtcNow;
                await _context.SaveChangesAsync();
            }

            return (doc, tax.Warning);
        }

        /// <summary>Build and (unless this is a dry run) save one document with its line and annexure.</summary>
        private async Task<GeneratedDocument?> WriteDocument(
            InvoiceGenerationRequest request, InvoiceGenerationResult result, PartyInfo party,
            TaxResolutionResult tax, int serviceId, DateTime documentDate, bool consolidated,
            string documentType, string description,
            List<(int TxnId, int FundId, DateTime DateTime, string Reference, decimal Gross)> sources,
            IReadOnlyDictionary<int, (decimal Taxable, decimal Tax)>? perTransaction = null)
        {
            var doc = new GeneratedDocument
            {
                DocumentType = documentType,
                DocumentDate = documentDate,
                PartyUserID = party.UserID,
                PartyName = party.Name,
                PartyRegistrationStatus = party.RegistrationStatus,
                IsConsolidated = consolidated,
                SourceCount = sources.Count,
                GrossTotal = tax.GrossValue,
                TaxableTotal = tax.TaxableValue,
                TaxTotal = tax.TotalTax,
                GrandTotal = tax.InvoiceValue,
                BillingBasis = tax.BillingBasis,
                PartyGSTIN = party.GSTIN,
                Description = description,
                SACCode = tax.SACCode,
                GSTRatePercent = tax.CGSTRate + tax.SGSTRate + tax.IGSTRate,
                CGSTAmount = tax.CGSTAmount,
                SGSTAmount = tax.SGSTAmount,
                IGSTAmount = tax.IGSTAmount,
                SupplyNature = tax.SupplyNature,
                PlaceOfSupplyStateCode = tax.PlaceOfSupplyStateCode,
            };

            if (!string.IsNullOrWhiteSpace(tax.Warning)) result.Warnings.Add($"Party {party.UserID}: {tax.Warning}");

            if (request.DryRun)
            {
                doc.DocumentNo = "(dry run)";
            }
            else
            {
                var (documentNo, failure) = await _numbers.Allocate(TaxDocumentSeriesCode.For(documentType), request.CompanyGSTIN, documentDate);
                if (failure.Length > 0)
                {
                    result.SkippedUnresolved += sources.Count;
                    result.Warnings.Add($"Party {party.UserID}: {failure}");
                    return null;
                }
                doc.DocumentNo = documentNo;

                var header = new TaxInvoiceHeader
                {
                    Direction = TaxDirection.Sale,
                    DocumentType = documentType,
                    TaxDocumentSeriesID = null,
                    DocumentNo = documentNo,
                    DocumentDate = documentDate,
                    PartyUserID = party.UserID,
                    PartyName = party.Name,
                    PartyGSTIN = party.GSTIN,
                    PartyRegistrationStatus = party.RegistrationStatus,
                    CompanyGSTIN = request.CompanyGSTIN,
                    SupplierStateCode = request.SupplierStateCode,
                    PlaceOfSupplyStateCode = tax.PlaceOfSupplyStateCode,
                    SupplyNature = tax.SupplyNature,
                    GrossTotal = tax.GrossValue,
                    TaxableTotal = tax.TaxableValue,
                    CGSTTotal = tax.CGSTAmount,
                    SGSTTotal = tax.SGSTAmount,
                    IGSTTotal = tax.IGSTAmount,
                    CessTotal = tax.CessAmount,
                    RoundOff = tax.RoundOff,
                    GrandTotal = tax.InvoiceValue,
                    Status = TaxDocumentStatus.Issued,
                    PeriodKey = documentDate.ToString("yyyyMM"),
                    IsConsolidated = consolidated,
                    Remark = sources.Count > 1 ? $"Consolidated from {sources.Count} source(s)" : string.Empty,
                    CreatedByUserID = request.CreatedByUserID,
                    DateTime = DateTime.UtcNow,
                    UpdatedateTime = DateTime.UtcNow,
                };
                _context.TaxInvoiceHeaders.Add(header);
                await _context.SaveChangesAsync();

                var line = new TaxInvoiceLine
                {
                    TaxInvoiceHeaderID = header.TaxInvoiceHeaderID,
                    LineNo = 1,
                    ServiceID = serviceId,
                    Description = description,
                    SACCode = tax.SACCode,
                    Quantity = sources.Count,
                    BillingBasis = tax.BillingBasis,
                    GrossValue = tax.GrossValue,
                    TaxableValue = tax.TaxableValue,
                    CGSTRate = tax.CGSTRate,
                    CGSTAmount = tax.CGSTAmount,
                    SGSTRate = tax.SGSTRate,
                    SGSTAmount = tax.SGSTAmount,
                    IGSTRate = tax.IGSTRate,
                    IGSTAmount = tax.IGSTAmount,
                    CessAmount = tax.CessAmount,
                    LineTotal = tax.InvoiceValue,
                    TaxRuleMasterID = tax.TaxRuleMasterID,
                    ITCEligible = false,
                    ReverseCharge = tax.ReverseCharge,
                    DateTime = DateTime.UtcNow,
                    UpdatedateTime = DateTime.UtcNow,
                };
                _context.TaxInvoiceLines.Add(line);
                await _context.SaveChangesAsync();

                foreach (var src in sources)
                {
                    // A charge is a fee per transaction, not a share of its value, so each annexure
                    // row carries the split that transaction was settled at when one was given.
                    if (perTransaction != null && src.TxnId > 0 && perTransaction.TryGetValue(src.TxnId, out var own))
                    {
                        _context.TaxInvoiceAnnexureLines.Add(new TaxInvoiceAnnexureLine
                        {
                            TaxInvoiceHeaderID = header.TaxInvoiceHeaderID,
                            TaxInvoiceLineID = line.TaxInvoiceLineID,
                            TransactionMasterID = src.TxnId,
                            FundTransactionID = src.FundId,
                            TransactionDate = src.DateTime,
                            ReferenceNo = src.Reference,
                            GrossValue = src.Gross,
                            TaxableValue = own.Taxable,
                            TaxAmount = own.Tax,
                            DateTime = DateTime.UtcNow,
                            UpdatedateTime = DateTime.UtcNow,
                        });
                        continue;
                    }

                    _context.TaxInvoiceAnnexureLines.Add(new TaxInvoiceAnnexureLine
                    {
                        TaxInvoiceHeaderID = header.TaxInvoiceHeaderID,
                        TaxInvoiceLineID = line.TaxInvoiceLineID,
                        TransactionMasterID = src.TxnId,
                        FundTransactionID = src.FundId,
                        TransactionDate = src.DateTime,
                        ReferenceNo = src.Reference,
                        GrossValue = src.Gross,
                        // Apportioned by share of the gross, so the annexure adds back to the line
                        // rather than drifting from it.
                        TaxableValue = tax.GrossValue == 0 ? 0 : Math.Round(tax.TaxableValue * src.Gross / tax.GrossValue, 2),
                        TaxAmount = tax.GrossValue == 0 ? 0 : Math.Round(tax.TotalTax * src.Gross / tax.GrossValue, 2),
                        DateTime = DateTime.UtcNow,
                        UpdatedateTime = DateTime.UtcNow,
                    });
                }
                await _context.SaveChangesAsync();

                doc.TaxInvoiceHeaderID = header.TaxInvoiceHeaderID;
                result.LinesGenerated++;
                result.AnnexureRowsGenerated += sources.Count;
            }

            result.DocumentsGenerated++;
            result.GrossTotal += tax.GrossValue;
            result.TaxableTotal += tax.TaxableValue;
            result.TaxTotal += tax.TotalTax;
            result.Documents.Add(doc);
            return doc;
        }
    }
}
