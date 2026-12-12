namespace FintechApp.Responses.RangeWiseSequence
{
    // Amount-band routing for DMT: transfers between FromAmount and ToAmount for an operator go
    // through the named provider. Names ride along with the ids so the screen is readable.
    public class RangeWiseSequenceResponse
    {
        public int RangeWiseSequenceID { get; set; }
        public int ProviderID { get; set; }
        public string ProviderName { get; set; } = string.Empty;
        public int ServiceID { get; set; }
        public string ServiceName { get; set; } = string.Empty;
        public int OperatorID { get; set; }
        public string OperatorName { get; set; } = string.Empty;
        public decimal FromAmount { get; set; }
        public decimal ToAmount { get; set; }
        public bool IsDelete { get; set; }
        public DateTime DateTime { get; set; }
        public DateTime UpdatedateTime { get; set; }
    }
}

namespace FintechApp.Responses.RangeWiseSequence
{
    /// <summary>
    /// Everything the DMT Range Routing screen needs to build a band: only the money-transfer
    /// operators and only the providers that can carry a transfer (JaiJui / Nexmint / RabiPay /
    /// Eko). Recharge, BBPS and AEPS APIs are never offered.
    /// </summary>
    public class RangeWiseSetupResponse
    {
        public List<RangeWiseProviderOption> Providers { get; set; } = new();
        public List<RangeWiseOperatorOption> Operators { get; set; } = new();
    }

    public class RangeWiseProviderOption
    {
        public int ProviderID { get; set; }
        public string ProviderName { get; set; } = string.Empty;
        /// <summary>JaiJui / Nexmint / RabiPay / Eko.</summary>
        public string Family { get; set; } = string.Empty;
        /// <summary>Active in Add API.</summary>
        public bool IsActive { get; set; }
        /// <summary>Active in Add API AND an active row in DMT Settings — a transfer can go out through it now.</summary>
        public bool IsLive { get; set; }
        /// <summary>DMT Settings sequence when live, else 0.</summary>
        public int Sequence { get; set; }
    }

    public class RangeWiseOperatorOption
    {
        public int OperatorID { get; set; }
        public string OperatorName { get; set; } = string.Empty;
        public int ServiceID { get; set; }
        public string ServiceName { get; set; } = string.Empty;
        public bool IsActive { get; set; }
    }
}
