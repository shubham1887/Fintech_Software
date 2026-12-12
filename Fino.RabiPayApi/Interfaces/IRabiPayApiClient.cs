using Fino.RabiPayApi.Responses;

namespace Fino.RabiPayApi.Interfaces
{
    // Data-access layer for the provider (the "repository" of this library): performs the raw HTTP
    // call against api.rabipay.in with the client-id / Authorization headers, and wraps the outcome.
    // Knows nothing about specific endpoints or their payload shapes.
    public interface IRabiPayApiClient
    {
        // `body` is the JSON body for a POST, or null for a GET (the balance enquiry).
        Task<RabiPayApiResponse> Send(HttpMethod method, string url, string clientID, string authToken, string? body, int timeoutSeconds);
    }
}
