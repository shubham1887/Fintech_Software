using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Helpers;
using FintechApp.Interfaces.Services;
using FintechApp.Requests.TaxInvoice;
using FintechApp.Responses.TaxInvoice;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Services
{
    // ── Requests ────────────────────────────────────────────────────────────────────────

    public class SaveProviderTaxProfileRequest
    {
        public int ProviderTaxProfileID { get; set; }
        public int ProviderID { get; set; }
        public int ServiceID { get; set; }
        public string LegalName { get; set; } = string.Empty;
        public string GSTIN { get; set; } = string.Empty;
        public string StateCode { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public string GSTMode { get; set; } = CommissionTaxMode.Exclusive;
        public decimal GSTRatePercent { get; set; } = 18m;
        public string SACCode { get; set; } = "998599";
        public bool TDSEnabled { get; set; } = true;
        public string TDSSectionCode { get; set; } = "194H";
        public decimal TDSRatePercent { get; set; } = 2m;
        public bool IsActive { get; set; } = true;
        public string Remark { get; set; } = string.Empty;
    }

    public class ProviderTaxProfileIdRequest { public int ProviderTaxProfileID { get; set; } }

    public class ProviderInvoiceRunRequest
    {
        /// <summary>yyyyMM. Blank = the month that just ended.</summary>
        public string PeriodKey { get; set; } = string.Empty;
        /// <summary>0 = every provider with an active profile.</summary>
        public int ProviderID { get; set; }
        public bool DryRun { get; set; } = true;
    }

    public class ProviderRestampRequest
    {
        public DateTime PeriodFrom { get; set; }
        public DateTime PeriodTo { get; set; }
        public int ProviderID { get; set; }
    }

    // ── Responses ───────────────────────────────────────────────────────────────────────

    public class ProviderTaxProfileRow
    {
        public int ProviderTaxProfileID { get; set; }
        public int ProviderID { get; set; }
        public string ProviderName { get; set; } = string.Empty;
        public int ServiceID { get; set; }
        public string ServiceName { get; set; } = string.Empty;
        public string LegalName { get; set; } = string.Empty;
        public string GSTIN { get; set; } = string.Empty;
        public string StateCode { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public string GSTMode { get; set; } = string.Empty;
        public decimal GSTRatePercent { get; set; }
        public string SACCode { get; set; } = string.Empty;
        public bool TDSEnabled { get; set; }
        public string TDSSectionCode { get; set; } = string.Empty;
        public decimal TDSRatePercent { get; set; }
        public bool IsActive { get; set; }
        public string Remark { get; set; } = string.Empty;
    }

    /// <summary>One provider + service + month: the invoice that is (or would be) raised.</summary>
    public class ProviderInvoicePreview
    {
        public int ProviderID { get; set; }
        public string ProviderName { get; set; } = string.Empty;
        public int ServiceID { get; set; }
        public string ServiceName { get; set; } = string.Empty;
        public string BilledTo { get; set; } = string.Empty;
        public string GSTIN { get; set; } = string.Empty;
        public string GSTMode { get; set; } = string.Empty;
        public int Bills { get; set; }
        public decimal BillAmount { get; set; }
        /// <summary>Commission as the provider credited it (before TDS).</summary>
        public decimal Commission { get; set; }
        public decimal TaxableValue { get; set; }
        public decimal CGST { get; set; }
        public decimal SGST { get; set; }
        public decimal IGST { get; set; }
        public decimal GST { get; set; }
        public decimal InvoiceValue { get; set; }
        public string TDSSection { get; set; } = string.Empty;
        public decimal TDSRatePercent { get; set; }
        public decimal TDS { get; set; }
        /// <summary>InvoiceValue - TDS: what the provider should actually pay on this invoice.</summary>
        public decimal NetReceivable { get; set; }
        /// <summary>Commission - TDS: what the provider already credited to our wallet.</summary>
        public decimal AlreadyCredited { get; set; }
        /// <summary>GST still to be collected from the provider (EXCLUSIVE only).</summary>
        public decimal GSTToCollect { get; set; }
        public string DocumentNo { get; set; } = string.Empty;
        public int TaxInvoiceHeaderID { get; set; }
        public string Blocked { get; set; } = string.Empty;
    }

    public class ProviderInvoiceRunResult
    {
        public string PeriodKey { get; set; } = string.Empty;
        public DateTime PeriodFrom { get; set; }
        public DateTime PeriodTo { get; set; }
        public bool DryRun { get; set; }
        public int DocumentsGenerated { get; set; }
        public int SkippedAlreadyInvoiced { get; set; }
        public List<ProviderInvoicePreview> Invoices { get; set; } = new();
        public List<string> Warnings { get; set; } = new();
        public string Refused { get; set; } = string.Empty;
    }

    public interface IProviderTaxService
    {
        Task<List<ProviderTaxProfileRow>> GetAll();
        Task<(int Id, string Failure)> Save(SaveProviderTaxProfileRequest request);
        Task<string> Delete(int id);

        /// <summary>The profile for one provider + service; the service-specific row wins.</summary>
        Task<ProviderTaxProfile?> Resolve(int providerID, int serviceID);

        /// <summary>TDS the provider deducts from this commission. Rounded per bill, as providers do.</summary>
        decimal TdsOn(decimal commission, ProviderTaxProfile? profile);

        /// <summary>Write ProviderTDS on one settled transaction. Never throws.</summary>
        Task StampTransaction(int transactionMasterID);

        /// <summary>Re-stamp ProviderTDS over a period (after a profile is added or changed).</summary>
        Task<int> Restamp(ProviderRestampRequest request);

        /// <summary>The month's GST invoice to each provider for the commission it paid us.</summary>
        Task<ProviderInvoiceRunResult> GenerateInvoices(ProviderInvoiceRunRequest request, int createdByUserID);
    }

    /// <summary>See <see cref="IProviderTaxService"/> and <see cref="ProviderTaxProfile"/>.</summary>
    public class ProviderTaxService : IProviderTaxService
    {
        private readonly ApplicationDbContext _context;
        private readonly ITaxDocumentNumberService _numbers;
        private readonly Logger _logger = new();

        public ProviderTaxService(ApplicationDbContext context, ITaxDocumentNumberService numbers)
        {
            _context = context;
            _numbers = numbers;
        }

        private static readonly string[] Modes =
            { CommissionTaxMode.Exclusive, CommissionTaxMode.Inclusive, CommissionTaxMode.None };

        // ── Profiles ────────────────────────────────────────────────────────────────────

        public async Task<List<ProviderTaxProfileRow>> GetAll()
        {
            var rows = await _context.ProviderTaxProfiles.AsNoTracking()
                .Where(p => !p.IsDeleted).OrderBy(p => p.ProviderID).ThenBy(p => p.ServiceID).ToListAsync();
            var providerIds = rows.Select(r => r.ProviderID).Distinct().ToList();
            var serviceIds = rows.Select(r => r.ServiceID).Distinct().ToList();
            var providers = await _context.ProviderMasters.AsNoTracking()
                .Where(p => providerIds.Contains(p.ProviderID)).ToDictionaryAsync(p => p.ProviderID, p => p.ProviderName);
            var services = await _context.ServiceMasters.AsNoTracking()
                .Where(s => serviceIds.Contains(s.ServiceID)).ToDictionaryAsync(s => s.ServiceID, s => s.Name);

            return rows.Select(p => new ProviderTaxProfileRow
            {
                ProviderTaxProfileID = p.ProviderTaxProfileID,
                ProviderID = p.ProviderID,
                ProviderName = providers.GetValueOrDefault(p.ProviderID) ?? $"Provider {p.ProviderID}",
                ServiceID = p.ServiceID,
                ServiceName = p.ServiceID == 0 ? "All services" : services.GetValueOrDefault(p.ServiceID) ?? $"Service {p.ServiceID}",
                LegalName = p.LegalName, GSTIN = p.GSTIN, StateCode = StateOf(p), Address = p.Address,
                GSTMode = p.GSTMode, GSTRatePercent = p.GSTRatePercent, SACCode = p.SACCode,
                TDSEnabled = p.TDSEnabled, TDSSectionCode = p.TDSSectionCode, TDSRatePercent = p.TDSRatePercent,
                IsActive = p.IsActive, Remark = p.Remark,
            }).ToList();
        }

        public async Task<(int Id, string Failure)> Save(SaveProviderTaxProfileRequest r)
        {
            if (r.ProviderID <= 0) return (0, "Pick the provider.");
            if (!await _context.ProviderMasters.AsNoTracking().AnyAsync(p => p.ProviderID == r.ProviderID))
                return (0, $"Provider {r.ProviderID} does not exist.");

            string mode = (r.GSTMode ?? string.Empty).Trim().ToUpperInvariant();
            if (!Modes.Contains(mode)) return (0, "GST mode must be EXCLUSIVE, INCLUSIVE or NONE.");
            if (r.GSTRatePercent < 0 || r.GSTRatePercent > 40) return (0, "GST rate must be between 0 and 40.");
            if (r.TDSRatePercent < 0 || r.TDSRatePercent > 30) return (0, "TDS rate must be between 0 and 30.");

            string gstin = (r.GSTIN ?? string.Empty).Trim().ToUpperInvariant();
            if (gstin.Length != 0 && gstin.Length != 15) return (0, "A GSTIN is 15 characters.");
            string state = (r.StateCode ?? string.Empty).Trim();
            if (state.Length == 1) state = "0" + state;
            if (state.Length != 0 && (state.Length != 2 || !state.All(char.IsDigit))) return (0, "State code is two digits, e.g. 27.");
            if (gstin.Length == 15 && state.Length == 2 && gstin[..2] != state)
                return (0, $"The GSTIN starts with {gstin[..2]} but the state code says {state}. They must agree.");

            bool clash = await _context.ProviderTaxProfiles.AsNoTracking().AnyAsync(p => !p.IsDeleted
                && p.ProviderTaxProfileID != r.ProviderTaxProfileID && p.ProviderID == r.ProviderID && p.ServiceID == r.ServiceID);
            if (clash) return (0, "This provider already has a profile for that service. Edit it instead.");

            ProviderTaxProfile? row;
            if (r.ProviderTaxProfileID > 0)
            {
                row = await _context.ProviderTaxProfiles.FirstOrDefaultAsync(p => p.ProviderTaxProfileID == r.ProviderTaxProfileID && !p.IsDeleted);
                if (row == null) return (0, "That profile no longer exists.");
            }
            else
            {
                row = new ProviderTaxProfile { DateTime = DateTime.Now };
                _context.ProviderTaxProfiles.Add(row);
            }

            row.ProviderID = r.ProviderID;
            row.ServiceID = Math.Max(0, r.ServiceID);
            row.LegalName = (r.LegalName ?? string.Empty).Trim();
            row.GSTIN = gstin;
            row.StateCode = state;
            row.Address = (r.Address ?? string.Empty).Trim();
            row.GSTMode = mode;
            row.GSTRatePercent = r.GSTRatePercent;
            row.SACCode = string.IsNullOrWhiteSpace(r.SACCode) ? "998599" : r.SACCode.Trim();
            row.TDSEnabled = r.TDSEnabled;
            row.TDSSectionCode = string.IsNullOrWhiteSpace(r.TDSSectionCode) ? "194H" : r.TDSSectionCode.Trim().ToUpperInvariant();
            row.TDSRatePercent = r.TDSRatePercent;
            row.IsActive = r.IsActive;
            row.Remark = (r.Remark ?? string.Empty).Trim();
            row.UpdatedateTime = DateTime.Now;
            row.IsDeleted = false;

            await _context.SaveChangesAsync();
            return (row.ProviderTaxProfileID, string.Empty);
        }

        public async Task<string> Delete(int id)
        {
            var row = await _context.ProviderTaxProfiles.FirstOrDefaultAsync(p => p.ProviderTaxProfileID == id && !p.IsDeleted);
            if (row == null) return "That profile does not exist.";
            row.IsDeleted = true;
            row.UpdatedateTime = DateTime.Now;
            await _context.SaveChangesAsync();
            return StatusType.Ok;
        }

        public async Task<ProviderTaxProfile?> Resolve(int providerID, int serviceID)
        {
            if (providerID <= 0) return null;
            return await _context.ProviderTaxProfiles.AsNoTracking()
                .Where(p => !p.IsDeleted && p.IsActive && p.ProviderID == providerID
                         && (p.ServiceID == serviceID || p.ServiceID == 0))
                .OrderByDescending(p => p.ServiceID)        // the service-specific row wins
                .FirstOrDefaultAsync();
        }

        public decimal TdsOn(decimal commission, ProviderTaxProfile? profile)
        {
            if (profile == null || !profile.TDSEnabled || profile.TDSRatePercent <= 0m || commission <= 0m) return 0m;
            return Math.Round(commission * profile.TDSRatePercent / 100m, 2, MidpointRounding.AwayFromZero);
        }

        private static string StateOf(ProviderTaxProfile p) =>
            p.StateCode.Length == 2 ? p.StateCode : (p.GSTIN.Length >= 2 ? p.GSTIN[..2] : string.Empty);

        // ── Per-transaction TDS stamp ───────────────────────────────────────────────────

        public async Task StampTransaction(int transactionMasterID)
        {
            try
            {
                var txn = await _context.TransactionMasters
                    .FirstOrDefaultAsync(t => t.TransactionMasterID == transactionMasterID);
                if (txn == null) return;

                var profile = await Resolve(txn.ProviderID, txn.ServiceID);
                decimal tds = TdsOn(txn.ProviderCommission, profile);
                if (txn.ProviderTDS == tds) return;

                txn.ProviderTDS = tds;
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                // Settlement has already moved the money; a missing stamp is re-made by Restamp
                // or by the invoice run, which computes it again for any bill still at 0.
                _logger.Write(ex);
            }
        }

        public async Task<int> Restamp(ProviderRestampRequest r)
        {
            DateTime start = r.PeriodFrom.Date, end = r.PeriodTo.Date.AddDays(1);
            var txns = await _context.TransactionMasters
                .Where(t => !t.IsDeleted && t.Status == StatusType.Success && t.ProviderCommission > 0
                         && t.DateTime >= start && t.DateTime < end
                         && (r.ProviderID == 0 || t.ProviderID == r.ProviderID))
                .ToListAsync();

            var cache = new Dictionary<(int, int), ProviderTaxProfile?>();
            int changed = 0;
            foreach (var t in txns)
            {
                if (!cache.TryGetValue((t.ProviderID, t.ServiceID), out var profile))
                    cache[(t.ProviderID, t.ServiceID)] = profile = await Resolve(t.ProviderID, t.ServiceID);
                decimal tds = TdsOn(t.ProviderCommission, profile);
                if (t.ProviderTDS == tds) continue;
                t.ProviderTDS = tds;
                changed++;
            }
            if (changed > 0) await _context.SaveChangesAsync();
            return changed;
        }

        // ── Monthly provider-commission invoice ─────────────────────────────────────────

        public async Task<ProviderInvoiceRunResult> GenerateInvoices(ProviderInvoiceRunRequest request, int createdByUserID)
        {
            var result = new ProviderInvoiceRunResult { DryRun = request.DryRun };

            DateTime anchor = DateTime.Today.AddMonths(-1);
            string key = (request.PeriodKey ?? string.Empty).Trim();
            if (key.Length > 0)
            {
                if (key.Length != 6 || !int.TryParse(key[..4], out int y) || !int.TryParse(key[4..], out int m) || m is < 1 or > 12)
                { result.Refused = "That is not a yyyyMM period."; return result; }
                anchor = new DateTime(y, m, 1);
            }
            DateTime from = new(anchor.Year, anchor.Month, 1);
            DateTime to = from.AddMonths(1).AddDays(-1);
            if (from > DateTime.Today) { result.Refused = "That month has not started yet."; return result; }
            if (to >= DateTime.Today) to = DateTime.Today.AddDays(-1);
            if (to < from) { result.Refused = "Nothing to invoice for this month until tomorrow."; return result; }

            result.PeriodKey = $"{from:yyyyMM}";
            result.PeriodFrom = from;
            result.PeriodTo = to;

            var company = await _context.InvoiceSettings.AsNoTracking().OrderBy(x => x.InvoiceSettingID).FirstOrDefaultAsync();
            string companyGstin = (company?.GSTIN ?? string.Empty).Trim().ToUpperInvariant();
            if (companyGstin.Length != 15)
            { result.Refused = "The company GSTIN is not set on Invoice Settings, so no invoice can be numbered."; return result; }
            string supplierState = companyGstin[..2];

            DateTime end = to.AddDays(1);
            var txns = await _context.TransactionMasters.AsNoTracking()
                .Where(t => !t.IsDeleted && t.Status == StatusType.Success && t.ProviderCommission > 0
                         && t.DateTime >= from && t.DateTime < end
                         && (request.ProviderID == 0 || t.ProviderID == request.ProviderID))
                .Select(t => new { t.TransactionMasterID, t.ProviderID, t.ServiceID, t.Amount, t.ProviderCommission,
                                   t.ProviderTDS, t.DateTime, t.ReferenceNo, t.ProviderRequestID })
                .ToListAsync();
            if (txns.Count == 0)
            {
                result.Warnings.Add("No successful transaction in this period earned a provider commission.");
                return result;
            }

            var ids = txns.Select(t => t.TransactionMasterID).ToList();
            var done = (await _context.ProviderInvoiceLines.AsNoTracking()
                .Where(l => !l.IsDeleted && ids.Contains(l.TransactionMasterID))
                .Select(l => l.TransactionMasterID).ToListAsync()).ToHashSet();
            result.SkippedAlreadyInvoiced = txns.Count(t => done.Contains(t.TransactionMasterID));

            var providerNames = await _context.ProviderMasters.AsNoTracking().ToDictionaryAsync(p => p.ProviderID, p => p.ProviderName);
            var serviceNames = await _context.ServiceMasters.AsNoTracking().ToDictionaryAsync(s => s.ServiceID, s => s.Name);

            foreach (var group in txns.Where(t => !done.Contains(t.TransactionMasterID))
                                      .GroupBy(t => new { t.ProviderID, t.ServiceID })
                                      .OrderBy(g => g.Key.ProviderID).ThenBy(g => g.Key.ServiceID))
            {
                var profile = await Resolve(group.Key.ProviderID, group.Key.ServiceID);
                string providerName = providerNames.GetValueOrDefault(group.Key.ProviderID) ?? $"Provider {group.Key.ProviderID}";
                string serviceName = serviceNames.GetValueOrDefault(group.Key.ServiceID) ?? $"Service {group.Key.ServiceID}";

                // No profile = this provider was never set up for invoicing. Said, not guessed:
                // inventing a GST mode for somebody else's contract is how a month is mis-billed.
                if (profile == null)
                {
                    result.Warnings.Add($"{providerName} / {serviceName}: no provider tax profile, so {group.Count()} bill(s) "
                                      + "were not invoiced. Add one on the Provider Tax screen.");
                    continue;
                }

                var preview = new ProviderInvoicePreview
                {
                    ProviderID = group.Key.ProviderID,
                    ProviderName = providerName,
                    ServiceID = group.Key.ServiceID,
                    ServiceName = serviceName,
                    BilledTo = string.IsNullOrWhiteSpace(profile.LegalName) ? providerName : profile.LegalName,
                    GSTIN = profile.GSTIN,
                    GSTMode = profile.GSTMode,
                    TDSSection = profile.TDSEnabled ? profile.TDSSectionCode : string.Empty,
                    TDSRatePercent = profile.TDSEnabled ? profile.TDSRatePercent : 0m,
                };

                decimal rate = profile.GSTRatePercent;
                bool inclusive = profile.GSTMode == CommissionTaxMode.Inclusive;
                bool noGst = profile.GSTMode == CommissionTaxMode.None || rate <= 0m;

                // Per bill: the commission the provider credited, the TDS it deducted (the stamp,
                // or worked out again for a bill settled before the stamp existed), and the GST.
                var lines = group.OrderBy(t => t.DateTime).Select(t =>
                {
                    decimal comm = Math.Round(t.ProviderCommission, 2);
                    decimal tds = t.ProviderTDS > 0m ? t.ProviderTDS : TdsOn(t.ProviderCommission, profile);
                    decimal taxable = noGst ? comm : inclusive ? Math.Round(comm * 100m / (100m + rate), 2) : comm;
                    decimal gst = noGst ? 0m : inclusive ? comm - taxable : Math.Round(comm * rate / 100m, 2);
                    return new ProviderInvoiceLine
                    {
                        TransactionMasterID = t.TransactionMasterID,
                        ProviderID = t.ProviderID,
                        TransactionDate = t.DateTime,
                        ReferenceNo = Trim(!string.IsNullOrWhiteSpace(t.ProviderRequestID) ? t.ProviderRequestID : t.ReferenceNo ?? string.Empty, 100),
                        BillAmount = Math.Round(t.Amount, 2),
                        Commission = comm,
                        TaxableValue = taxable,
                        GSTAmount = gst,
                        TDSAmount = tds,
                        DateTime = DateTime.UtcNow,
                        UpdatedateTime = DateTime.UtcNow,
                    };
                }).ToList();

                preview.Bills = lines.Count;
                preview.BillAmount = lines.Sum(l => l.BillAmount);
                preview.Commission = lines.Sum(l => l.Commission);
                preview.TaxableValue = lines.Sum(l => l.TaxableValue);
                preview.TDS = lines.Sum(l => l.TDSAmount);

                // The document's tax is worked on its total, the way the invoice prints it; the
                // per-bill figures above are the annexure and may differ from it by a few paise,
                // which goes to round-off rather than being forced onto one line.
                decimal gstTotal = noGst ? 0m
                    : inclusive ? preview.Commission - preview.TaxableValue
                    : Math.Round(preview.TaxableValue * rate / 100m, 2);
                string providerState = StateOf(profile);
                bool interstate = providerState.Length == 2 && providerState != supplierState;
                if (interstate) preview.IGST = gstTotal;
                else
                {
                    preview.CGST = Math.Round(gstTotal / 2m, 2);
                    preview.SGST = gstTotal - preview.CGST;
                }
                preview.GST = gstTotal;
                preview.InvoiceValue = preview.TaxableValue + gstTotal;
                preview.NetReceivable = preview.InvoiceValue - preview.TDS;
                preview.AlreadyCredited = preview.Commission - preview.TDS;
                preview.GSTToCollect = inclusive || noGst ? 0m : gstTotal;

                if (profile.GSTMode == CommissionTaxMode.None)
                    preview.Blocked = "GST mode is NONE for this provider, so no invoice is raised.";
                else if (profile.GSTIN.Length != 15)
                    preview.Blocked = "The provider's GSTIN is not set on its tax profile. A B2B invoice cannot be raised without it.";
                else if (providerState.Length != 2)
                    preview.Blocked = "The provider's state code is missing, so CGST/SGST vs IGST cannot be decided.";

                result.Invoices.Add(preview);
                if (preview.Blocked.Length > 0)
                {
                    result.Warnings.Add($"{providerName} / {serviceName}: {preview.Blocked}");
                    continue;
                }
                if (request.DryRun) { preview.DocumentNo = "(preview)"; continue; }

                // ── Issue ──
                var (documentNo, failure) = await _numbers.Allocate(TaxDocumentSeriesCode.SaleTaxInvoice, companyGstin, to);
                if (failure.Length > 0)
                {
                    preview.Blocked = failure;
                    result.Warnings.Add($"{providerName} / {serviceName}: {failure}");
                    continue;
                }

                await using var tx = await _context.Database.BeginTransactionAsync();
                try
                {
                    var header = new TaxInvoiceHeader
                    {
                        Direction = TaxDirection.Sale,
                        DocumentType = TaxDocumentType.TaxInvoice,
                        DocumentNo = documentNo,
                        DocumentDate = to,
                        PartyUserID = 0,
                        ProviderID = group.Key.ProviderID,
                        PartyName = Trim(preview.BilledTo, 200),
                        PartyGSTIN = profile.GSTIN,
                        PartyRegistrationStatus = PartyRegistrationStatus.Registered,
                        CompanyGSTIN = companyGstin,
                        SupplierStateCode = supplierState,
                        PlaceOfSupplyStateCode = providerState,
                        SupplyNature = interstate ? SupplyNature.Interstate : SupplyNature.Intrastate,
                        GrossTotal = preview.TaxableValue,
                        TaxableTotal = preview.TaxableValue,
                        CGSTTotal = preview.CGST,
                        SGSTTotal = preview.SGST,
                        IGSTTotal = preview.IGST,
                        CessTotal = 0m,
                        RoundOff = 0m,
                        GrandTotal = preview.InvoiceValue,
                        TDSSectionCode = preview.TDSSection,
                        TDSRatePercent = preview.TDSRatePercent,
                        TDSAmount = preview.TDS,
                        Status = TaxDocumentStatus.Issued,
                        PeriodKey = result.PeriodKey,
                        IsConsolidated = true,
                        Remark = Trim($"Commission from {providerName} on {serviceName}, {from:dd-MMM} to {to:dd-MMM-yyyy}: "
                               + $"{lines.Count} bill(s) of {preview.BillAmount:N2}. "
                               + (preview.TDS > 0 ? $"Less TDS u/s {preview.TDSSection} @ {preview.TDSRatePercent:0.##}% = {preview.TDS:N2}; net receivable {preview.NetReceivable:N2}." : string.Empty), 500),
                        CreatedByUserID = createdByUserID,
                        DateTime = DateTime.UtcNow,
                        UpdatedateTime = DateTime.UtcNow,
                    };
                    _context.TaxInvoiceHeaders.Add(header);
                    await _context.SaveChangesAsync();

                    _context.TaxInvoiceLines.Add(new TaxInvoiceLine
                    {
                        TaxInvoiceHeaderID = header.TaxInvoiceHeaderID,
                        LineNo = 1,
                        ServiceID = group.Key.ServiceID,
                        Description = Trim($"Commission on {serviceName} ({lines.Count} bills)", 300),
                        SACCode = profile.SACCode,
                        Quantity = lines.Count,
                        BillingBasis = BillingBasis.Commission,
                        GrossValue = preview.TaxableValue,
                        TaxableValue = preview.TaxableValue,
                        CGSTRate = interstate || noGst ? 0m : rate / 2m,
                        CGSTAmount = preview.CGST,
                        SGSTRate = interstate || noGst ? 0m : rate / 2m,
                        SGSTAmount = preview.SGST,
                        IGSTRate = interstate && !noGst ? rate : 0m,
                        IGSTAmount = preview.IGST,
                        CessAmount = 0m,
                        LineTotal = preview.InvoiceValue,
                        ITCEligible = false,
                        ReverseCharge = false,
                        DateTime = DateTime.UtcNow,
                        UpdatedateTime = DateTime.UtcNow,
                    });

                    foreach (var l in lines) l.TaxInvoiceHeaderID = header.TaxInvoiceHeaderID;
                    _context.ProviderInvoiceLines.AddRange(lines);
                    await _context.SaveChangesAsync();
                    await tx.CommitAsync();

                    preview.DocumentNo = documentNo;
                    preview.TaxInvoiceHeaderID = header.TaxInvoiceHeaderID;
                    result.DocumentsGenerated++;
                }
                catch (Exception ex)
                {
                    await tx.RollbackAsync();
                    _context.ChangeTracker.Clear();
                    _logger.Write(ex);
                    preview.Blocked = "The invoice could not be written; nothing was saved for it.";
                    result.Warnings.Add($"{providerName} / {serviceName}: {preview.Blocked}");
                }
            }

            return result;
        }

        private static string Trim(string s, int max) => string.IsNullOrEmpty(s) || s.Length <= max ? s ?? string.Empty : s[..max];
    }
}
