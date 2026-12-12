using Fino.JaiJuiApi.Configuration;
using Fino.JaiJuiApi.Interfaces;
using Fino.JaiJuiApi.Messages;
using Fino.JaiJuiApi.Requests;
using Fino.NexmintApi.Interfaces;
using Fino.NexmintApi.Messages;
using Fino.RabiPayApi.Interfaces;
using Fino.RabiPayApi.Messages;
using Fino.EkoApi.Endpoints;
using Fino.EkoApi.Services;
using FintechApp.Entities;
using FintechApp.Helpers;
using FintechApp.Interfaces.Providers;
using FintechApp.Interfaces.Repositories;
using FintechApp.Interfaces.Services;
using FintechApp.StaticModels;
using NexmintRequests = Fino.NexmintApi.Requests;
using RabiPayRequests = Fino.RabiPayApi.Requests;

namespace FintechApp.Providers
{
    // DB-driven bank-transfer router. Reads the DMT gateways configured in the "DMT Settings" screen
    // (DMTSetting table) at call time. Every ACTIVE row that links (ProviderCode / Name = the provider
    // name, or the provider family such as "RabiPay") to an active provider in "Add API" becomes one
    // gateway, and the gateways are tried in this order:
    //
    //   1. User-wise DMT mapping (Settings -> User-wise DMT Sequence) for this retailer
    //   2. Range-wise sequence  (Settings -> Range-wise Sequence) whose amount band covers this transfer
    //   3. Everything else, by the DMT Settings Sequence (lowest first)
    //
    // If a gateway gives an EXPLICIT failure (it declined, or the request never left our server), the
    // same transfer goes to the next gateway in that order — so JaiJui failing hands over to RabiPay.
    // A timeout / unreadable reply is NOT failed over: the money may already be moving, so it settles
    // on that gateway alone. When no real gateway is active it falls back to the sandbox
    // (config DMTProvider:Mode=Simulation) or the Unconfigured client (fail-and-refund).
    public class DynamicBankTransferProviderClient : IBankTransferProviderClient
    {
        private enum RailKind { JaiJui, Nexmint, RabiPay, Eko }

        // One usable gateway: which coded rail, which provider row, and its credentials.
        private sealed class Rail
        {
            public RailKind Kind { get; init; }
            public int ProviderID { get; init; }
            public string ProviderName { get; init; } = string.Empty;
            public int Sequence { get; init; }
            public JaiJuiGatewayInfo? JaiJui { get; init; }
            public NexmintGatewayInfo? Nexmint { get; init; }
            public RabiPayGatewayInfo? RabiPay { get; init; }
            public EkoAccount? Eko { get; init; }
        }

        private readonly IDMTSettingRepository _dmtRepo;
        private readonly IProviderMasterRepository _providerRepo;
        private readonly IUserwiseDMTMappingRepository _userwiseRepo;
        private readonly IRangeWiseSequenceRepository _rangeRepo;
        private readonly IJaiJuiApiService _jaijui;
        private readonly INexmintApiService _nexmint;
        private readonly IRabiPayApiService _rabipay;
        private readonly IEkoAccountResolver _ekoAccounts;
        private readonly IEkoApiService _eko;
        private readonly SimulationBankTransferProviderClient _simulation;
        private readonly UnconfiguredBankTransferProviderClient _unconfigured;
        private readonly IConfiguration _config;
        // Admin rewrites for the provider's own wording - see ResponseMessageRuleService.
        private readonly IResponseMessageRuleService _messageRules;
        private readonly Logger _logger;

        public DynamicBankTransferProviderClient(
            IDMTSettingRepository dmtRepo,
            IProviderMasterRepository providerRepo,
            IUserwiseDMTMappingRepository userwiseRepo,
            IRangeWiseSequenceRepository rangeRepo,
            IJaiJuiApiService jaijui,
            INexmintApiService nexmint,
            IRabiPayApiService rabipay,
            IEkoAccountResolver ekoAccounts,
            IEkoApiService eko,
            SimulationBankTransferProviderClient simulation,
            UnconfiguredBankTransferProviderClient unconfigured,
            IConfiguration config,
            IResponseMessageRuleService messageRules)
        {
            _dmtRepo = dmtRepo;
            _providerRepo = providerRepo;
            _userwiseRepo = userwiseRepo;
            _rangeRepo = rangeRepo;
            _messageRules = messageRules;
            _jaijui = jaijui;
            _nexmint = nexmint;
            _rabipay = rabipay;
            _ekoAccounts = ekoAccounts;
            _eko = eko;
            _simulation = simulation;
            _unconfigured = unconfigured;
            _config = config;
            _logger = new Logger();
        }

        public async Task<BankTransferProviderResult> SendTransfer(BankTransferContext context)
        {
            List<Rail> rails;
            string routeRule;
            try
            {
                var plan = await PlanRoute(await ResolveRails(), context);
                rails = plan.Rails;
                routeRule = plan.Rule;
                if (plan.Refusal.Length > 0)
                {
                    // A user-wise / range-wise rule names a provider that cannot take transfers
                    // right now. The rule says ONLY that provider, so nothing is sent anywhere else.
                    _logger.Write($"DMT txn {context.TransactionMasterID}: {plan.Refusal}");
                    return new BankTransferProviderResult
                    {
                        Status = StatusType.Failed,
                        IsConfigured = true,
                        NothingMoved = true,
                        ProviderRequestID = context.ProviderRequestID,
                        Message = plan.Refusal,
                        RawRequest = $"Route: {routeRule} — not sent",
                        RawResponse = plan.Refusal
                    };
                }
            }
            catch (Exception ex)
            {
                // A configuration/lookup failure must not silently succeed a transfer — log and fall
                // back to the safe default below. Nothing has been sent anywhere yet.
                _logger.Write(ex);
                rails = new List<Rail>();
                routeRule = "error";
            }
            _logger.Write($"DMT txn {context.TransactionMasterID} ({context.Amount:0.00}, user {context.UserID}): route = {routeRule}; "
                          + $"gateways = [{string.Join(" -> ", rails.Select(r => $"{r.ProviderName}#{r.ProviderID}"))}]");

            BankTransferProviderResult? lastDecline = null;
            var declines = new List<BankTransferProviderResult>();
            foreach (var rail in rails)
            {
                // Eko needs its own recipient id + transfer OTP, which only an Eko-started transfer
                // carries. As a fallback it could only refuse, and its "OTP required" would hide the
                // real decline from the gateway before it.
                if (rail.Kind == RailKind.Eko && lastDecline != null && string.IsNullOrWhiteSpace(context.ProviderOtp))
                    continue;

                BankTransferProviderResult result;
                try
                {
                    result = await SendVia(rail, context);
                }
                catch (Exception ex)
                {
                    // Our own code broke around the call — it may already have gone out, so the
                    // transfer is held for the status sweep rather than refunded or re-sent.
                    _logger.Write(ex);
                    return new BankTransferProviderResult
                    {
                        EarlierAttempts = declines,
                        Status = StatusType.Pending,
                        IsConfigured = true,
                        ProviderID = rail.ProviderID,
                        ProviderRequestID = context.ProviderRequestID,
                        Message = Messages.Provider.Message.AwaitingConfirmation,
                        RawRequest = $"{rail.Kind} ({rail.ProviderName}) transfer",
                        RawResponse = $"EXCEPTION: {ex.Message}"
                    };
                }

                if (result.Status == StatusType.Failed && result.NothingMoved)
                {
                    // Explicit decline — nothing moved, so the next gateway in the sequence gets it.
                    _logger.Write($"DMT txn {context.TransactionMasterID}: {rail.Kind} ({rail.ProviderName}) declined "
                                  + $"\"{result.Message}\" — trying the next gateway in the DMT sequence.");
                    lastDecline = result;
                    declines.Add(result);
                    continue;
                }
                result.EarlierAttempts = declines;
                return result; // SUCCESS, PENDING, or a failure that must not be re-sent elsewhere.
            }

            if (lastDecline != null)
            {
                lastDecline.EarlierAttempts = declines.Take(declines.Count - 1).ToList();
                return lastDecline;
            }

            // No active real gateway configured — preserve the prior appsettings-driven behaviour.
            if (string.Equals(_config["DMTProvider:Mode"], "Simulation", StringComparison.OrdinalIgnoreCase))
                return await _simulation.SendTransfer(context);
            return await _unconfigured.SendTransfer(context);
        }

        private async Task<BankTransferProviderResult> SendVia(Rail rail, BankTransferContext context) => rail.Kind switch
        {
            RailKind.JaiJui => await SendViaJaiJui(context, rail.JaiJui!),
            RailKind.Nexmint => await SendViaNexmint(context, rail.Nexmint!),
            RailKind.RabiPay => await SendViaRabiPay(context, rail.RabiPay!),
            _ => await SendViaEko(context, rail.Eko!)
        };

        /// <summary>
        /// Status enquiry for a transfer this rail sent, keyed on the reference we submitted with
        /// the transfer (our ProviderRequestID). It goes to the provider that TOOK the transfer
        /// (context.ProviderID) even when that gateway has since been switched off in DMT Settings —
        /// otherwise switching JaiJui off would send every pending JaiJui enquiry to RabiPay.
        ///
        /// A transport failure or an unrecognised reply deliberately stays PENDING: the settlement
        /// pipeline refunds on FAILED, and a provider that simply did not answer must never be read
        /// as "the transfer failed".
        /// </summary>
        public async Task<BankTransferStatusResult> CheckTransferStatus(BankTransferStatusContext context)
        {
            if (string.IsNullOrWhiteSpace(context.ProviderRequestID))
                return NotAnswered(JaiJui.Message.RequestIDRequired);

            Rail? rail;
            try
            {
                rail = context.ProviderID > 0 ? await RailForProvider(context.ProviderID) : null;
                // Legacy rows (ProviderID 0 = JaiJui credentials on the DMT row) — the first active gateway.
                rail ??= (await ResolveRails()).FirstOrDefault();
            }
            catch (Exception ex) { _logger.Write(ex); return NotAnswered(JaiJui.Message.ServiceUnavailable); }

            if (rail == null) return NotAnswered(JaiJui.Message.ServiceUnavailable);
            return rail.Kind switch
            {
                RailKind.JaiJui => await StatusViaJaiJui(context, rail.JaiJui!),
                RailKind.Nexmint => await StatusViaNexmint(context, rail.Nexmint!),
                RailKind.RabiPay => await StatusViaRabiPay(context, rail.RabiPay!),
                _ => await StatusViaEko(context, rail.Eko!)
            };
        }

        /// <summary>The first gateway in the DMT sequence (lowest Sequence), as a rail code.</summary>
        public async Task<string> ActiveRail()
        {
            try
            {
                var first = (await ResolveRails()).FirstOrDefault();
                return first == null ? string.Empty : first.Kind.ToString().ToUpperInvariant();
            }
            catch (Exception ex) { _logger.Write(ex); return string.Empty; }
        }

        public async Task<List<DmtLiveGateway>> LiveGateways()
        {
            try
            {
                return (await ResolveRails())
                    .Where(r => r.ProviderID > 0)
                    .Select(r => new DmtLiveGateway
                    {
                        ProviderID = r.ProviderID,
                        ProviderName = r.ProviderName,
                        Family = r.Kind.ToString(),
                        Sequence = r.Sequence
                    })
                    .ToList();
            }
            catch (Exception ex) { _logger.Write(ex); return new List<DmtLiveGateway>(); }
        }

        /// <summary>
        /// The DMT rail a provider row belongs to ("JaiJui", "Nexmint", "RabiPay", "Eko"), or null
        /// when it is not a money-transfer gateway at all (a recharge / BBPS / AEPS API). The same
        /// test the router uses, so a provider offered on a DMT routing screen can actually carry
        /// a transfer.
        /// </summary>
        public static string? DmtFamilyOf(string? providerName) => KindOf(providerName)?.ToString();

        // ---- Routing ---------------------------------------------------------------------------

        /// <summary>
        /// Every usable gateway, in DMT Settings Sequence order (ties keep the older rail first:
        /// JaiJui, Nexmint, RabiPay, Eko). One gateway per provider row.
        /// </summary>
        private async Task<List<Rail>> ResolveRails()
        {
            var rows = (await _dmtRepo.GetAll())
                .Where(s => s.IsActive)
                .OrderBy(s => s.Sequence)
                .ThenBy(s => s.DMTSettingID)
                .ToList();
            var providers = (await _providerRepo.GetAll())
                .Where(p => p.IsActive && !p.IsDelete)
                .ToList();

            var rails = new List<Rail>();
            foreach (var row in rows)
            {
                Rail? rail;
                try { rail = RailForRow(row, providers); }
                catch (Exception ex) { _logger.Write(ex); rail = null; }

                if (rail == null)
                {
                    _logger.Write($"DMT Settings row {row.DMTSettingID} ('{row.Name}', ProviderCode '{row.ProviderCode}') is active "
                                  + "but matches no active JaiJui / Nexmint / RabiPay / Eko provider in Add API — skipped.");
                    continue;
                }
                if (rail.ProviderID > 0 && rails.Any(r => r.ProviderID == rail.ProviderID)) continue;
                rails.Add(rail);
            }

            return rails
                .Select((r, i) => (r, i))
                .OrderBy(x => x.r.Sequence)
                .ThenBy(x => x.i)
                .Select(x => x.r)
                .ToList();
        }

        /// <summary>
        /// The provider a DMT Settings row points at. Exact provider name first (ProviderCode, then
        /// Name, then DisplayName); failing that, the row's family ("RabiPay", "Rabi Pay DMT"…) picks
        /// the active provider row of that family — so a row typed slightly differently from the
        /// "Add API" name still routes instead of silently falling to "service unavailable".
        /// </summary>
        private static Rail? RailForRow(DMTSetting row, List<ProviderMaster> providers)
        {
            var names = new[] { row.ProviderCode, row.Name, row.DisplayName }
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .ToList();

            foreach (var name in names)
            {
                var exact = providers.FirstOrDefault(p => p.ProviderName.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
                if (exact != null && BuildRail(exact, row.Sequence) is Rail r) return r;
            }

            foreach (var name in names)
            {
                var kind = KindOf(name);
                if (kind == null) continue;
                var p = providers
                    .Where(x => KindOf(x.ProviderName) == kind)
                    .OrderBy(x => x.ProviderID)
                    .FirstOrDefault();
                if (p != null && BuildRail(p, row.Sequence) is Rail r) return r;

                // Legacy JaiJui: credentials on the DMT row itself, no linked provider (ProviderID 0).
                if (kind == RailKind.JaiJui)
                    return new Rail
                    {
                        Kind = RailKind.JaiJui,
                        ProviderID = 0,
                        ProviderName = name,
                        Sequence = row.Sequence,
                        JaiJui = new JaiJuiGatewayInfo
                        {
                            Credentials = new JaiJuiCredentials
                            {
                                Mobile = row.UserName,   // registered mobile (KeyData header)
                                ApiToken = row.Token,    // API token          (KeyData header)
                                AuthCode = row.WalletID  // auth code          (request body)
                            },
                            ProviderName = name,
                            Sequence = row.Sequence
                        }
                    };
            }
            return null;
        }

        /// <summary>The rail for a provider that took a transfer — active or not (for status enquiry).</summary>
        private async Task<Rail?> RailForProvider(int providerID)
        {
            var p = await _providerRepo.GetByID(providerID);
            if (p == null) return null;
            return BuildRail(p, 0);
        }

        private static RailKind? KindOf(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            if (JaiJuiProviderResolver.IsJaiJui(name)) return RailKind.JaiJui;
            if (NexmintProviderResolver.IsNexmint(name)) return RailKind.Nexmint;
            if (RabiPayProviderResolver.IsRabiPay(name)) return RailKind.RabiPay;
            if (EkoProviderResolver.IsEko(name) && !EkoProviderResolver.IsRecharge(name)) return RailKind.Eko;
            return null;
        }

        private static Rail? BuildRail(ProviderMaster p, int sequence) => KindOf(p.ProviderName) switch
        {
            RailKind.JaiJui => new Rail
            {
                Kind = RailKind.JaiJui, ProviderID = p.ProviderID, ProviderName = p.ProviderName, Sequence = sequence,
                JaiJui = new JaiJuiGatewayInfo
                {
                    Credentials = JaiJuiProviderResolver.CredentialsFrom(p),
                    ProviderID = p.ProviderID, ProviderName = p.ProviderName, Sequence = sequence
                }
            },
            RailKind.Nexmint => new Rail
            {
                Kind = RailKind.Nexmint, ProviderID = p.ProviderID, ProviderName = p.ProviderName, Sequence = sequence,
                Nexmint = new NexmintGatewayInfo
                {
                    Credentials = NexmintProviderResolver.CredentialsFrom(p),
                    ProviderID = p.ProviderID, ProviderName = p.ProviderName, Sequence = sequence
                }
            },
            RailKind.RabiPay => new Rail
            {
                Kind = RailKind.RabiPay, ProviderID = p.ProviderID, ProviderName = p.ProviderName, Sequence = sequence,
                RabiPay = new RabiPayGatewayInfo
                {
                    Credentials = RabiPayProviderResolver.CredentialsFrom(p),
                    ProviderID = p.ProviderID, ProviderName = p.ProviderName, Sequence = sequence
                }
            },
            RailKind.Eko => new Rail
            {
                Kind = RailKind.Eko, ProviderID = p.ProviderID, ProviderName = p.ProviderName, Sequence = sequence,
                Eko = new EkoAccount { Provider = p, Credentials = EkoProviderResolver.CredentialsFrom(p), Sequence = sequence }
            },
            _ => null
        };

        private sealed record RoutePlan(List<Rail> Rails, string Rule, string Refusal);

        /// <summary>
        /// Which gateways may take this transfer, in order. First rule that applies wins:
        ///
        ///   1. User-wise DMT Routing — the retailer has a mapping: ONLY the mapped provider(s).
        ///   2. DMT Range Routing     — a band covers the amount: ONLY that band's provider(s).
        ///   3. DMT Settings Sequence — every active gateway, lowest Sequence first.
        ///
        /// Within the chosen list an explicit decline fails over to the next entry, so with no rule
        /// a JaiJui "FAILURE" hands the transfer to RabiPay. A rule that names a provider which is
        /// not an active gateway (switched off in Add API or DMT Settings) refuses the transfer
        /// rather than quietly sending it through a provider the admin did not choose.
        /// </summary>
        private async Task<RoutePlan> PlanRoute(List<Rail> rails, BankTransferContext context)
        {
            if (context.UserID > 0)
            {
                var userMapped = (await _userwiseRepo.GetByUserID(context.UserID))
                    .Where(m => !m.IsDeleted && m.ProviderID > 0 && Applies(m.OperatorID, m.ServiceID, context))
                    .OrderBy(m => m.UserwiseDMTMappingID)
                    .Select(m => m.ProviderID)
                    .Distinct()
                    .ToList();
                if (userMapped.Count > 0)
                    return await Restrict(rails, userMapped, "user-wise DMT routing");
            }

            var rangeMapped = (await _rangeRepo.GetAll())
                .Where(r => !r.IsDelete && !r.IsDeleted && r.ProviderID > 0
                            && context.Amount >= r.FromAmount && context.Amount <= r.ToAmount
                            && Applies(r.OperatorID, r.ServiceID, context))
                .OrderBy(r => r.FromAmount)
                .ThenBy(r => r.RangeWiseSequenceID)
                .Select(r => r.ProviderID)
                .Distinct()
                .ToList();
            if (rangeMapped.Count > 0)
                return await Restrict(rails, rangeMapped, "DMT range routing");

            return new RoutePlan(rails, "DMT Settings sequence", string.Empty);
        }

        private async Task<RoutePlan> Restrict(List<Rail> rails, List<int> providerIDs, string rule)
        {
            var chosen = providerIDs
                .Select(id => rails.FirstOrDefault(r => r.ProviderID == id))
                .Where(r => r != null)
                .Select(r => r!)
                .ToList();
            if (chosen.Count > 0) return new RoutePlan(chosen, rule, string.Empty);

            var names = new List<string>();
            foreach (var id in providerIDs)
                names.Add((await _providerRepo.GetByID(id))?.ProviderName ?? $"provider #{id}");
            return new RoutePlan(chosen, rule,
                $"Transfer not sent: {rule} sends this transfer only through {string.Join(" / ", names)}, "
                + "which is not an active DMT gateway (check Add API and DMT Settings).");
        }

        // A routing row applies when its operator and service match this transfer (0 = any).
        private static bool Applies(int operatorID, int serviceID, BankTransferContext context) =>
            (operatorID <= 0 || operatorID == context.OperatorID)
            && (serviceID <= 0 || serviceID == context.ServiceID);

        private static BankTransferStatusResult NotAnswered(string message) => new()
        {
            Status = StatusType.Pending,
            IsConfigured = false,
            Message = message
        };

        private async Task<BankTransferProviderResult> SendViaJaiJui(BankTransferContext context, JaiJuiGatewayInfo gateway)
        {
            var moneyTransferRequest = new MoneyTransferRequest
            {
                Mobile = context.SenderMobile,
                BankName = context.BankName,
                AccountNo = context.AccountNo,
                IFSC = context.IFSC,
                BeneficiaryID = context.BeneficiaryID,
                SenderID = context.SenderID,
                PaymentType = context.PaymentType,
                Amount = context.Amount,
                Name = context.BeneficiaryName,
                APIUserRequestID = context.ProviderRequestID
            };
            var resp = await _jaijui.MoneyTransfer(moneyTransferRequest, gateway.Credentials);

            var result = new BankTransferProviderResult
            {
                IsConfigured = true,
                ProviderID = gateway.ProviderID,
                ProviderRequestID = context.ProviderRequestID,
                ProviderRefNo = string.IsNullOrWhiteSpace(resp.TransactionID) ? resp.VendorID : resp.TransactionID,
                Message = resp.Message,
                // JaiJui reports its own charge on every transfer ("commission": -5.90). Carried
                // through so the recorded cost is what actually happened, not what we expected.
                ProviderCommission = resp.Commission != 0m ? resp.Commission : null,
                // Captured for the DMT provider log (raw response kept verbatim from JaiJui).
                RawRequest = System.Text.Json.JsonSerializer.Serialize(new
                {
                    Endpoint = "JaiJui MoneyTransfer",
                    moneyTransferRequest.Mobile,
                    moneyTransferRequest.BankName,
                    moneyTransferRequest.AccountNo,
                    moneyTransferRequest.IFSC,
                    moneyTransferRequest.PaymentType,
                    moneyTransferRequest.Amount,
                    moneyTransferRequest.Name,
                    moneyTransferRequest.APIUserRequestID
                }),
                RawResponse = string.IsNullOrWhiteSpace(resp.Data)
                    ? System.Text.Json.JsonSerializer.Serialize(new { resp.Success, resp.Status, resp.Message })
                    : resp.Data
            };

            // Transport failure (network / non-200 / unparseable) → fail so the pipeline refunds.
            if (!resp.Success)
            {
                result.Status = StatusType.Failed;
                if (string.IsNullOrWhiteSpace(result.Message)) result.Message = JaiJui.Message.ServiceUnavailable;
                result.ProviderRefNo = string.Empty;
                return result;
            }

            // Branch on the provider's own outcome (HTTP 200 is returned even for declines).
            switch ((resp.Status ?? string.Empty).Trim().ToUpperInvariant())
            {
                case JaiJui.Status.Success:
                    result.Status = StatusType.Success;
                    break;
                case JaiJui.Status.Process:
                    result.Status = StatusType.Pending;
                    break;
                default: // FAILURE or anything unrecognised
                    result.Status = StatusType.Failed;
                    result.ProviderRefNo = string.Empty;
                    // Only JaiJui's own explicit FAILURE is a decline safe to hand to the next gateway.
                    result.NothingMoved = string.Equals((resp.Status ?? string.Empty).Trim(), JaiJui.Status.Failure,
                        StringComparison.OrdinalIgnoreCase);
                    if (string.IsNullOrWhiteSpace(result.Message)) result.Message = JaiJui.Message.InvalidResponse;
                    break;
            }

            result.Message = await Rewrite(result.Message, result.ProviderID);
            return result;
        }

        private async Task<BankTransferStatusResult> StatusViaJaiJui(BankTransferStatusContext context, JaiJuiGatewayInfo gateway)
        {
            var statusRequest = new StatusCheckRequest { ID = context.ProviderRequestID };
            var resp = await _jaijui.StatusCheck(statusRequest, gateway.Credentials);

            var result = new BankTransferStatusResult
            {
                IsConfigured = true,
                ProviderID = gateway.ProviderID,
                Message = resp.Message,
                RawRequest = System.Text.Json.JsonSerializer.Serialize(new
                {
                    Endpoint = "JaiJui GetTransctionStatus",
                    ID = context.ProviderRequestID
                }),
                RawResponse = string.IsNullOrWhiteSpace(resp.Data)
                    ? System.Text.Json.JsonSerializer.Serialize(new { resp.Success, resp.Status, resp.Message })
                    : resp.Data
            };

            if (!resp.Success)
            {
                result.Status = StatusType.Pending;
                if (string.IsNullOrWhiteSpace(result.Message)) result.Message = JaiJui.Message.ServiceUnavailable;
                return result;
            }

            string reference = string.IsNullOrWhiteSpace(resp.TransactionID) ? resp.VendorID : resp.TransactionID;
            switch ((resp.Status ?? string.Empty).Trim().ToUpperInvariant())
            {
                case JaiJui.Status.Success:
                    result.Status = StatusType.Success;
                    result.ProviderRefNo = reference;
                    break;
                case JaiJui.Status.Failure:
                    result.Status = StatusType.Failed;
                    break;
                default: // PROCESS, or anything we do not recognise — leave it pending.
                    result.Status = StatusType.Pending;
                    break;
            }

            if (string.IsNullOrWhiteSpace(result.Message)) result.Message = resp.Description;
            result.Message = await Rewrite(result.Message, result.ProviderID);
            return result;
        }

        /// <summary>
        /// Nexmint payout. One call with the beneficiary on it — no sender to register, no
        /// beneficiary id — and the answer is ALWAYS "pending": the outcome arrives later on the
        /// webhook or from a status enquiry, both keyed on the order_id we send here.
        /// </summary>
        private async Task<BankTransferProviderResult> SendViaNexmint(BankTransferContext context, NexmintGatewayInfo gateway)
        {
            var payout = new NexmintRequests.PayoutRequest
            {
                OrderID = context.ProviderRequestID,
                PaymentMethod = context.PaymentType,
                AccountHolderName = context.BeneficiaryName,
                BankName = context.BankName,
                AccountNumber = context.AccountNo,
                IFSC = context.IFSC,
                // Nexmint wants the beneficiary's number; the pipeline carries the one the transfer
                // was keyed on, which for a payout is the number the retailer entered.
                Mobile = context.SenderMobile,
                Amount = context.Amount,
                Remark = context.Remark
            };
            var resp = await _nexmint.SendPayout(payout, gateway.Credentials);

            var result = new BankTransferProviderResult
            {
                IsConfigured = true,
                ProviderID = gateway.ProviderID,
                ProviderRequestID = context.ProviderRequestID,
                // Their transaction id until a UTR exists; the webhook/status reply replaces it.
                ProviderRefNo = resp.TransactionID,
                Message = resp.Message,
                RawRequest = System.Text.Json.JsonSerializer.Serialize(new
                {
                    Endpoint = "Nexmint fund-transfer",
                    payout.OrderID,
                    payout.PaymentMethod,
                    payout.AccountHolderName,
                    payout.BankName,
                    payout.AccountNumber,
                    payout.IFSC,
                    payout.Mobile,
                    payout.Amount,
                    payout.Remark
                }),
                RawResponse = string.IsNullOrWhiteSpace(resp.Data)
                    ? System.Text.Json.JsonSerializer.Serialize(new { resp.Success, resp.ApiSuccess, resp.HttpStatus, resp.Status, resp.Message })
                    : resp.Data
            };

            // No answer (network, timeout, HTTP 5xx). The payout may already exist upstream, so this
            // must stay PENDING — failing it here would refund the retailer for a transfer the bank
            // may still be making, and the status enquiry can resolve it from the same order_id.
            if (resp.Retryable)
            {
                result.Status = StatusType.Pending;
                result.ProviderRefNo = string.Empty;
                if (string.IsNullOrWhiteSpace(result.Message)) result.Message = Nexmint.Message.ServiceUnavailable;
                result.Message = await Rewrite(result.Message, result.ProviderID);
                return result;
            }

            // A refusal (400/401/403) or a reply that was not a Nexmint envelope. Nothing was
            // accepted, so fail and let the pipeline refund.
            if (!resp.Success || !resp.ApiSuccess)
            {
                result.Status = StatusType.Failed;
                result.ProviderRefNo = string.Empty;
                result.NothingMoved = true;
                if (string.IsNullOrWhiteSpace(result.Message)) result.Message = Nexmint.Message.InvalidResponse;
                result.Message = await Rewrite(result.Message, result.ProviderID);
                return result;
            }

            result.Status = MapNexmintStatus(resp.Status, StatusType.Pending);
            if (result.Status == StatusType.Failed) { result.ProviderRefNo = string.Empty; result.NothingMoved = true; }
            result.Message = await Rewrite(result.Message, result.ProviderID);
            return result;
        }

        private async Task<BankTransferStatusResult> StatusViaNexmint(BankTransferStatusContext context, NexmintGatewayInfo gateway)
        {
            // Asked by order_id — our own reference, which we always have. Their transaction_id is
            // only on the initiation reply, and a transfer whose reply never arrived is exactly the
            // one most in need of an enquiry.
            var statusRequest = new NexmintRequests.PayoutStatusRequest { OrderID = context.ProviderRequestID };
            var resp = await _nexmint.GetPayoutStatus(statusRequest, gateway.Credentials);

            var result = new BankTransferStatusResult
            {
                IsConfigured = true,
                ProviderID = gateway.ProviderID,
                Message = resp.Message,
                RawRequest = System.Text.Json.JsonSerializer.Serialize(new
                {
                    Endpoint = "Nexmint fund-transfer/status",
                    OrderID = context.ProviderRequestID
                }),
                RawResponse = string.IsNullOrWhiteSpace(resp.Data)
                    ? System.Text.Json.JsonSerializer.Serialize(new { resp.Success, resp.ApiSuccess, resp.HttpStatus, resp.Status, resp.Message })
                    : resp.Data
            };

            // Unreachable, unparseable, or an enquiry Nexmint refused — including "Invalid order_id",
            // which reads like proof the payout does not exist but is also what a merchant-mismatch
            // or a credential swap looks like. An enquiry is never allowed to be the thing that
            // refunds a transfer; only a status the provider actually stated is.
            if (resp.Retryable || !resp.Success || !resp.ApiSuccess)
            {
                result.Status = StatusType.Pending;
                if (string.IsNullOrWhiteSpace(result.Message)) result.Message = Nexmint.Message.ServiceUnavailable;
                result.Message = await Rewrite(result.Message, result.ProviderID);
                return result;
            }

            result.Status = MapNexmintStatus(resp.Status, StatusType.Pending);
            if (result.Status == StatusType.Success)
                result.ProviderRefNo = string.IsNullOrWhiteSpace(resp.UtrNumber) ? resp.TransactionID : resp.UtrNumber;

            result.Message = await Rewrite(result.Message, result.ProviderID);
            return result;
        }

        /// <summary>
        /// Nexmint's status word, as the settlement pipeline's. Anything unrecognised stays on the
        /// caller's default — pending — because an unknown word is not a failure.
        /// </summary>
        private static string MapNexmintStatus(string? status, string fallback) =>
            (status ?? string.Empty).Trim().ToUpperInvariant() switch
            {
                Nexmint.Status.Success => StatusType.Success,
                Nexmint.Status.Failed => StatusType.Failed,
                Nexmint.Status.Pending => StatusType.Pending,
                _ => fallback
            };

        /// <summary>
        /// RabiPay payout (api.rabipay.in). Same contract as Nexmint's — one call with the
        /// beneficiary on it, no sender to register, and the answer is ALWAYS "pending": the outcome
        /// arrives on the webhook or from a status enquiry, both keyed on the order_id we send here
        /// (our ProviderRequestID).
        /// </summary>
        private async Task<BankTransferProviderResult> SendViaRabiPay(BankTransferContext context, RabiPayGatewayInfo gateway)
        {
            var payout = new RabiPayRequests.PayoutRequest
            {
                OrderID = context.ProviderRequestID,
                PaymentMethod = context.PaymentType,
                AccountHolderName = context.BeneficiaryName,
                BankName = context.BankName,
                AccountNumber = context.AccountNo,
                IFSC = context.IFSC,
                // RabiPay wants the beneficiary's number; the pipeline carries the one the transfer
                // was keyed on, which for a payout is the number the retailer entered.
                Mobile = context.SenderMobile,
                Amount = context.Amount,
                Remark = context.Remark
            };
            var resp = await _rabipay.SendPayout(payout, gateway.Credentials);

            var result = new BankTransferProviderResult
            {
                IsConfigured = true,
                ProviderID = gateway.ProviderID,
                ProviderRequestID = context.ProviderRequestID,
                // Their transaction id until a UTR exists; the webhook/status reply replaces it.
                ProviderRefNo = resp.TransactionID,
                Message = resp.Message,
                RawRequest = System.Text.Json.JsonSerializer.Serialize(new
                {
                    Endpoint = "RabiPay fund-transfer",
                    payout.OrderID,
                    payout.PaymentMethod,
                    payout.AccountHolderName,
                    payout.BankName,
                    payout.AccountNumber,
                    payout.IFSC,
                    payout.Mobile,
                    payout.Amount,
                    payout.Remark
                }),
                RawResponse = string.IsNullOrWhiteSpace(resp.Data)
                    ? System.Text.Json.JsonSerializer.Serialize(new { resp.Success, resp.ApiSuccess, resp.HttpStatus, resp.Status, resp.Message })
                    : resp.Data
            };

            // No answer (network, timeout, HTTP 5xx). The payout may already exist upstream, so this
            // must stay PENDING — failing it here would refund the retailer for a transfer the bank
            // may still be making, and the status enquiry can resolve it from the same order_id.
            //
            // "Duplicate order ID" belongs here too: it means RabiPay ALREADY holds a payout under
            // this order_id (an earlier attempt whose reply we never saw). Refunding on it would pay
            // the retailer back for a transfer that is going ahead; the enquiry settles it instead.
            if (resp.Retryable || IsRabiPayDuplicateOrder(resp.Message))
            {
                result.Status = StatusType.Pending;
                result.ProviderRefNo = string.Empty;
                if (string.IsNullOrWhiteSpace(result.Message)) result.Message = RabiPay.Message.ServiceUnavailable;
                result.Message = await Rewrite(result.Message, result.ProviderID);
                return result;
            }

            // A refusal (400/401/403) or a reply that was not a RabiPay envelope. Nothing was
            // accepted, so fail and let the pipeline refund.
            if (!resp.Success || !resp.ApiSuccess)
            {
                result.Status = StatusType.Failed;
                result.ProviderRefNo = string.Empty;
                result.NothingMoved = true;
                if (string.IsNullOrWhiteSpace(result.Message)) result.Message = RabiPay.Message.InvalidResponse;
                result.Message = await Rewrite(result.Message, result.ProviderID);
                return result;
            }

            result.Status = MapRabiPayStatus(resp.Status, StatusType.Pending);
            if (result.Status == StatusType.Failed) { result.ProviderRefNo = string.Empty; result.NothingMoved = true; }
            result.Message = await Rewrite(result.Message, result.ProviderID);
            return result;
        }

        private async Task<BankTransferStatusResult> StatusViaRabiPay(BankTransferStatusContext context, RabiPayGatewayInfo gateway)
        {
            // Asked by order_id — our own reference, which we always have. Their transaction_id is
            // only on the initiation reply, and a transfer whose reply never arrived is exactly the
            // one most in need of an enquiry.
            var statusRequest = new RabiPayRequests.PayoutStatusRequest { OrderID = context.ProviderRequestID };
            var resp = await _rabipay.GetPayoutStatus(statusRequest, gateway.Credentials);

            var result = new BankTransferStatusResult
            {
                IsConfigured = true,
                ProviderID = gateway.ProviderID,
                Message = resp.Message,
                RawRequest = System.Text.Json.JsonSerializer.Serialize(new
                {
                    Endpoint = "RabiPay fund-transfer/status",
                    OrderID = context.ProviderRequestID
                }),
                RawResponse = string.IsNullOrWhiteSpace(resp.Data)
                    ? System.Text.Json.JsonSerializer.Serialize(new { resp.Success, resp.ApiSuccess, resp.HttpStatus, resp.Status, resp.Message })
                    : resp.Data
            };

            // Unreachable, unparseable, or an enquiry RabiPay refused — including "Invalid order_id",
            // which reads like proof the payout does not exist but is also what a merchant-mismatch
            // or a credential swap looks like. An enquiry is never allowed to be the thing that
            // refunds a transfer; only a status the provider actually stated is.
            if (resp.Retryable || !resp.Success || !resp.ApiSuccess)
            {
                result.Status = StatusType.Pending;
                if (string.IsNullOrWhiteSpace(result.Message)) result.Message = RabiPay.Message.ServiceUnavailable;
                result.Message = await Rewrite(result.Message, result.ProviderID);
                return result;
            }

            result.Status = MapRabiPayStatus(resp.Status, StatusType.Pending);
            if (result.Status == StatusType.Success)
                result.ProviderRefNo = string.IsNullOrWhiteSpace(resp.UtrNumber) ? resp.TransactionID : resp.UtrNumber;

            result.Message = await Rewrite(result.Message, result.ProviderID);
            return result;
        }

        /// <summary>
        /// RabiPay's status word, as the settlement pipeline's. Anything unrecognised stays on the
        /// caller's default — pending — because an unknown word is not a failure.
        /// </summary>
        private static string MapRabiPayStatus(string? status, string fallback) =>
            (status ?? string.Empty).Trim().ToUpperInvariant() switch
            {
                RabiPay.Status.Success => StatusType.Success,
                RabiPay.Status.Failed => StatusType.Failed,
                RabiPay.Status.Pending => StatusType.Pending,
                _ => fallback
            };

        // RabiPay's own wording for an order_id it has already seen: "Invalid or Duplicate order ID".
        private static bool IsRabiPayDuplicateOrder(string? message) =>
            !string.IsNullOrWhiteSpace(message) &&
            message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) &&
            message.Contains("order", StringComparison.OrdinalIgnoreCase);

        // ---- Eko (EPS) — pure DMT, Fino or Levin rail ------------------------------------------

        /// <summary>
        /// Eko is a pure-DMT rail: the sender is onboarded and eKYC'd at Eko, the recipient is
        /// registered at Eko, and every transfer carries an OTP Eko sent to the sender a moment
        /// earlier (EkoDmt/SendTransferOtp). The transfer therefore needs three things a payout
        /// rail never does — Eko's recipient_id, the OTP and its otp_ref_id — which the DMT
        /// request carries as ProviderRecipientID / ProviderOtp / ProviderOtpRefID.
        /// </summary>
        private async Task<BankTransferProviderResult> SendViaEko(BankTransferContext context, EkoAccount account)
        {
            var result = new BankTransferProviderResult
            {
                IsConfigured = true,
                ProviderID = account.Provider.ProviderID,
                ProviderRequestID = context.ProviderRequestID,
                Status = StatusType.Failed
            };

            string recipient = string.IsNullOrWhiteSpace(context.ProviderRecipientID) ? context.BeneficiaryID : context.ProviderRecipientID;
            string refused =
                decimal.Truncate(context.Amount) != context.Amount ? "Eko accepts whole-rupee transfers only." :
                string.IsNullOrWhiteSpace(context.SenderMobile) ? "Sender mobile is required for an Eko transfer." :
                !long.TryParse(recipient, out _) ? "Eko recipient id is required — add the beneficiary at Eko first." :
                string.IsNullOrWhiteSpace(context.ProviderOtp) || string.IsNullOrWhiteSpace(context.ProviderOtpRefID)
                    ? "Transfer OTP is required — send the OTP to the sender first." : string.Empty;
            if (refused.Length > 0)
            {
                // Never sent, so nothing moved: a plain failure refunds the retailer.
                result.NothingMoved = true;
                result.Message = refused;
                result.RawRequest = "Eko transfer not sent: " + refused;
                return result;
            }

            string userCode = await _ekoAccounts.GetUserCode(context.UserID);
            var args = new Dictionary<string, object?>
            {
                ["recipient_id"] = long.Parse(recipient),
                ["amount"] = (long)context.Amount,
                ["customer_id"] = context.SenderMobile,
                ["otp"] = context.ProviderOtp,
                ["otp_ref_id"] = context.ProviderOtpRefID,
                ["client_ref_id"] = EkoProviderResolver.ClientRef(context.ProviderRequestID),
            };
            string slug = EkoEndpoints.DmtInitiateTransfer;
            if (account.IsLevin)
            {
                slug = EkoEndpoints.LevinInitiateTransfer;
                if (!string.IsNullOrWhiteSpace(userCode)) args["user_code"] = userCode;
                args["timestamp"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                args["currency"] = "INR";
                args["channel"] = 2;
                args["state"] = "1";
                args["recipient_id_type"] = 1;
                args["latlong"] = string.IsNullOrWhiteSpace(context.Latitude) ? string.Empty : $"{context.Latitude},{context.Longitude}";
            }

            var reply = await _eko.Call(slug, args, account.Credentials);
            result.RawRequest = reply.RequestSummary;
            result.RawResponse = string.IsNullOrWhiteSpace(reply.Raw) ? reply.Message : reply.Raw;
            result.Message = reply.Message;
            result.ProviderRefNo = FirstNonBlank(reply.BankRef, reply.Tid);

            result.Status = MapEkoOutcome(reply, sending: true);
            if (result.Status == StatusType.Failed) { result.ProviderRefNo = string.Empty; result.NothingMoved = true; }
            if (string.IsNullOrWhiteSpace(result.Message))
                result.Message = result.Status == StatusType.Pending ? JaiJui.Message.ServiceUnavailable : JaiJui.Message.InvalidResponse;

            result.Message = await Rewrite(result.Message, result.ProviderID);
            return result;
        }

        private async Task<BankTransferStatusResult> StatusViaEko(BankTransferStatusContext context, EkoAccount account)
        {
            var reply = await _eko.Call(EkoEndpoints.TransactionInquiry,
                new Dictionary<string, object?> { ["client_ref_id"] = EkoProviderResolver.ClientRef(context.ProviderRequestID) },
                account.Credentials);

            var result = new BankTransferStatusResult
            {
                IsConfigured = true,
                ProviderID = account.Provider.ProviderID,
                RawRequest = reply.RequestSummary,
                RawResponse = string.IsNullOrWhiteSpace(reply.Raw) ? reply.Message : reply.Raw,
                Message = reply.Message,
                Status = MapEkoOutcome(reply, sending: false)
            };
            if (result.Status == StatusType.Success) result.ProviderRefNo = FirstNonBlank(reply.BankRef, reply.Tid);
            result.Message = await Rewrite(result.Message, result.ProviderID);
            return result;
        }

        /// <summary>
        /// Eko's tx_status: 0 success, 1 failed, 2 awaited, 3 refund pending, 4 refunded, 5 hold.
        /// "Refund pending" is NOT a failure yet — Eko gives the money back only after the
        /// customer's refund OTP (EkoAdmin/InitiateRefund), so refunding the retailer now would
        /// pay twice. An enquiry that does not find the transaction (status 69, which Eko pairs
        /// with tx_status "1") is also left pending: after a timeout, "not found yet" is exactly
        /// what an in-flight transfer looks like.
        /// </summary>
        private static string MapEkoOutcome(Fino.EkoApi.Responses.EkoResponse reply, bool sending)
        {
            if (!reply.Attempted) return sending ? StatusType.Failed : StatusType.Pending;
            if (!reply.Received)
                return sending && reply.HttpStatus >= 400 && reply.HttpStatus < 500 ? StatusType.Failed : StatusType.Pending;
            if (!sending && reply.Status == 69) return StatusType.Pending;

            switch (reply.TxStatus.Trim())
            {
                case "0": return StatusType.Success;
                case "1": return reply.Status == 0 || sending ? StatusType.Failed : StatusType.Pending;
                case "4": return StatusType.Failed;
                case "2": case "3": case "5": return StatusType.Pending;
            }

            // No tx_status: a non-zero envelope status with no tid is a plain refusal when sending
            // (wrong OTP 302, insufficient balance 347, limit 945 …). Anything else waits.
            if (sending && reply.IsClearRejection) return StatusType.Failed;
            return StatusType.Pending;
        }

        private static string FirstNonBlank(params string[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;

        /// <summary>The provider's wording, as the admin wants it said. Never throws.</summary>
        private async Task<string> Rewrite(string message, int providerID)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(message)) return message;
                return await _messageRules.Apply(message, providerID, 0, MessageChannel.All);
            }
            catch (Exception ex) { _logger.Write(ex); return message; }
        }
    }
}
