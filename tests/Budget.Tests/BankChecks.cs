using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Budget.Banking;
using Budget.Models;
using static Budget.Tests.Harness;

namespace Budget.Tests;

internal static class BankChecks
{
    private static Transaction? Map(string json) =>
        TransactionMapper.Map(JsonSerializer.Deserialize<EB.Transaction>(json, EB.Json)!, Guid.NewGuid(), "acc-1");

    public static async Task Run()
    {
        await Section("Sign handling (the one that silently inverts an account)", () =>
        {
            var debit = Map("""{"transaction_amount":{"currency":"EUR","amount":"25.00"},"credit_debit_indicator":"DBIT","creditor":{"name":"Albert Heijn"},"booking_date":"2026-03-14"}""")!;
            Equal(debit.Amount.MinorUnits, -2500, "DBIT with unsigned amount becomes negative");
            Equal(debit.CounterpartyName, "Albert Heijn", "debit uses creditor as counterparty");
            var credit = Map("""{"transaction_amount":{"currency":"EUR","amount":"1800.00"},"credit_debit_indicator":"CRDT","debtor":{"name":"Employer BV"},"booking_date":"2026-03-14"}""")!;
            Equal(credit.Amount.MinorUnits, 180000, "CRDT stays positive");
            Equal(credit.CounterpartyName, "Employer BV", "credit uses debtor as counterparty");
            Equal(Map("""{"transaction_amount":{"currency":"EUR","amount":"-9.99"},"booking_date":"2026-03-14"}""")!.Amount.MinorUnits, -999, "signed amount preserved when indicator absent");
            Equal(Map("""{"transaction_amount":{"currency":"EUR","amount":"-25.00"},"credit_debit_indicator":"DBIT","booking_date":"2026-03-14"}""")!.Amount.MinorUnits, -2500, "not double-negated");
            Equal(Map("""{"transaction_amount":{"currency":"EUR","amount":"5"},"status":"PDNG","booking_date":"2026-03-14"}""")!.Status, TransactionStatus.Pending, "PDNG maps to pending");
            Check(Map("""{"transaction_amount":{"currency":"EUR","amount":"5"}}""") is null, "no date, no entry");
        });

        await Section("Dates and identity", () =>
        {
            Equal(Dates.UtcDay(TransactionMapper.ParseDate("2026-03-14")!.Value), "2026-03-14", "plain day");
            Equal(Dates.UtcDay(TransactionMapper.ParseDate("2026-03-14T08:30:00Z")!.Value), "2026-03-14", "timestamp");
            const string weekend = """{"transaction_amount":{"currency":"EUR","amount":"10.00"},"credit_debit_indicator":"DBIT","booking_date":"2026-09-21","transaction_date":"2026-09-19","creditor":{"name":"Shop"},"remittance_information":["Order  42"]}""";
            var moved = Map(weekend)!;
            Equal(Dates.UtcDay(moved.BookingDate), "2026-09-19", "shown on the day the money moved");
            Equal(moved.DedupeKey, "acc-1|2026-09-21|-1000|EUR|shop order 42", "identified by the day the bank filed it");
            Equal(Map(weekend.Replace("\"booking_date\"", "\"entry_reference\":\"REF-1\",\"booking_date\""))!.DedupeKey, "acc-1|id:REF-1", "entry reference preferred when present");
        });

        await Section("Keys and tokens", () =>
        {
            var pair = KeyMaker.Create(2048);
            using var certificate = X509Certificate2.CreateFromPem(pair.CertificatePem);
            using var publicKey = certificate.GetRSAPublicKey()!;
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pair.PrivateKeyPem);
            foreach (var (name, pem) in new[] { ("pkcs8", pair.PrivateKeyPem), ("pkcs1", rsa.ExportRSAPrivateKeyPem()), ("indented", pair.PrivateKeyPem.Replace("\n", "\r\n  ")) })
            {
                var parts = Jwt.MakeToken("test-app-id", pem, now: DateTimeOffset.FromUnixTimeSeconds(1_700_000_000)).Split('.');
                byte[] Decode(string part) => Convert.FromBase64String(part.Replace('-', '+').Replace('_', '/').PadRight((part.Length + 3) / 4 * 4, '='));
                using var header = JsonDocument.Parse(Decode(parts[0]));
                using var payload = JsonDocument.Parse(Decode(parts[1]));
                Equal(header.RootElement.GetProperty("kid").GetString(), "test-app-id", $"{name}: kid is the application id");
                Equal(header.RootElement.GetProperty("alg").GetString(), "RS256", $"{name}: alg");
                Equal(payload.RootElement.GetProperty("exp").GetInt64(), 1_700_003_600, $"{name}: expiry");
                Check(publicKey.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Decode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
                    $"{name}: the uploaded certificate verifies the signature");
            }
            using var again = X509Certificate2.CreateFromPem(KeyMaker.CertificateFor(pair.PrivateKeyPem));
            Check(again.GetPublicKey().SequenceEqual(certificate.GetPublicKey()), "a second certificate is for the same key");
            Refused(() => Jwt.MakeToken("x", "nonsense"), "a bad paste is refused");
        });

        await Section("Balances", () =>
        {
            EB.Balance B(string type, string amount) => new(new EB.Amount("EUR", amount), type);
            Equal(SyncEngine.PreferredBalance([B("CLBD", "10.00"), B("ITAV", "12.00")])?.MinorUnits, 1200, "available beats booked");
            Equal(SyncEngine.PreferredBalance([B("????", "9.00")])?.MinorUnits, 900, "an unrecognised type is better than nothing");
            Check(SyncEngine.PreferredBalance([]) is null, "no balances, no balance");
        });

        await Section("Connecting a bank, end to end against a stand-in for the API", ConnectAndSync);
    }

    /// <summary>Plays Enable Banking: the same paths and shapes, no network.</summary>
    private sealed class FakeBank : HttpMessageHandler
    {
        public readonly List<string> Calls = [];
        public string? State;
        public string? RedirectUrl;
        public bool ShareNothing;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            Calls.Add($"{request.Method} {request.RequestUri.PathAndQuery}");
            if (request.Headers.Authorization is not { Scheme: "Bearer" }) return Reply(HttpStatusCode.Unauthorized, """{"message":"no token"}""");
            switch (path)
            {
                case "/aspsps":
                    return Reply(HttpStatusCode.OK, """{"aspsps":[{"name":"Zebra Bank","country":"NL","psu_types":["personal"],"maximum_consent_validity":15552000},{"name":"ABN AMRO","country":"NL","psu_types":["business","personal"]},{"name":"Business Only","country":"NL","psu_types":["business"]}]}""");
                case "/auth":
                    using (var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)))
                    {
                        State = body.RootElement.GetProperty("state").GetString();
                        RedirectUrl = body.RootElement.GetProperty("redirect_url").GetString();
                        Check(body.RootElement.GetProperty("access").GetProperty("valid_until").GetString()!.EndsWith('Z'), "consent end is sent in UTC");
                        Equal(body.RootElement.GetProperty("psu_type").GetString(), "personal", "a personal login is asked for");
                    }
                    return Reply(HttpStatusCode.OK, """{"url":"https://bank.example/login"}""");
                case "/sessions":
                    return Reply(HttpStatusCode.OK, ShareNothing
                        ? """{"session_id":"s-2","accounts":[]}"""
                        : """{"session_id":"s-1","access":{"valid_until":"2099-01-01T00:00:00.000000+00:00"},"accounts":[{"uid":"u-1","account_id":{"iban":"NL91ABNA0417164300"},"name":"Betaalrekening","currency":"EUR","cash_account_type":"CACC"}]}""");
                case "/accounts/u-1/transactions" when !request.RequestUri.Query.Contains("continuation_key"):
                    return Reply(HttpStatusCode.OK, """{"transactions":[{"entry_reference":"1","transaction_amount":{"currency":"EUR","amount":"12.34"},"credit_debit_indicator":"DBIT","creditor":{"name":"Jumbo"},"booking_date":"2026-12-01","status":"BOOK"},{"broken":true}],"continuation_key":"next page"}""");
                case "/accounts/u-1/transactions":
                    return Reply(HttpStatusCode.OK, """{"transactions":[{"entry_reference":"2","transaction_amount":{"currency":"EUR","amount":"2500.00"},"credit_debit_indicator":"CRDT","debtor":{"name":"Employer"},"booking_date":"2026-12-02","status":"BOOK"}],"continuation_key":null}""");
                case "/accounts/u-1/balances":
                    return Reply(HttpStatusCode.OK, """{"balances":[{"name":"Booked","balance_amount":{"currency":"EUR","amount":"100.10"},"balance_type":"CLBD"}]}""");
                case "/sessions/s-1" when request.Method == HttpMethod.Delete:
                    return Reply(HttpStatusCode.OK, "{}");
                default:
                    return Reply(HttpStatusCode.NotFound, """{"code":404,"message":"nothing here"}""");
            }
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static async Task ConnectAndSync()
    {
        var folder = TempFolder();
        var bank = new FakeBank();
        AppModel? model = null;
        // Stands in for the person at the bank and the page that sends them back.
        var opened = new List<Uri>();
        Func<string?, string> reply = state => $"budgetapp://auth?code=abc&state={state}";
        model = new AppModel(folder, new MemorySecrets(), url =>
        {
            opened.Add(url);
            model!.HandleAuthCallback(new Uri(reply(bank.State)));
            return true;
        }, new HttpClient(bank));

        await model.Bootstrap();
        Equal(model.Status, AppStatus.Ready, "opens on an empty folder");
        Check(!model.IsCredentialsConfigured, "starts without credentials");

        var certificate = await model.CertificateForUpload();
        Check(certificate.StartsWith("-----BEGIN CERTIFICATE-----"), "the app makes the certificate itself");
        Check(!model.IsCredentialsConfigured, "a key alone is not enough");
        Check(model.SaveCredentials("app-id", model.PrivateKeyPem!), "the application ID completes it");
        Check(model.IsCredentialsConfigured, "…and the app knows");

        var banks = await model.AvailableBanks("NL");
        Same(banks.Select(b => b.Name), ["ABN AMRO", "Zebra Bank"], "banks are sorted, business-only ones left out");

        Check(await model.Connect(banks[0]), "the bank connects");
        Equal(model.ErrorMessage, null, "without an error");
        Equal(opened.Single().ToString(), "https://bank.example/login", "the bank's page was opened");
        Equal(bank.RedirectUrl, BankAuthCoordinator.RedirectUrl, "with the registered redirect");
        Equal(model.Connections.Single().ExpiresAt.Year, 2099, "consent end read from the reply");
        Equal(model.Transactions.Count, 2, "both pages of transactions arrive, the malformed one skipped");
        Equal(model.Accounts.Single().Balance?.MinorUnits, 10_010, "so does the balance");
        Check(bank.Calls.Any(c => c.Contains("continuation_key=next%20page")), "the page key is passed on");

        await model.Sync();
        Equal(model.Transactions.Count, 2, "syncing again brings in nothing twice");

        reply = _ => "budgetapp://auth?code=abc&state=someone-else";
        Check(!await model.Connect(banks[0]), "a reply for someone else's request is refused");
        Check(model.ErrorMessage?.Contains("did not match") == true, "…and says so");
        reply = state => $"budgetapp://auth?error=access_denied&error_description=Changed+my+mind&state={state}";
        await model.Connect(banks[0]);
        Check(model.ErrorMessage?.Contains("Changed my mind") == true, "the bank's own words are passed on");
        reply = state => $"budgetapp://auth?code=abc&state={state}";
        bank.ShareNothing = true;
        await model.Connect(banks[0]);
        Check(model.ErrorMessage?.Contains("did not share any accounts") == true, "an empty consent is explained");
        Equal(model.Connections.Count, 1, "…and leaves no dead link behind");

        await model.Disconnect(model.Connections[0]);
        Equal(model.Transactions.Count, 0, "disconnecting takes the entries with it");
        Check(bank.Calls.Contains("DELETE /sessions/s-1"), "…and revokes the consent");
    }
}
