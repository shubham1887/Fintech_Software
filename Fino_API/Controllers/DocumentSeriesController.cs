using System.Text.RegularExpressions;
using FintechApp.Authorization;
using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Requests;
using FintechApp.Responses;
using FintechApp.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Controllers
{
    /// <summary>
    /// Invoice numbering: the GST document series (prefix, digits, where the count starts) as a
    /// screen instead of a SQL script.
    ///
    /// The numbers themselves are still allocated only by TaxDocumentNumberService, atomically, at
    /// the moment a document is issued. This controller only shapes the series before that:
    ///
    ///  * Prefix and the starting number can be changed only while a series has issued NOTHING
    ///    (CurrentNumber = 0). GST wants a series consecutive and unbroken; renaming one halfway
    ///    through a year would put two prefixes into one GSTR-1 "Documents Issued" row.
    ///  * Number length can be widened at any time (01 → 001 reads as the same series), never
    ///    narrowed below the numbers already issued.
    ///  * Every shape is checked against the 16-character GST limit with the same formatter the
    ///    allocator uses, so the screen cannot save a series that would later refuse to number.
    ///  * "Open next year" copies the current year's prefixes into the next financial year, which
    ///    has to exist before 1 April or invoicing stops that morning.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [JwtAuthorization]
    public class DocumentSeriesController : TaxControllerBase
    {
        private static readonly Regex PrefixShape = new(@"^[A-Za-z0-9/\-]{0,4}$", RegexOptions.Compiled);
        private readonly ApplicationDbContext _db;

        public DocumentSeriesController(ApplicationDbContext db, IConfiguration configuration) : base(configuration) => _db = db;

        /// <summary>Every series of the company GSTIN, newest year first, with the next number it will issue.</summary>
        [HttpPost("Select")]
        public Task<APIResponse> Select([FromForm] APIRequest apiRequest) =>
            Handle(apiRequest, async _ =>
            {
                string gstin = await CompanyGstin();
                var rows = await _db.TaxDocumentSeries.AsNoTracking()
                    .Where(s => !s.IsDeleted && (gstin == "" || s.CompanyGSTIN == gstin))
                    .OrderByDescending(s => s.FinancialYear).ThenBy(s => s.SeriesCode)
                    .ToListAsync();
                return Ok(new
                {
                    CompanyGSTIN = gstin,
                    CurrentFinancialYear = Fy(DateTime.Today),
                    NextFinancialYear = Fy(DateTime.Today.AddYears(1)),
                    Series = rows.Select(s =>
                    {
                        var (next, _) = TaxDocumentNumberService.Format(s.Prefix, s.FinancialYear, s.CurrentNumber + 1, s.NumberLength);
                        return new
                        {
                            s.TaxDocumentSeriesID, s.SeriesCode, s.DocumentType, s.Prefix, s.FinancialYear,
                            s.CurrentNumber, s.NumberLength, s.IsActive,
                            NextNumber = next,
                            Issued = s.CurrentNumber,
                            Locked = s.CurrentNumber > 0,
                        };
                    }),
                });
            });

        /// <summary>Change one series' prefix, digit count or starting number.</summary>
        [HttpPost("Save")]
        public Task<APIResponse> Save([FromForm] APIRequest apiRequest) =>
            Handle<SaveDocumentSeriesRequest>(apiRequest, async (request, _) =>
            {
                var s = await _db.TaxDocumentSeries.FirstOrDefaultAsync(x => x.TaxDocumentSeriesID == request.TaxDocumentSeriesID && !x.IsDeleted);
                if (s == null) return Refuse("Series not found.");

                string prefix = (request.Prefix ?? string.Empty).Trim().ToUpperInvariant();
                if (!PrefixShape.IsMatch(prefix)) return Refuse("Prefix: up to 4 letters, digits, / or -.");
                if (request.NumberLength < 1 || request.NumberLength > 8) return Refuse("Digits must be between 1 and 8.");

                bool used = s.CurrentNumber > 0;
                if (used && prefix != s.Prefix)
                    return Refuse($"{s.CurrentNumber} document(s) are already numbered in this series, so its prefix cannot change this year. Set the new prefix on next year's series.");
                if (used && request.StartFrom > 0 && request.StartFrom != s.CurrentNumber + 1)
                    return Refuse("Numbers have already been issued in this series, so where it starts can no longer change.");
                if (request.NumberLength < s.CurrentNumber.ToString().Length)
                    return Refuse($"{request.NumberLength} digits cannot hold number {s.CurrentNumber}, which is already issued.");

                int start = !used && request.StartFrom > 0 ? request.StartFrom : s.CurrentNumber + 1;
                var (sample, failure) = TaxDocumentNumberService.Format(prefix, s.FinancialYear, Math.Max(start, 1), request.NumberLength);
                if (!string.IsNullOrEmpty(failure)) return Refuse(failure);

                s.Prefix = prefix;
                s.NumberLength = request.NumberLength;
                if (!used && request.StartFrom > 0) s.CurrentNumber = request.StartFrom - 1;
                s.IsActive = request.IsActive;
                s.UpdatedateTime = DateTime.Now;
                await _db.SaveChangesAsync();
                return Ok(new { NextNumber = sample });
            });

        /// <summary>Open the next financial year's series, copying this year's prefixes and lengths.</summary>
        [HttpPost("OpenNextYear")]
        public Task<APIResponse> OpenNextYear([FromForm] APIRequest apiRequest) =>
            Handle(apiRequest, async _ =>
            {
                string gstin = await CompanyGstin();
                if (gstin.Length != 15) return Refuse("Set the company GSTIN in Invoice Settings first.");
                string thisFy = Fy(DateTime.Today), nextFy = Fy(DateTime.Today.AddYears(1));

                var all = await _db.TaxDocumentSeries.Where(s => s.CompanyGSTIN == gstin && !s.IsDeleted).ToListAsync();
                var source = all.Where(s => s.FinancialYear == thisFy).ToList();
                if (source.Count == 0) return Refuse("There is no series for the current year to copy from.");

                int opened = 0;
                foreach (var s in source)
                {
                    if (all.Any(x => x.SeriesCode == s.SeriesCode && x.FinancialYear == nextFy)) continue;
                    _db.TaxDocumentSeries.Add(new TaxDocumentSeries
                    {
                        SeriesCode = s.SeriesCode, DocumentType = s.DocumentType, CompanyGSTIN = gstin,
                        Prefix = s.Prefix, FinancialYear = nextFy, CurrentNumber = 0, NumberLength = s.NumberLength,
                        ResetPolicy = s.ResetPolicy, IsActive = true, DateTime = DateTime.Now, UpdatedateTime = DateTime.Now,
                    });
                    opened++;
                }
                await _db.SaveChangesAsync();
                return Ok(new { Opened = opened, FinancialYear = nextFy });
            });

        private async Task<string> CompanyGstin() =>
            (await _db.InvoiceSettings.AsNoTracking().OrderBy(i => i.InvoiceSettingID).Select(i => i.GSTIN).FirstOrDefaultAsync() ?? string.Empty).Trim();

        /// <summary>India's financial year as the series stores it: Sept 2026 → "2627".</summary>
        private static string Fy(DateTime d)
        {
            int start = d.Month >= 4 ? d.Year : d.Year - 1;
            return $"{start % 100:D2}{(start + 1) % 100:D2}";
        }
    }

    public class SaveDocumentSeriesRequest
    {
        public int TaxDocumentSeriesID { get; set; }
        public string Prefix { get; set; } = string.Empty;
        public int NumberLength { get; set; } = 5;
        /// <summary>The first number to issue. Only honoured while the series has issued nothing; 0 = leave it.</summary>
        public int StartFrom { get; set; }
        public bool IsActive { get; set; } = true;
    }
}
