namespace UsageBar.Core;

public sealed record HttpResult(int Status, string? Body);

public interface IUsageHttp
{
    Task<HttpResult> GetAsync(string url, IReadOnlyDictionary<string, string> headers, CancellationToken ct);
}

public sealed class HttpUsageClient : IUsageHttp
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(15) };

    public async Task<HttpResult> GetAsync(string url, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            foreach (var (k, v) in headers) request.Headers.TryAddWithoutValidation(k, v);
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            var body = response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false) : null;
            return new HttpResult((int)response.StatusCode, body);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException) { return new HttpResult(0, null); }
    }
}
