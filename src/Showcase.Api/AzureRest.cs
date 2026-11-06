using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;

namespace Showcase.Api;

public sealed class UpstreamException(HttpStatusCode status, string? errorCode)
    : Exception($"Upstream service returned HTTP {(int)status}; error code: {errorCode ?? "not provided"}.")
{
    public HttpStatusCode Status { get; } = status;
    public string? ErrorCode { get; } = errorCode;
}

public sealed class ContentPolicyException() : Exception("The request was blocked by the configured content safety policy.");

// Bearer-authenticated JSON calls to Foundry, Search and Azure Monitor data planes.
public sealed class AzureRest(HttpClient http, TokenCredential credential)
{
    public const string FoundryScope = "https://ai.azure.com/.default";
    public const string SearchScope = "https://search.azure.com/.default";
    public const string MonitorScope = "https://api.applicationinsights.io/.default";

    public Task<JsonObject> SendAsync(HttpMethod method, string uri, string scope, object? body, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? headers = null) =>
        SendContentAsync(method, uri, scope, body is null ? null : JsonContent.Create(body), cancellationToken, headers);

    public async Task<JsonObject> SendContentAsync(HttpMethod method, string uri, string scope, HttpContent? content,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(method, uri) { Content = content };
        foreach (var (name, value) in headers ?? new Dictionary<string, string>()) request.Headers.Add(name, value);
        using var response = await SendRequestAsync(request, scope, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0) return [];
        return await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken)
            ?? throw new InvalidDataException("Azure returned an empty JSON response.");
    }

    // GET that maps 404 to null, for create-if-missing setup.
    public async Task<JsonObject?> GetOrNullAsync(string uri, string scope, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        try
        {
            return await SendAsync(HttpMethod.Get, uri, scope, null, cancellationToken, headers);
        }
        catch (UpstreamException error) when (error.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<string> ReadTextAsync(string uri, string scope, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await SendRequestAsync(request, scope, cancellationToken);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private async Task<HttpResponseMessage> SendRequestAsync(HttpRequestMessage request, string scope, CancellationToken cancellationToken)
    {
        var token = await credential.GetTokenAsync(new TokenRequestContext([scope]), cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        var response = await http.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            var code = await ReadErrorCodeAsync(response, cancellationToken);
            if (response.StatusCode == HttpStatusCode.BadRequest && code == "content_filter") throw new ContentPolicyException();
            throw new UpstreamException(response.StatusCode, code);
        }
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Headers.TryGetValues("x-ms-error-code", out var values)) return values.FirstOrDefault();
        try
        {
            var body = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            return body?["error"]?["code"]?.GetValue<string>();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }
}
