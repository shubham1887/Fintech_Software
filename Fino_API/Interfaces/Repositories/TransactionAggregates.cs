namespace FintechApp.Interfaces.Repositories
{
    // Rows the dashboard, Today's Summary and the performance screens read instead of loading every
    // transaction of the period into memory. Each is summed IN SQL, so its size depends on how many
    // services / providers / days there are, not on how many transactions there were.

    /// <summary>
    /// One (service, status, r-offer) bucket of a period's transactions, with every money column the
    /// summaries read already summed. Status is kept as written so callers compare it exactly as
    /// they compared individual rows before.
    /// </summary>
    public sealed class TxnAggregateRow
    {
        public int ServiceID { get; set; }
        public string Status { get; set; } = string.Empty;
        public bool IsROffer { get; set; }
        public int Count { get; set; }
        /// <summary>Latest transaction time in the bucket: lets callers keep the old "most recent first" order of groups.</summary>
        public DateTime LastDateTime { get; set; }
        public decimal Amount { get; set; }
        public decimal AdminCommission { get; set; }
        /// <summary>Sum of DashboardService.SurchargeOf: |Charge|, else a negative retailer commission, else 0.</summary>
        public decimal SurchargeMargin { get; set; }
        public decimal AbsCharge { get; set; }
        public decimal Charge { get; set; }
        public decimal RetailerCommission { get; set; }
        public decimal DistributerCommission { get; set; }
        public decimal SuperDistributerCommission { get; set; }
        /// <summary>Positive tier commissions only: what the network was paid.</summary>
        public decimal PaidDownline { get; set; }
        /// <summary>Transactions where at least one tier commission was positive.</summary>
        public int PaidCount { get; set; }
        public decimal ROfferCommission { get; set; }
        public decimal TDS { get; set; }
    }

    /// <summary>Which transactions an aggregate covers: everyone, one user's own, or one network.</summary>
    public sealed class TxnScope
    {
        public int UserID { get; init; }
        public int DistributerUserID { get; init; }
        public int SuperDistributerUserID { get; init; }

        public static TxnScope All => new();
        public static TxnScope OwnOf(int userId) => new() { UserID = userId };
        public static TxnScope NetworkOf(int userId, bool isSuper) =>
            isSuper ? new() { SuperDistributerUserID = userId } : new() { DistributerUserID = userId };
    }

    /// <summary>A network's day per direct downline member (keyed by the child the money is attributed to).</summary>
    public sealed class TxnChildAggregateRow
    {
        public int ChildID { get; set; }
        public string Status { get; set; } = string.Empty;
        public int Count { get; set; }
        public decimal Amount { get; set; }
    }

    public sealed class TxnDayAmountRow
    {
        public int Year { get; set; }
        public int Month { get; set; }
        public int Day { get; set; }
        public decimal Amount { get; set; }
    }

    public sealed class TxnProviderAggregateRow
    {
        public int ProviderID { get; set; }
        public DateTime LastDateTime { get; set; }
        public int TotalCount { get; set; }
        public int SuccessCount { get; set; }
        public int FailureCount { get; set; }
        public int PendingCount { get; set; }
        public int RefundCount { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal SuccessAmount { get; set; }
    }

    /// <summary>Processing-time histogram bucket: whole seconds (rounded half-to-even, capped at 60).</summary>
    public sealed class TxnProcTimeRow
    {
        public long ProcTime { get; set; }
        public int Count { get; set; }
    }

    /// <summary>
    /// One wallet's ledger movement from a date onwards, split the way Today's Summary walks the
    /// panel float back: the day itself (net, and credits / debits that were not a user's own
    /// wallet-to-wallet move) and everything after it.
    /// </summary>
    public sealed class LedgerWalletMovementRow
    {
        public int WalletID { get; set; }
        public decimal OnDayNet { get; set; }
        public decimal OnDayCredit { get; set; }
        public decimal OnDayDebit { get; set; }
        public decimal AfterDayNet { get; set; }
    }

    /// <summary>
    /// One user's successful transactions of a month for the admin GST report. Property names and
    /// order are the report's JSON, unchanged. The upline ids are those of the user's LATEST
    /// transaction in the month, as the report showed them before.
    /// </summary>
    public sealed class GstAdminUserRow
    {
        public int UserID { get; set; }
        public int DistributerUserID { get; set; }
        public int SuperDistributerUserID { get; set; }
        public int SuccessCount { get; set; }
        public decimal SuccessAmt { get; set; }
        public decimal GST { get; set; }
        public decimal Commission { get; set; }
    }
}
