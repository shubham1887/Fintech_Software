using FluentValidation;

namespace FintechApp.Requests.SmsMaster
{
    public class UpdateSmsMasterRequest
    {
        public int SMSMasterID { get; set; }
        public string SMSString { get; set; } = string.Empty;
        public string BalanceURL { get; set; } = string.Empty;
        public string WhatsAppURL { get; set; } = string.Empty;
        public string APIName { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public string MethodType { get; set; } = string.Empty;
        public string HeaderJson { get; set; } = string.Empty;
        public string MethodTypeWhatsApp { get; set; } = string.Empty;
        public string HeaderJsonWhatsApp { get; set; } = string.Empty;
        public string MobileWithOrWithout91 { get; set; } = string.Empty;
        public string SMSOTPURL { get; set; } = string.Empty;
        public bool IsOTP { get; set; }
    }

    public class UpdateSmsMasterRequestValidator : AbstractValidator<UpdateSmsMasterRequest>
    {
        public UpdateSmsMasterRequestValidator()
        {
            RuleFor(x => x.SMSMasterID).GreaterThan(0);
            // A gateway may carry SMS, OTP or WhatsApp - or any mix - so one URL of any kind is enough.
            RuleFor(x => x.APIName).NotEmpty();
            RuleFor(x => x).Must(x => !string.IsNullOrWhiteSpace(x.SMSString) || !string.IsNullOrWhiteSpace(x.SMSOTPURL) || !string.IsNullOrWhiteSpace(x.WhatsAppURL))
                .WithMessage("Enter at least one send URL (SMS, OTP or WhatsApp).");
        }
    }
}
