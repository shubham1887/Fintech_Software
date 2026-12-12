namespace FintechApp.Requests.CashCollection
{
    public class SelectCashCollectionRequest
    {
        public int UserID { get; set; }
        public string SearchText { get; set; } = string.Empty;
        public int TakeCount { get; set; }
        public int SkipCount { get; set; }
        public bool IsExcelDownload { get; set; }

        /// <summary>
        /// Open this user's own direct downline instead of the caller's. Must be inside the
        /// caller's network. 0 = the caller's direct downline (the default view).
        /// </summary>
        public int ParentUserID { get; set; }

        /// <summary>List direct users at zero balance too (to switch access on for them).</summary>
        public bool ShowAll { get; set; }

        /// <summary>
        /// Every user in the visible network, not just the direct ones (admin/support only) - the
        /// cash-collection access list behind "Set credit limit".
        /// </summary>
        public bool WholeNetwork { get; set; }
    }

    /// <summary>Admin grants / withdraws one user's cash-collection facility.</summary>
    public class SetCashCollectionAccessRequest
    {
        public int UserID { get; set; }
        public bool Enabled { get; set; }
    }
}
