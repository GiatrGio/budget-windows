using System.Net;
using System.Text;
using System.Text.Json;

namespace Budget.Tests;

/// <summary>Plays Enable Banking for the screens, so nothing here ever touches the network.</summary>
internal sealed class PretendBank : HttpMessageHandler
{
    public string? State { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/auth")
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            State = body.RootElement.GetProperty("state").GetString();
            return Reply("""{"url":"https://bank.example/login"}""");
        }
        var today = DateTime.UtcNow;
        string Day(int ago) => today.AddDays(-ago).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (path == "/aspsps")
            return Reply($$"""{"aspsps":[{{string.Join(",", new[] { "ABN AMRO", "ASN Bank", "bunq", "ING", "Knab", "Rabobank", "Revolut", "Triodos Bank" }.Select(name => $$"""{"name":"{{name}}","country":"NL","psu_types":["personal"],"maximum_consent_validity":15552000}"""))}}]}""");
        if (path == "/sessions")
            return Reply("""{"session_id":"s-1","access":{"valid_until":"2099-01-01T00:00:00.000000+00:00"},"accounts":[{"uid":"u-1","account_id":{"iban":"NL91ABNA0417164300"},"name":"Betaalrekening","currency":"EUR","cash_account_type":"CACC"}]}""");
        if (path.EndsWith("/transactions"))
            return Reply($$"""{"transactions":[{"entry_reference":"1","transaction_amount":{"currency":"EUR","amount":"12.34"},"credit_debit_indicator":"DBIT","creditor":{"name":"Jumbo"},"booking_date":"{{Day(1)}}","status":"BOOK"},{"entry_reference":"2","transaction_amount":{"currency":"EUR","amount":"2500.00"},"credit_debit_indicator":"CRDT","debtor":{"name":"Employer"},"booking_date":"{{Day(2)}}","status":"BOOK"}],"continuation_key":null}""");
        if (path.EndsWith("/balances"))
            return Reply("""{"balances":[{"name":"Booked","balance_amount":{"currency":"EUR","amount":"2487.66"},"balance_type":"CLBD"}]}""");
        return Reply("{}");
    }

    private static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
