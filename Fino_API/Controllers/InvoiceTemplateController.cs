using System.Text;
using FintechApp.Authorization;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Requests;
using FintechApp.Responses;
using Microsoft.AspNetCore.Mvc;

namespace FintechApp.Controllers
{
    /// <summary>
    /// How invoices print: the layout choice and the company's own HTML template.
    ///
    /// Both are SettingMaster rows, but SettingMaster's writes are the admin's alone (it also holds
    /// every feature switch), and the accounting desk edits Invoice Settings. So this controller
    /// reads and writes exactly two keys and nothing else, and goes through the repository so the
    /// settings cache is evicted on save (a direct write would print the old template for 45 min).
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [JwtAuthorization]
    public class InvoiceTemplateController : TaxControllerBase
    {
        public const string LayoutKey = "InvoiceTemplate";
        public const string HtmlKey = "InvoiceHtmlTemplate";
        private static readonly string[] Layouts = { "Classic", "Modern", "Compact", "Letterhead", "Custom" };
        private const int MaxHtml = 200_000;

        private readonly ISettingMasterRepository _settings;

        public InvoiceTemplateController(ISettingMasterRepository settings, IConfiguration configuration) : base(configuration)
            => _settings = settings;

        [HttpPost("Select")]
        public Task<APIResponse> Select([FromForm] APIRequest apiRequest) =>
            Handle(apiRequest, async _ =>
            {
                var layout = await _settings.GetByKey(LayoutKey);
                var html = await _settings.GetByKey(HtmlKey);
                return Ok(new { Layout = layout?.Value ?? "Classic", Html = html?.Value ?? string.Empty });
            });

        [HttpPost("Save")]
        public Task<APIResponse> Save([FromForm] APIRequest apiRequest) =>
            Handle<SaveInvoiceTemplateRequest>(apiRequest, async (request, _) =>
            {
                if (request.Layout != null)
                {
                    string layout = Layouts.FirstOrDefault(l => l.Equals(request.Layout.Trim(), StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
                    if (layout.Length == 0) return Refuse("Unknown invoice layout.");
                    await Upsert(LayoutKey, layout, "Invoice print layout (Classic / Modern / Compact / Letterhead / Custom)");
                }
                if (request.Html != null)
                {
                    if (request.Html.Length > MaxHtml) return Refuse("The template is too large (200 KB at most).");
                    // The Value column is varchar: a ₹ or any non-ASCII character would be stored as "?".
                    // Written as an HTML character reference it survives and prints the same.
                    await Upsert(HtmlKey, ToAsciiHtml(request.Html), "Custom invoice HTML template");
                }
                return Ok(new { Saved = true });
            });

        private async Task Upsert(string key, string value, string description)
        {
            var row = await _settings.GetByKey(key);
            if (row == null)
            {
                await _settings.Insert(new SettingMaster
                {
                    Key = key, Value = value, IsOn = true, IsSecure = false, IsPassword = false, Description = description,
                    DateTime = DateTime.Now, UpdatedateTime = DateTime.Now,
                });
                return;
            }
            row.Value = value;
            row.IsOn = true;
            row.UpdatedateTime = DateTime.Now;
            await _settings.Update(row);
        }

        private static string ToAsciiHtml(string s)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch < 128) { sb.Append(ch); continue; }
                int cp = char.IsHighSurrogate(ch) && i + 1 < s.Length ? char.ConvertToUtf32(ch, s[++i]) : ch;
                sb.Append("&#").Append(cp).Append(';');
            }
            return sb.ToString();
        }
    }

    public class SaveInvoiceTemplateRequest
    {
        /// <summary>Null = leave the layout as it is.</summary>
        public string? Layout { get; set; }
        /// <summary>Null = leave the HTML as it is; "" clears it.</summary>
        public string? Html { get; set; }
    }
}
