using System.Web;
using Budget.Models;

namespace Budget.Banking;

public sealed class AuthorizationCancelledException() : BudgetException("Bank authorisation was cancelled.");

/// <summary>
/// Drives the PSD2 redirect flow: ask Enable Banking for an authorisation URL,
/// hand the user to their bank to log in, then exchange the returned code for a
/// session.
///
/// Enable Banking accepts only https redirect URLs, which a local app cannot
/// serve, so the registered redirect points at a static page that immediately
/// forwards the bank's reply to this app's own URL scheme. The code is briefly
/// visible to whoever serves that page, but it is single-use and worthless
/// alone: exchanging it also takes the RSA key held on this PC.
///
/// This app never sees the user's banking credentials, only the code.
/// </summary>
public sealed class BankAuthCoordinator(EnableBankingClient client, Func<Uri, bool> openBrowser)
{
    /// <summary>Must match the redirect URL registered in the Enable Banking control panel exactly, trailing slash included.</summary>
    public const string RedirectUrl = "https://giatrgio.github.io/budget-auth/";

    /// <summary>The scheme the redirect page forwards to. Registered by the installer and again by the app as it starts.</summary>
    public const string CallbackScheme = "budgetapp";

    /// <summary>How long to wait for the user to finish at their bank.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

    public sealed record Result(BankConnection Connection, IReadOnlyList<EB.Account> Accounts);

    /// <summary>Only one at a time: the callback carries nothing but its state to tell two apart.</summary>
    private (string State, TaskCompletionSource<Uri> Reply)? _pending;
    private bool _busy;

    public bool IsAuthorizing => _busy;

    public async Task<Result> Authorize(EB.Aspsp aspsp, string psuType = "personal")
    {
        if (_busy) throw new BudgetException("A bank authorisation is already in progress. Finish or cancel it first.");
        _busy = true;
        try
        {
            var state = Guid.NewGuid().ToString("D");
            var reply = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending = (state, reply);

            // The longest consent the bank allows, shaved slightly so a clock
            // difference cannot reject the request outright.
            var validUntil = DateTime.Now + aspsp.ConsentValidity - TimeSpan.FromHours(1);
            var url = await client.StartAuthorization(aspsp, state, RedirectUrl, psuType, validUntil);

            // The user's real browser, so their bank session, password manager
            // and hardware keys all work and they can see the bank's address.
            if (!reply.Task.IsCompleted && !openBrowser(url))
                throw new BudgetException("Could not open your browser to start the bank login.");

            Uri callback;
            try { callback = await reply.Task.WaitAsync(Patience); }
            catch (TimeoutException) { throw new BudgetException("Timed out waiting for the bank. Try connecting again."); }

            var items = HttpUtility.ParseQueryString(callback.Query);
            if (items["code"] is not { Length: > 0 } code)
            {
                var detail = items["error_description"] ?? items["error"];
                throw new BudgetException(detail is null
                    ? "The bank did not return an authorisation code."
                    : $"The bank did not return an authorisation code: {detail}");
            }

            var session = await client.CreateSession(code);
            return new Result(
                new BankConnection
                {
                    SessionId = session.SessionId ?? throw new BudgetException("Unexpected response from the bank API: there was no session in it."),
                    AspspName = aspsp.Name,
                    AspspCountry = aspsp.Country,
                    PsuType = psuType,
                    ExpiresAt = Dates.ParseRfc3339(session.Access?.ValidUntil) ?? validUntil
                },
                session.Accounts ?? []);
        }
        finally
        {
            _pending = null;
            _busy = false;
        }
    }

    /// <summary>
    /// Called when Windows opens the app with a budgetapp:// address. Anything
    /// else that arrives on the scheme is ignored.
    /// </summary>
    public bool HandleCallback(Uri url)
    {
        if (url.Scheme != CallbackScheme || _pending is not { } pending) return false;
        // The state check is what stops an arbitrary budgetapp:// link, from a
        // web page or a mail message, from injecting someone else's
        // authorisation into this app.
        if (HttpUtility.ParseQueryString(url.Query)["state"] != pending.State)
            pending.Reply.TrySetException(new BudgetException("The bank's reply did not match this request and was rejected."));
        else pending.Reply.TrySetResult(url);
        return true;
    }

    public void Cancel() => _pending?.Reply.TrySetException(new AuthorizationCancelledException());
}
