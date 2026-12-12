namespace Fino.RabiPayApi.Requests
{
    // Inputs for a RabiPay payout status enquiry (POST /fund-transfer/status). At least one of the
    // two is required; when both are sent, RabiPay resolves on TransactionID.
    public class PayoutStatusRequest
    {
        public string TransactionID { get; set; } = string.Empty; // RabiPay's id, from the initiation reply
        public string OrderID { get; set; } = string.Empty;       // our own ref, submitted at initiation
    }
}
