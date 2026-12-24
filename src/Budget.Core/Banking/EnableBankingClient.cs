using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Budget.Models;

namespace Budget.Banking;

/// <summary>
/// HTTP client for the Enable Banking aggregation API. Credentials come from
/// the secret store rather than being kept here, so clearing them in Settings
/// takes effect immediately.
/// </summary>
public sealed class EnableBankingClient(ISecretStore secrets, HttpClient? http = null, string? diagnosticsFolder = null)
{
    private const string BaseUrl = "https://api.enablebanking.com";
    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>Cached because a sync makes many calls in a row and each token costs an RSA signature.</summary>
    private (string Value, DateTimeOffset ExpiresAt)? _token;

    public bool IsConfigured => secrets.Get(Secret.ApplicationId) is not null && secrets.Get(Secret.PrivateKeyPem) is not null;

    /// <summary>Drops the cached token, forcing the next call to read the secrets again.</summary>
    public void InvalidateCredentials() => _token = null;

    public async Task<List<EB.Aspsp>> Aspsps(string country) =>
        (await Send<EB.AspspList>(HttpMethod.Get, $"/aspsps?country={Uri.EscapeDataString(country)}").ConfigureAwait(false)).Aspsps ?? [];

    /// <summary>
    /// Starts an authorisation and returns the address the user must open to log
    /// in at their bank. <paramref name="state"/> comes back on the redirect.
    /// </summary>
    public async Task<Uri> StartAuthorization(EB.Aspsp aspsp, string state, string redirectUrl, string psuType, DateTime validUntil)
    {
        var body = new EB.AuthRequest(
            new EB.Access(Dates.Rfc3339(validUntil)), new EB.AspspRef(aspsp.Name, aspsp.Country), state, redirectUrl, psuType);
        var response = await Send<EB.AuthResponse>(HttpMethod.Post, "/auth", body).ConfigureAwait(false);
        // It is handed to the shell to open, so nothing but a web address will do.
        return Uri.TryCreate(response.Url, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps
            ? url
            : throw Unexpected("authorization URL was not valid");
    }

    /// <summary>Exchanges the code from the redirect for a session and the accounts the user agreed to share.</summary>
    public async Task<EB.Session> CreateSession(string code)
    {
        // Kept verbatim: when a bank authorises but shares nothing, the only way
        // to tell an empty consent from a shape we misread is what arrived.
        var text = await SendRaw(HttpMethod.Post, "/sessions", new EB.SessionRequest(code)).ConfigureAwait(false);
        Record(text, "last-session.json");
        return Decode<EB.Session>(text);
    }

    public Task DeleteSession(string id) => SendRaw(HttpMethod.Delete, $"/sessions/{Uri.EscapeDataString(id)}");

    public async Task<List<EB.Balance>> Balances(string accountUid) =>
        (await Send<EB.BalanceList>(HttpMethod.Get, $"/accounts/{Uri.EscapeDataString(accountUid)}/balances").ConfigureAwait(false)).Balances ?? [];

    /// <summary>
    /// Walks every page. The page limit guards against a bank that keeps
    /// handing back continuation keys.
    /// </summary>
    public async Task<List<EB.Transaction>> AllTransactions(string accountUid, DateTime? from = null, int pageLimit = 50)
    {
        var collected = new List<EB.Transaction>();
        string? continuation = null;
        var pages = 0;
        do
        {
            var query = new List<string>();
            if (from is { } start) query.Add($"date_from={Dates.UtcDay(start)}");
            if (continuation is not null) query.Add($"continuation_key={Uri.EscapeDataString(continuation)}");
            var path = $"/accounts/{Uri.EscapeDataString(accountUid)}/transactions" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
            var page = await Send<EB.TransactionPage>(HttpMethod.Get, path).ConfigureAwait(false);
            collected.AddRange(page.Transactions ?? []);
            continuation = string.IsNullOrEmpty(page.ContinuationKey) ? null : page.ContinuationKey;
        } while (continuation is not null && ++pages < pageLimit);
        return collected;
    }

    // Plumbing

    private string BearerToken()
    {
        if (_token is { } cached && cached.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return cached.Value;
        if (secrets.Get(Secret.ApplicationId) is not { } id || secrets.Get(Secret.PrivateKeyPem) is not { } pem)
            throw new BudgetException("Enable Banking credentials are not set. Add your application ID and private key in Settings.");
        const int lifetime = 3600;
        var token = Jwt.MakeToken(id, pem, lifetime);
        _token = (token, DateTimeOffset.UtcNow.AddSeconds(lifetime));
        return token;
    }

    private async Task<T> Send<T>(HttpMethod method, string path, object? body = null) =>
        Decode<T>(await SendRaw(method, path, body).ConfigureAwait(false));

    private static T Decode<T>(string text)
    {
        try { return JsonSerializer.Deserialize<T>(text, EB.Json) ?? throw Unexpected("it was empty"); }
        catch (JsonException e) { throw Unexpected(e.Message); }
    }

    private static BudgetException Unexpected(string detail) => new($"Unexpected response from the bank API: {detail}");

    private async Task<string> SendRaw(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, BaseUrl + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", BearerToken());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: EB.Json);

        int status;
        bool ok;
        string text;
        try
        {
            using var response = await _http.SendAsync(request).ConfigureAwait(false);
            text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
            status = (int)response.StatusCode;
            ok = response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            var reason = e is TaskCanceledException ? "the request timed out." : e.Message;
            throw new BudgetException($"Could not reach the bank API: {reason}", e);
        }
        if (ok) return text;

        string? message = null;
        try { message = JsonSerializer.Deserialize<EB.ErrorResponse>(text, EB.Json)?.DisplayMessage; }
        catch (JsonException) { /* not every error is JSON */ }
        message ??= text.Length > 300 ? text[..300] : text;
        throw new BudgetException(message.Length > 0 ? $"Bank API error {status}: {message}" : $"Bank API error {status}.");
    }

    private void Record(string text, string name)
    {
        if (diagnosticsFolder is null) return;
        try { File.WriteAllText(Path.Combine(diagnosticsFolder, name), text); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* diagnostics are never worth failing for */ }
    }
}
