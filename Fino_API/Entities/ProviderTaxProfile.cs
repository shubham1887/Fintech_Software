using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace FintechApp.Entities
{
    /// <summary>
    /// How a provider that PAYS us commission is taxed — the provider side, not the retailer side.
    ///
    /// Pay1 credits us a commission on every bill (₹92.40 on ₹13,200) and deducts TDS on it under
    /// 194H (₹1.85 at 2%). That commission is our supply to Pay1, so at month end we owe Pay1 a GST
    /// invoice for it. Nothing here touches what a retailer earns or what we withhold from them —
    /// that is <see cref="CommissionTaxProfile"/> and the TDS rules.
    ///
    /// One row per provider, optionally narrowed to one service (ServiceID 0 = every service of
    /// the provider); the service-specific row wins. Every figure is a setting so a new provider
    /// with a different contract is a screen entry, not a code change.
    /// </summary>
    public class ProviderTaxProfile : BaseEntity
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int ProviderTaxProfileID { get; set; }

        public int ProviderID { get; set; }

        /// <summary>0 = any service of this provider.</summary>
        public int ServiceID { get; set; }

        // ── Who the invoice is addressed to ──

        [Column(TypeName = "nvarchar(200)")]
        public string LegalName { get; set; } = string.Empty;

        [Column(TypeName = "varchar(15)")]
        public string GSTIN { get; set; } = string.Empty;

        /// <summary>Two-digit GST state code. Blank = read from the first two digits of the GSTIN.</summary>
        [Column(TypeName = "varchar(2)")]
        public string StateCode { get; set; } = string.Empty;

        [Column(TypeName = "nvarchar(500)")]
        public string Address { get; set; } = string.Empty;

        // ── GST on the commission we bill them ──

        /// <summary>EXCLUSIVE (GST charged on top of the commission), INCLUSIVE (the commission
        /// already contains it) or NONE (no GST invoice is raised).</summary>
        [Column(TypeName = "varchar(20)")]
        public string GSTMode { get; set; } = StaticModels.CommissionTaxMode.Exclusive;

        [Column(TypeName = "decimal(9,4)")]
        public decimal GSTRatePercent { get; set; } = 18m;

        [Column(TypeName = "varchar(10)")]
        public string SACCode { get; set; } = "998599";

        // ── TDS the provider deducts from the commission it pays us ──

        public bool TDSEnabled { get; set; } = true;

        [Column(TypeName = "varchar(20)")]
        public string TDSSectionCode { get; set; } = "194H";

        [Column(TypeName = "decimal(9,4)")]
        public decimal TDSRatePercent { get; set; } = 2m;

        public bool IsActive { get; set; } = true;

        [Column(TypeName = "varchar(300)")]
        public string Remark { get; set; } = string.Empty;
    }

    /// <summary>
    /// One transaction behind a provider-commission invoice.
    ///
    /// Kept apart from <see cref="TaxInvoiceAnnexureLine"/> on purpose: that table allows a
    /// transaction to be invoiced ONCE (unique on TransactionMasterID), and the same bill is
    /// legitimately on two documents — the retailer's commission invoice and Pay1's. This table has
    /// its own once-only index, so a provider invoice can be re-run safely too.
    /// </summary>
    public class ProviderInvoiceLine : BaseEntity
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int ProviderInvoiceLineID { get; set; }

        public int TaxInvoiceHeaderID { get; set; }
        public int TransactionMasterID { get; set; }
        public int ProviderID { get; set; }

        public DateTime TransactionDate { get; set; }

        [Column(TypeName = "varchar(100)")]
        public string ReferenceNo { get; set; } = string.Empty;

        [Column(TypeName = "decimal(18,2)")]
        public decimal BillAmount { get; set; }

        /// <summary>The commission as the provider credited it, before TDS.</summary>
        [Column(TypeName = "decimal(18,2)")]
        public decimal Commission { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal TaxableValue { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal GSTAmount { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal TDSAmount { get; set; }
    }
}
