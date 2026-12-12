using System.Globalization;
using Fino.EkoApi.Endpoints;
using Fino.EkoApi.Responses;
using Fino.EkoApi.Services;
using FintechApp.Entities;
using FintechApp.Interfaces.Providers;
using FintechApp.Interfaces.Repositories;
using FintechApp.Responses.ProviderGateway;
using FintechApp.StaticModels;

namespace FintechApp.Providers.Coded
{
    /// <summary>
    /// Eko BBPS / recharge, as a compiled integration (every Eko call is HMAC-signed, which an
    /// endpoint template cannot do).
    ///
    /// The route's OpCode ("Setting → Configuration", per operator) carries what Eko needs to
    /// know about the biller, separated by "|":
    ///
    ///   operator_id | category | name-of-Param1 | name-of-Param2 | name-of-Param3
    ///
    ///   53|8                      electricity biller 53, category 8 (Electricity)
    ///   190|8|district_discome    UPPCL: Param1 is sent as district_discome
    ///   1|5                       prepaid mobile: operator 1, the Mobile Prepaid category id
    ///
    /// operator_id and category come from EkoBbps/GetOperators and EkoBbps/GetCategories — the
    /// live lists are authoritative, so nothing is hard-coded here.
    /// </summary>
    public abstract class EkoBillerProviderBase : CodedProviderBase
    {
        protected readonly IEkoApiService Eko;
        private readonly IProviderMasterRepository _providerRepo;
        private readonly IUserRepository _users;

        protected EkoBillerProviderBase(IEkoApiService eko, IProviderMasterRepository providerRepo,
            IUserRepository users, IProviderRequestResponseLogRepository logRepo) : base(logRepo)
        {
            Eko = eko;
            _providerRepo = providerRepo;
            _users = users;
        }

        /// <summary>Recharge skips Bill Fetch; BBPS reads the bill first for the customer name.</summary>
        protected abstract bool FetchBeforePay { get; }

        protected sealed record OpCode(string OperatorId, string Category, string[] ParamNames)
        {
            public bool IsValid => long.TryParse(OperatorId, out _) && long.TryParse(Category, out _);
        }

        protected static OpCode ParseOpCode(string? raw)
        {
            var parts = (raw ?? string.Empty).Split('|').Select(p => p.Trim()).ToArray();
            return new OpCode(parts.ElementAtOrDefault(0) ?? string.Empty, parts.ElementAtOrDefault(1) ?? string.Empty,
                parts.Skip(2).ToArray());
        }

        private static void AddParams(Dictionary<string, object?> args, OpCode op, params string[] values)
        {
            for (int i = 0; i < op.ParamNames.Length && i < values.Length; i++)
                if (!string.IsNullOrWhiteSpace(op.ParamNames[i]) && !string.IsNullOrWhiteSpace(values[i]))
                    args[op.ParamNames[i]] = values[i];
        }

        private async Task<(string Name, string Mobile)> Customer(int userID, string consumer)
        {
            var user = userID > 0 ? await _users.GetUserById(userID) : null;
            string name = !string.IsNullOrWhiteSpace(user?.PersonName) ? user!.PersonName : user?.FirmName ?? "Customer";
            string mobile = consumer.Length == 10 && consumer.All(char.IsDigit) && "6789".Contains(consumer[0])
                ? consumer : user?.MobileNumber ?? consumer;
            return (name, mobile);
        }

        // ---- transaction ---------------------------------------------------------

        public override async Task<RechargeProviderResult?> Dispatch(
            ProviderMaster provider, ProviderConfiguration route, RechargeDispatchContext context)
        {
            var creds = EkoProviderResolver.CredentialsFrom(provider);
            var op = ParseOpCode(route.OpCode);
            var result = new RechargeProviderResult
            {
                ProviderID = provider.ProviderID,
                ProviderRequestID = context.ProviderRequestID,
                ProviderCommission = route.AdminComm > 0 ? route.AdminComm : null,
            };

            if (!op.IsValid || !creds.IsComplete)
            {
                // Never sent: nothing at risk, the gateway may try the next provider.
                result.Status = StatusType.Failed;
                result.IsConfigured = false;
                result.Message = !creds.IsComplete
                    ? "Eko credentials are incomplete on the provider row."
                    : $"Eko operator code '{route.OpCode}' must be 'operator_id|category'.";
                return result;
            }

            var (name, mobile) = await Customer(context.UserID, context.ConsumerNumber);
            string clientRef = EkoProviderResolver.ClientRef(context.ProviderRequestID);
            string sourceIp = string.IsNullOrWhiteSpace(context.IPAddress) ? "127.0.0.1" : context.IPAddress;

            string customerName = string.Empty;
            if (FetchBeforePay)
            {
                var fetchArgs = new Dictionary<string, object?>
                {
                    ["phone_operator_code"] = op.OperatorId,
                    ["utility_acc_no"] = context.ConsumerNumber,
                    ["confirmation_mobile_no"] = mobile,
                    ["sender_name"] = name,
                    ["category"] = op.Category,
                    ["client_ref_id"] = clientRef,
                    ["source_ip"] = sourceIp,
                };
                AddParams(fetchArgs, op, context.Param1, context.Param2, context.Param3);
                var bill = await Eko.Call(EkoEndpoints.BbpsFetchBill, fetchArgs, creds);
                await WriteLog(provider.ProviderID, context.UserID, context.TransactionMasterID, context.ServiceID,
                    context.IPAddress, "Eko FetchBill (before pay) " + bill.RequestSummary, Body(bill));
                if (bill.ResponseTypeId == 1052) customerName = bill.Str("utilitycustomername");
            }

            var args = new Dictionary<string, object?>
            {
                ["phone_operator_code"] = op.OperatorId,
                ["utility_acc_no"] = context.ConsumerNumber,
                ["confirmation_mobile_no"] = mobile,
                ["sender_name"] = name,
                ["category"] = long.Parse(op.Category),
                ["amount"] = context.Amount,
                ["client_ref_id"] = clientRef,
                ["source_ip"] = sourceIp,
            };
            if (!string.IsNullOrWhiteSpace(customerName)) args["utilitycustomername"] = customerName;
            AddParams(args, op, context.Param1, context.Param2, context.Param3);

            var reply = await Eko.Call(EkoEndpoints.BbpsPayBill, args, creds);
            await WriteLog(provider.ProviderID, context.UserID, context.TransactionMasterID, context.ServiceID,
                context.IPAddress, "Eko PayBill " + reply.RequestSummary, Body(reply));

            result.RawResponse = Truncate(Body(reply), 4000);
            result.ProviderRefNo = reply.Tid;
            result.Status = Outcome(reply, sending: true);
            if (reply.Dec("balance") > 0) result.ProviderClosingBalance = reply.Dec("balance");
            result.Message = string.IsNullOrWhiteSpace(reply.Message) ? DefaultMessageFor(result.Status) : reply.Message;
            return result;
        }

        // ---- bill fetch ----------------------------------------------------------

        public override async Task<CodedBillFetchResult?> FetchBill(
            ProviderMaster provider, ProviderConfiguration route, BillFetchContext context)
        {
            var creds = EkoProviderResolver.CredentialsFrom(provider);
            var op = ParseOpCode(route.OpCode);
            if (!op.IsValid || !creds.IsComplete)
                return new CodedBillFetchResult("Eko is not configured for this biller.", null);

            var (name, mobile) = await Customer(context.UserID, context.ConsumerNumber);
            var args = new Dictionary<string, object?>
            {
                ["phone_operator_code"] = op.OperatorId,
                ["utility_acc_no"] = context.ConsumerNumber,
                ["confirmation_mobile_no"] = mobile,
                ["sender_name"] = name,
                ["category"] = op.Category,
                ["client_ref_id"] = Eko.NewClientRefId("BF"),
                ["source_ip"] = string.IsNullOrWhiteSpace(context.IPAddress) ? "127.0.0.1" : context.IPAddress,
            };
            AddParams(args, op, context.Param1, context.Param2, context.Param3);

            var reply = await Eko.Call(EkoEndpoints.BbpsFetchBill, args, creds);
            await WriteLog(provider.ProviderID, context.UserID, 0, context.ServiceID, context.IPAddress,
                "Eko FetchBill " + reply.RequestSummary, Body(reply));

            if (!reply.Attempted || !reply.Received) return new CodedBillFetchResult(reply.Message, null);

            bool ok = reply.ResponseTypeId == 1052;
            decimal amount = reply.Dec("amount");
            return new CodedBillFetchResult(StatusType.Ok, new BillFetchResponse
            {
                Status = ok ? StatusType.Success : StatusType.Failed,
                OperatorID = context.OperatorID,
                ProviderID = provider.ProviderID,
                CustomerName = reply.Str("utilitycustomername"),
                BillAmount = ok && amount > 0 ? amount : null,
                DueDate = reply.Str("billDueDate"),
                BillDate = reply.Str("billdate") == "null" ? string.Empty : reply.Str("billdate"),
                BillNumber = reply.Str("bbpstrxnrefid"),
                Message = reply.Message,
                RawResponse = Truncate(Body(reply), 4000),
            });
        }

        // ---- status --------------------------------------------------------------

        public override async Task<ProviderStatusResult?> CheckStatus(ProviderMaster provider, ProviderStatusContext context)
        {
            var reply = await Eko.Call(EkoEndpoints.TransactionInquiry,
                new Dictionary<string, object?> { ["client_ref_id"] = EkoProviderResolver.ClientRef(context.ProviderRequestID) },
                EkoProviderResolver.CredentialsFrom(provider));

            await WriteLog(provider.ProviderID, context.UserID, context.TransactionMasterID, context.ServiceID,
                context.IPAddress, "Eko TransactionInquiry " + reply.RequestSummary, Body(reply));

            var status = Outcome(reply, sending: false);
            return new ProviderStatusResult
            {
                Status = status,
                ProviderRefNo = string.IsNullOrWhiteSpace(reply.Tid) ? context.ProviderRequestID : reply.Tid,
                RawResponse = Truncate(Body(reply), 4000),
                Message = string.IsNullOrWhiteSpace(reply.Message) ? DefaultMessageFor(status) : reply.Message,
            };
        }

        // ---- balance -------------------------------------------------------------

        public override async Task<CodedBalanceResult?> CheckBalance(ProviderMaster provider)
        {
            var creds = EkoProviderResolver.CredentialsFrom(provider);
            var reply = await Eko.Call(EkoEndpoints.GetWalletBalance, new Dictionary<string, object?>
            {
                ["customer_id"] = creds.InitiatorId,
                ["customer_id_type"] = "mobile_number",
            }, creds);

            var result = new ProviderBalanceResponse
            {
                ProviderID = provider.ProviderID,
                ProviderName = provider.ProviderName,
                ExtractedValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                RawResponse = Truncate(Body(reply), 4000),
            };

            if (!reply.IsSuccess)
            {
                result.Status = StatusType.Failed;
                result.Message = string.IsNullOrWhiteSpace(reply.Message) ? Messages.Provider.Message.ProviderUnreachable : reply.Message;
                return new CodedBalanceResult(StatusType.Ok, result);
            }

            decimal balance = reply.Dec("balance");
            result.Status = StatusType.Success;
            result.RechargeBalance = balance;
            result.Message = Messages.Provider.Message.BalanceFetched;
            result.ExtractedValues["Balance"] = balance.ToString(CultureInfo.InvariantCulture);

            provider.RechargeBalance = balance;
            if (Family == ServiceKinds.DMT) provider.DMTBalance = balance;
            await _providerRepo.Update(provider);
            return new CodedBalanceResult(StatusType.Ok, result);
        }

        // ---- money rules ---------------------------------------------------------

        /// <summary>
        /// tx_status 0 success · 1 failed · 2 awaited · 3 refund pending · 4 refunded · 5 hold.
        /// An enquiry that cannot find the transaction (status 69) stays pending — it may simply
        /// not have reached Eko's books yet. A payment with no readable answer stays pending.
        /// </summary>
        internal static string Outcome(EkoResponse reply, bool sending)
        {
            if (!reply.Attempted) return sending ? StatusType.Failed : StatusType.Pending;
            if (!reply.Received)
                return sending && reply.HttpStatus >= 400 && reply.HttpStatus < 500 ? StatusType.Failed : StatusType.Pending;
            if (!sending && reply.Status == 69) return StatusType.Pending;

            switch (reply.TxStatus.Trim())
            {
                case "0": return StatusType.Success;
                case "1": case "4": return StatusType.Failed;
                case "2": case "3": case "5": return StatusType.Pending;
            }
            if (sending && reply.IsClearRejection) return StatusType.Failed;
            return StatusType.Pending;
        }

        protected static string Body(EkoResponse r) => string.IsNullOrWhiteSpace(r.Raw) ? r.Message : r.Raw;
    }

    /// <summary>An Eko row whose name contains "BBPS" (or any Eko row not claimed by the others).</summary>
    public class EkoBbpsCodedProvider : EkoBillerProviderBase
    {
        public EkoBbpsCodedProvider(IEkoApiService eko, IProviderMasterRepository providerRepo, IUserRepository users,
            IProviderRequestResponseLogRepository logRepo) : base(eko, providerRepo, users, logRepo) { }

        public override bool CanHandle(ProviderMaster provider) =>
            EkoProviderResolver.IsEko(provider.ProviderName) &&
            provider.ProviderName.Contains("bbps", StringComparison.OrdinalIgnoreCase);

        public override string Family => ServiceKinds.BBPS;
        protected override bool FetchBeforePay => true;
    }

    /// <summary>An Eko row whose name contains "Recharge": prepaid mobile / DTH through Eko's BBPS pay call.</summary>
    public class EkoRechargeCodedProvider : EkoBillerProviderBase
    {
        public EkoRechargeCodedProvider(IEkoApiService eko, IProviderMasterRepository providerRepo, IUserRepository users,
            IProviderRequestResponseLogRepository logRepo) : base(eko, providerRepo, users, logRepo) { }

        public override bool CanHandle(ProviderMaster provider) =>
            EkoProviderResolver.IsEko(provider.ProviderName) && EkoProviderResolver.IsRecharge(provider.ProviderName);

        public override string Family => ServiceKinds.Recharge;
        protected override bool FetchBeforePay => false;
    }

    /// <summary>
    /// Every other Eko row (DMT, DMT-Levin, AePS). Their money moves through the DMT rail and the
    /// Eko AePS / UPI services, not the recharge gateway — this adapter only answers the balance
    /// refresh on the "API Providers" screen and places the row in the DMT family.
    /// </summary>
    public class EkoAccountCodedProvider : EkoBillerProviderBase
    {
        public EkoAccountCodedProvider(IEkoApiService eko, IProviderMasterRepository providerRepo, IUserRepository users,
            IProviderRequestResponseLogRepository logRepo) : base(eko, providerRepo, users, logRepo) { }

        public override bool CanHandle(ProviderMaster provider) => EkoProviderResolver.IsEko(provider.ProviderName);
        public override string Family => ServiceKinds.DMT;
        protected override bool FetchBeforePay => false;

        public override Task<RechargeProviderResult?> Dispatch(ProviderMaster provider, ProviderConfiguration route, RechargeDispatchContext context)
            => Task.FromResult<RechargeProviderResult?>(null);

        public override Task<CodedBillFetchResult?> FetchBill(ProviderMaster provider, ProviderConfiguration route, BillFetchContext context)
            => Task.FromResult<CodedBillFetchResult?>(null);

        // CheckStatus is kept (the base's Transaction Inquiry on client_ref_id): it is the same
        // enquiry the DMT rail uses, so any path that asks this row about a transaction gets Eko's
        // answer under the same money rules.
    }
}
