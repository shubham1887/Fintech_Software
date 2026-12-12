using FintechApp.Authorization;
using FintechApp.Helpers;
using FintechApp.Requests;
using FintechApp.Responses;
using FintechApp.Services;
using FintechApp.StaticModels;
using Microsoft.AspNetCore.Mvc;

namespace FintechApp.Controllers
{
    /// <summary>
    /// The provider side of commission tax: the TDS a provider deducts from the commission it pays
    /// us, and the monthly GST invoice we raise on it for that commission.
    ///
    /// Select and a DryRun of GenerateInvoices change nothing, so the accounting desk has them.
    /// Save, Delete, Restamp and a real GenerateInvoices are Admin (see ApiAccessPolicy) — the last
    /// allocates invoice numbers that go into GSTR-1.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [JwtAuthorization]
    public class ProviderTaxController : TaxControllerBase
    {
        private readonly IProviderTaxService _service;

        public ProviderTaxController(IProviderTaxService service, IConfiguration configuration)
            : base(configuration) => _service = service;

        [HttpPost("Select")]
        public Task<APIResponse> Select([FromForm] APIRequest apiRequest) =>
            Handle(apiRequest, async _ => Ok(await _service.GetAll()));

        [HttpPost("Save")]
        public Task<APIResponse> Save([FromForm] APIRequest apiRequest) =>
            Handle<SaveProviderTaxProfileRequest>(apiRequest, async (request, _) =>
            {
                var (id, failure) = await _service.Save(request);
                return failure.Length == 0 ? Ok(new { ProviderTaxProfileID = id }) : Refuse(failure);
            });

        [HttpPost("Delete")]
        public Task<APIResponse> Delete([FromForm] APIRequest apiRequest) =>
            Handle<ProviderTaxProfileIdRequest>(apiRequest, async (request, _) =>
            {
                string r = await _service.Delete(request.ProviderTaxProfileID);
                return r.EqualsIgnoreCase(StatusType.Ok) ? Ok(new { Deleted = true }) : Refuse(r);
            });

        /// <summary>Preview the month's provider invoices without writing anything.</summary>
        [HttpPost("PreviewInvoices")]
        public Task<APIResponse> PreviewInvoices([FromForm] APIRequest apiRequest) =>
            Handle<ProviderInvoiceRunRequest>(apiRequest, async (request, keyData) =>
            {
                request.DryRun = true;
                var result = await _service.GenerateInvoices(request, keyData.UserID);
                return result.Refused.Length == 0 ? Ok(result) : Refuse(result.Refused);
            });

        /// <summary>Issue the month's provider invoices.</summary>
        [HttpPost("GenerateInvoices")]
        public Task<APIResponse> GenerateInvoices([FromForm] APIRequest apiRequest) =>
            Handle<ProviderInvoiceRunRequest>(apiRequest, async (request, keyData) =>
            {
                var result = await _service.GenerateInvoices(request, keyData.UserID);
                return result.Refused.Length == 0 ? Ok(result) : Refuse(result.Refused);
            });

        /// <summary>Re-work ProviderTDS on a period's bills after a profile was added or changed.</summary>
        [HttpPost("Restamp")]
        public Task<APIResponse> Restamp([FromForm] APIRequest apiRequest) =>
            Handle<ProviderRestampRequest>(apiRequest, async (request, _) =>
            {
                if (request.PeriodFrom == default || request.PeriodTo == default || request.PeriodTo < request.PeriodFrom)
                    return Refuse("A valid period is required.");
                return Ok(new { Updated = await _service.Restamp(request) });
            });
    }
}
