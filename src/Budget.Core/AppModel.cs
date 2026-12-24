using Budget.Banking;
using Budget.Models;
using Budget.Persistence;

namespace Budget;

/// <summary>What changed, so a screen only redraws for the parts it shows.</summary>
[Flags]
public enum Slice
{
    None = 0,
    Status = 1,
    Ledgers = 2,
    Accounts = 4,
    Categories = 8,
    Transactions = 16,
    Holdings = 32,
    Mortgage = 64,
    Sync = 128,
    Credentials = 256,
    Banner = 512,
    HideRules = 1024,
    Ledger = Accounts | Categories | Transactions | Holdings | Mortgage | HideRules
}

public enum AppStatus { Loading, Ready, Failed }

/// <summary>One entry offered for filing alongside another, and how sure the match is.</summary>
public sealed record SimilarTransaction(Transaction Transaction, MerchantMatch Match);

/// <summary>"You just filed this in Groceries; these look like the same place."</summary>
public sealed record SimilarProposal(Transaction Source, Guid CategoryId, IReadOnlyList<SimilarTransaction> Candidates, int AlreadyFiled);

/// <summary>
/// Single source of truth for the UI. Owns the services, holds the loaded
/// slices of the ledger, and is the only place views call into. Used from the
/// UI thread only; database work is pushed off it.
///
/// Everything it exposes belongs to the current budget. Switching budgets swaps
/// all of it; nothing from one budget is ever shown in another.
/// </summary>
public sealed class AppModel(string dataFolder, ISecretStore secrets, Func<Uri, bool> openBrowser, HttpClient? http = null)
{
    private sealed record Services(LedgerStore Store, EnableBankingClient Client, SyncEngine Sync, BankAuthCoordinator Auth);

    private Services? _services;
    private DateTime? _lastSyncStartedAt;
    private TransactionFilter _filter = new();
    private string? _errorMessage;
    private string? _noticeMessage;

    public event Action<Slice>? Changed;
    private void Raise(Slice slice) => Changed?.Invoke(slice);

    public AppSettings Settings { get; } = AppSettings.Load(Path.Combine(EnsureFolder(dataFolder), "settings.json"));
    public string DataFolder => dataFolder;
    public string DatabasePath => Path.Combine(dataFolder, "budget.sqlite");

    public AppStatus Status { get; private set; } = AppStatus.Loading;
    public string? StatusMessage { get; private set; }
    public IReadOnlyList<Ledger> Ledgers { get; private set; } = [];
    public Guid? CurrentLedgerId { get; private set; }
    public IReadOnlyList<BankAccount> Accounts { get; private set; } = [];
    public IReadOnlyList<BankConnection> Connections { get; private set; } = [];
    /// <summary>Connections on screen that also feed accounts in another budget.</summary>
    public IReadOnlySet<Guid> SharedConnectionIds { get; private set; } = new HashSet<Guid>();
    public IReadOnlyList<Category> Categories { get; private set; } = [];
    /// <summary>Top-level entries in view, without hidden ones and ones combined into another.</summary>
    public IReadOnlyList<Transaction> Transactions { get; private set; } = [];
    public IReadOnlyList<Transaction> HiddenTransactions { get; private set; } = [];
    private Dictionary<Guid, List<Transaction>> _linkedByParent = [];
    public IReadOnlyList<CategoryRule> Rules { get; private set; } = [];
    public IReadOnlyList<HideRule> HideRules { get; private set; } = [];
    public IReadOnlyList<Holding> Holdings { get; private set; } = [];
    private Dictionary<Guid, List<HoldingEntry>> _holdingEntries = [];
    public IReadOnlyList<Mortgage> Mortgages { get; private set; } = [];
    private Dictionary<Guid, List<MortgageRepayment>> _repayments = [];
    public bool IsSyncing { get; private set; }
    public SyncReport? LastSyncReport { get; private set; }
    public bool IsCredentialsConfigured { get; private set; }

    /// <summary>
    /// Shown as a dismissible banner rather than a dialog, so a failure on one
    /// bank does not interrupt what the user is doing.
    /// </summary>
    public string? ErrorMessage { get => _errorMessage; set { _errorMessage = value; Raise(Slice.Banner); } }
    /// <summary>Same banner, for things worth knowing that are not failures.</summary>
    public string? NoticeMessage { get => _noticeMessage; set { _noticeMessage = value; Raise(Slice.Banner); } }

    public TransactionFilter Filter => _filter;

    public Task SetFilter(TransactionFilter filter)
    {
        _filter = filter;
        return ReloadTransactions();
    }

    public Ledger? CurrentLedger => Ledgers.FirstOrDefault(l => l.Id == CurrentLedgerId);
    public Category? CategoryById(Guid? id) => id is null ? null : Categories.FirstOrDefault(c => c.Id == id);

    /// <summary>
    /// Currency used for totals: the one most accounts are in, so a non-euro
    /// account does not silently corrupt the figures.
    /// </summary>
    public string PrimaryCurrency =>
        Accounts.GroupBy(a => a.Currency).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault()?.Key ?? "EUR";

    private static string EnsureFolder(string folder) { Directory.CreateDirectory(folder); return folder; }

    // Lifecycle

    public async Task Bootstrap()
    {
        if (_services is null)
        {
            try
            {
                var store = await Task.Run(() => new LedgerStore(DatabasePath));
                var client = new EnableBankingClient(secrets, http, dataFolder);
                _services = new Services(store, client, new SyncEngine(client, store), new BankAuthCoordinator(client, openBrowser));
                RefreshCredentialStatus();
                await ReloadAll();
                Status = AppStatus.Ready;
                Raise(Slice.Status);
            }
            catch (Exception e)
            {
                Status = AppStatus.Failed;
                StatusMessage = e.Message;
                Raise(Slice.Status);
                return;
            }
        }
        // Opening the app brings the banks up to date.
        _ = SyncIfDue();
    }

    /// <summary>Runs work against the store, reporting a failure in the banner instead of throwing.</summary>
    private async Task<bool> Try(Func<Services, Task> work)
    {
        if (_services is not { } services) return false;
        try { await work(services); return true; }
        catch (Exception e) { ErrorMessage = e.Message; return false; }
    }

    private async Task<T> Load<T>(Func<LedgerStore, Guid, T> read, T fallback)
    {
        if (_services is not { } services || CurrentLedgerId is not { } ledger) return fallback;
        try { return await Task.Run(() => read(services.Store, ledger)); }
        catch (Exception e) { ErrorMessage = e.Message; return fallback; }
    }

    private static Task Off(Action work) => Task.Run(work);

    public Task ReloadAll() => Try(async services =>
    {
        var store = services.Store;
        Ledgers = await Task.Run(store.AllLedgers);
        if (CurrentLedger is null)
        {
            // First load, or the budget on screen was just deleted: go back to
            // the one used last, else the first.
            CurrentLedgerId = (Ledgers.FirstOrDefault(l => l.Id == Settings.CurrentLedgerId) ?? Ledgers.FirstOrDefault())?.Id;
            Remember();
        }
        if (CurrentLedgerId is not { } ledger) return;

        var loaded = await Task.Run(() => (
            Accounts: store.AllAccounts(ledger), Connections: store.AllConnections(ledger), Outside: store.ConnectionIdsUsedOutside(ledger),
            Categories: store.AllCategories(ledger), Rules: store.AllRules(ledger), HideRules: store.HideRules(ledger),
            Holdings: store.Holdings(ledger), Entries: store.HoldingEntries(ledger),
            Mortgages: store.Mortgages(ledger), Repayments: store.MortgageRepayments(ledger)));

        // A switch that landed while this was loading wins: these rows belong
        // to a budget that is no longer on screen.
        if (ledger != CurrentLedgerId) return;
        Accounts = loaded.Accounts;
        Connections = loaded.Connections;
        SharedConnectionIds = loaded.Outside.Intersect(loaded.Connections.Select(c => c.Id)).ToHashSet();
        Categories = loaded.Categories;
        Rules = loaded.Rules;
        HideRules = loaded.HideRules;
        Holdings = loaded.Holdings;
        _holdingEntries = loaded.Entries.GroupBy(e => e.HoldingId).ToDictionary(g => g.Key, g => g.ToList());
        Mortgages = loaded.Mortgages;
        _repayments = loaded.Repayments.GroupBy(r => r.MortgageId).ToDictionary(g => g.Key, g => g.ToList());
        if (await FetchTransactions(services)) Raise(Slice.Ledgers | Slice.Ledger);
    });

    public Task ReloadTransactions() => Try(async services =>
    {
        if (await FetchTransactions(services)) Raise(Slice.Transactions);
    });

    private async Task<bool> FetchTransactions(Services services)
    {
        if (CurrentLedgerId is not { } ledger) return false;
        var filter = _filter;
        var loaded = await Task.Run(() => (
            Visible: services.Store.Transactions(filter with { LedgerId = ledger, HiddenOnly = false }),
            // The hidden list follows the search, but not the "needs a category"
            // toggle: hidden entries never need one.
            Hidden: services.Store.Transactions(new TransactionFilter { LedgerId = ledger, SearchText = filter.SearchText, HiddenOnly = true }),
            Linked: services.Store.LinkedTransactions(ledger)));
        // As above, and a search typed since then has its own answer on the way.
        if (ledger != CurrentLedgerId || filter != _filter) return false;
        Transactions = loaded.Visible;
        HiddenTransactions = loaded.Hidden;
        _linkedByParent = loaded.Linked.GroupBy(t => t.ParentId!.Value).ToDictionary(g => g.Key, g => g.ToList());
        return true;
    }

    // Budgets

    private void Remember()
    {
        Settings.CurrentLedgerId = CurrentLedgerId;
        Settings.Save();
    }

    public async Task SwitchLedger(Ledger ledger)
    {
        if (ledger.Id == CurrentLedgerId) return;
        CurrentLedgerId = ledger.Id;
        Remember();
        // Drop the previous budget's rows straight away rather than leave them
        // on screen under the new budget's name while it loads.
        Accounts = [];
        Connections = [];
        SharedConnectionIds = new HashSet<Guid>();
        Categories = [];
        Transactions = [];
        HiddenTransactions = [];
        _linkedByParent = [];
        Rules = [];
        HideRules = [];
        Holdings = [];
        _holdingEntries = [];
        Mortgages = [];
        _repayments = [];
        _filter = new TransactionFilter();
        await ReloadAll();
    }

    /// <summary>Creates a budget, seeded with the default categories, and switches to it.</summary>
    public Task CreateLedger(string name, string symbolName, string colorHex) => Try(async services =>
    {
        var ledger = new Ledger
        {
            Name = name,
            SymbolName = symbolName,
            ColorHex = colorHex,
            SortOrder = Ledgers.Select(l => l.SortOrder).DefaultIfEmpty(0).Max() + 1
        };
        await Off(() => services.Store.CreateLedger(ledger));
        Ledgers = await Task.Run(services.Store.AllLedgers);
        await SwitchLedger(ledger);
    });

    public Task UpdateLedger(Ledger ledger) => Try(async services =>
    {
        await Off(() => services.Store.UpdateLedger(ledger));
        Ledgers = await Task.Run(services.Store.AllLedgers);
        Raise(Slice.Ledgers);
    });

    /// <summary>Deletes a budget and everything in it, revoking bank consents nothing else uses any more.</summary>
    public Task DeleteLedger(Ledger ledger) => Try(async services =>
    {
        var orphaned = await Task.Run(() => services.Store.DeleteLedger(ledger.Id));
        if (ledger.Id == CurrentLedgerId)
        {
            CurrentLedgerId = null;
            _filter = new TransactionFilter();
        }
        await ReloadAll();
        foreach (var session in orphaned) await Revoke(services, session);
    });

    /// <summary>Best effort: the consent may already have lapsed, and the local data is gone either way.</summary>
    private static async Task Revoke(Services services, string session)
    {
        try { await services.Client.DeleteSession(session); }
        catch (BudgetException) { /* see above */ }
    }

    // Credentials

    public string? ApplicationId => secrets.Get(Secret.ApplicationId);
    public string? PrivateKeyPem => secrets.Get(Secret.PrivateKeyPem);

    private void RefreshCredentialStatus()
    {
        IsCredentialsConfigured = _services?.Client.IsConfigured ?? false;
        Raise(Slice.Credentials);
    }

    /// <summary>
    /// The key is tried out before it is stored, so a bad paste is caught here
    /// rather than as an opaque 401 on the next sync. True when it was saved.
    /// </summary>
    public bool SaveCredentials(string applicationId, string privateKeyPem)
    {
        try
        {
            _ = Jwt.MakeToken(applicationId, privateKeyPem);
            secrets.Set(Secret.ApplicationId, applicationId);
            secrets.Set(Secret.PrivateKeyPem, privateKeyPem);
            _services?.Client.InvalidateCredentials();
            RefreshCredentialStatus();
            return true;
        }
        catch (Exception e)
        {
            ErrorMessage = e.Message;
            return false;
        }
    }

    /// <summary>
    /// The certificate to upload to Enable Banking. Makes the key it belongs to
    /// the first time and keeps that key in protected storage; asked again, it
    /// gives a certificate for the same key, so an earlier upload stays valid.
    /// </summary>
    public async Task<string> CertificateForUpload()
    {
        if (secrets.Get(Secret.PrivateKeyPem) is { } existing) return KeyMaker.CertificateFor(existing);
        var pair = await Task.Run(() => KeyMaker.Create());
        secrets.Set(Secret.PrivateKeyPem, pair.PrivateKeyPem);
        RefreshCredentialStatus();
        return pair.CertificatePem;
    }

    public void ClearCredentials()
    {
        try
        {
            secrets.Set(Secret.ApplicationId, null);
            secrets.Set(Secret.PrivateKeyPem, null);
            _services?.Client.InvalidateCredentials();
            RefreshCredentialStatus();
        }
        catch (Exception e) { ErrorMessage = e.Message; }
    }

    // Banks

    /// <summary>The banks reachable in a country. Throws, so the caller can say what went wrong where it was asked.</summary>
    public async Task<List<EB.Aspsp>> AvailableBanks(string country)
    {
        if (_services is not { } services) return [];
        return (await services.Client.Aspsps(country))
            .Where(bank => bank.SupportsPersonal)
            .OrderBy(bank => bank.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Connects a bank into the current budget. True when it went through.</summary>
    public async Task<bool> Connect(EB.Aspsp aspsp)
    {
        if (_services is not { } services || CurrentLedgerId is not { } ledger) return false;
        try
        {
            var result = await services.Auth.Authorize(aspsp);
            var keptElsewhere = await Task.Run(() => services.Sync.Register(result.Connection, result.Accounts, ledger));
            if (keptElsewhere.Count > 0) NoticeMessage = DescribeKeptElsewhere(keptElsewhere);
            await ReloadAll();
            await Sync();
            return true;
        }
        catch (AuthorizationCancelledException)
        {
            // Backing out of a bank's login is not an error worth putting on screen.
            return false;
        }
        catch (Exception e)
        {
            ErrorMessage = e.Message;
            return false;
        }
    }

    /// <summary>
    /// Joint logins tend to share your personal accounts too. Those stay in the
    /// budget they are in; say so, or the connection looks like it did nothing.
    /// </summary>
    private string DescribeKeptElsewhere(List<BankAccount> accounts)
    {
        var names = accounts.Select(a => $"“{a.Name}” (in {Ledgers.FirstOrDefault(l => l.Id == a.LedgerId)?.Name ?? "another budget"})").ToList();
        var list = names.Count == 1 ? names[0] : string.Join(", ", names[..^1]) + " and " + names[^1];
        var one = accounts.Count == 1;
        return $"{list} {(one ? "was" : "were")} already in another budget, so {(one ? "it stays" : "they stay")} there. Move an account from Banks in its budget if it belongs here instead.";
    }

    /// <summary>
    /// Disconnects a bank from the current budget. When the same consent feeds
    /// accounts in another budget those keep syncing; otherwise it is revoked.
    /// </summary>
    public Task Disconnect(BankConnection connection) => Try(async services =>
    {
        if (CurrentLedgerId is not { } ledger) return;
        var session = await Task.Run(() => services.Store.RemoveConnection(connection.Id, ledger));
        await ReloadAll();
        if (session is not null) await Revoke(services, session);
    });

    public Task MoveAccount(BankAccount account, Ledger ledger) => Try(async services =>
    {
        await Off(() => services.Store.MoveAccount(account.Id, ledger.Id));
        await ReloadAll();
    });

    /// <summary>Forwards a budgetapp:// address to the authorisation in flight. Anything unexpected is ignored.</summary>
    public void HandleAuthCallback(Uri url) => _services?.Auth.HandleCallback(url);
    public void CancelAuthorization() => _services?.Auth.Cancel();

    // Sync

    public Task Sync() => Sync(fullHistory: false);

    /// <summary>
    /// Re-pulls the whole available history. Entries already held keep their id,
    /// category and notes.
    /// </summary>
    public Task ResyncFullHistory() => Sync(fullHistory: true);

    /// <summary>
    /// Syncs without being asked, when <see cref="SyncSchedule"/> says it is
    /// time. Does nothing before the credentials are in or with no bank connected.
    /// </summary>
    public async Task SyncIfDue()
    {
        if (_services is not { } services || !IsCredentialsConfigured || IsSyncing) return;
        List<BankAccount> banked;
        try { banked = (await Task.Run(() => services.Store.AllAccounts())).Where(a => a.IsSyncable).ToList(); }
        catch (Exception) { return; }
        if (banked.Count > 0 && SyncSchedule.IsDue(banked.Max(a => a.LastSyncedAt), _lastSyncStartedAt, DateTime.Now)) await Sync();
    }

    /// <summary>This run's last sync, else the newest account's from before.</summary>
    public DateTime? LastSyncedAt => LastSyncReport?.FinishedAt ?? Accounts.Max(a => a.LastSyncedAt);

    private async Task Sync(bool fullHistory)
    {
        if (_services is not { } services || IsSyncing) return;
        IsSyncing = true;
        _lastSyncStartedAt = DateTime.Now;
        Raise(Slice.Sync);
        try
        {
            var report = await Task.Run(() => services.Sync.SyncAll(fullHistory));
            LastSyncReport = report;
            if (report.Failures.FirstOrDefault() is { } failure) ErrorMessage = failure.Error;
            else if (report.TotalAutoFiled is > 0 and var count)
                NoticeMessage = $"{count} new {(count == 1 ? "entry" : "entries")} went straight into a category, from places you have filed before.";
            await ReloadAll();
        }
        finally
        {
            IsSyncing = false;
            Raise(Slice.Sync);
        }
    }

    // Categorisation

    /// <summary>Marked as set by hand, so rules never override the choice.</summary>
    public Task SetCategory(Guid? categoryId, params Transaction[] transactions) => Try(async services =>
    {
        await Off(() => services.Store.SetCategory(categoryId, transactions.Select(t => t.Id).ToList(), manual: true));
        await ReloadTransactions();
    });

    /// <summary>
    /// Other entries from the same place, for offering to file them too. Null
    /// when there is nothing to offer. Searches the whole budget rather than
    /// what Activity is showing.
    /// </summary>
    public Task<SimilarProposal?> SimilarTo(Transaction transaction, Guid categoryId) => Load((store, ledger) =>
    {
        if (MerchantName.Key(transaction) is not { } key) return null;
        var candidates = new List<SimilarTransaction>();
        var alreadyFiled = 0;
        foreach (var other in store.Transactions(new TransactionFilter { LedgerId = ledger, Limit = 100_000 }))
        {
            if (other.Id == transaction.Id || MerchantName.Key(other) is not { } otherKey) continue;
            if (MerchantName.Match(key, otherKey) is not { } match) continue;
            if (other.CategoryId == categoryId) alreadyFiled++;
            else candidates.Add(new SimilarTransaction(other, match));
        }
        // Exact names first, then the looser ones; newest first within each.
        return candidates.Count == 0 ? null : new SimilarProposal(transaction, categoryId,
            candidates.OrderBy(c => c.Match).ThenByDescending(c => c.Transaction.BookingDate).ToList(), alreadyFiled);
    }, (SimilarProposal?)null);

    public Task SaveRule(CategoryRule rule) => Try(async services =>
    {
        if (CurrentLedgerId is not { } ledger) return;
        await Off(() => { services.Store.SaveRule(rule); services.Sync.RecategorizeUncategorized(ledger); });
        Rules = await Task.Run(() => services.Store.AllRules(ledger));
        await ReloadTransactions();
    });

    public Task DeleteRule(CategoryRule rule) => Try(async services =>
    {
        if (CurrentLedgerId is not { } ledger) return;
        await Off(() => services.Store.DeleteRule(rule.Id));
        Rules = await Task.Run(() => services.Store.AllRules(ledger));
        Raise(Slice.Categories);
    });

    public Task SaveCategory(Category category) => Try(async services =>
    {
        if (CurrentLedgerId is not { } ledger) return;
        await Off(() => services.Store.SaveCategory(category, ledger));
        Categories = await Task.Run(() => services.Store.AllCategories(ledger));
        Raise(Slice.Categories);
    });

    public Task DeleteCategory(Category category) => Try(async services =>
    {
        if (CurrentLedgerId is not { } ledger) return;
        await Off(() => services.Store.DeleteCategory(category.Id));
        Categories = await Task.Run(() => services.Store.AllCategories(ledger));
        Rules = await Task.Run(() => services.Store.AllRules(ledger));
        Raise(Slice.Categories);
        await ReloadTransactions();
    });

    // Hiding

    public Task SetHidden(bool hidden, params Transaction[] transactions) => Try(async services =>
    {
        await Off(() => services.Store.SetExcluded(hidden, transactions.Select(t => t.Id).ToList()));
        await ReloadTransactions();
    });

    /// <summary>The rule that would hide everything like this, unless one already covers it.</summary>
    public HideRule? ProposedHideRule(Transaction transaction) =>
        HideRule.Matching(transaction) is { } rule
        && !HideRules.Any(r => r.CounterpartyIban == rule.CounterpartyIban && r.CounterpartyName == rule.CounterpartyName)
            ? rule
            : null;

    /// <summary>How many entries a rule would hide right now, for the confirmation before it is made.</summary>
    public Task<int> VisibleCount(HideRule rule) => Load((store, ledger) => store.TransactionIds(rule, ledger, hidden: false).Count, 0);

    /// <summary>Saves the rule, so future syncs hide matches on arrival, and hides every match already here.</summary>
    public Task AddHideRule(HideRule rule) => Try(async services =>
    {
        if (CurrentLedgerId is not { } ledger) return;
        HideRules = await Task.Run(() =>
        {
            services.Store.SaveHideRule(rule, ledger);
            services.Store.SetExcluded(true, services.Store.TransactionIds(rule, ledger, hidden: false));
            return services.Store.HideRules(ledger);
        });
        Raise(Slice.HideRules);
        await ReloadTransactions();
    });

    /// <summary>Stops a rule. With <paramref name="restore"/>, what it hid comes back too.</summary>
    public Task RemoveHideRule(HideRule rule, bool restore) => Try(async services =>
    {
        if (CurrentLedgerId is not { } ledger) return;
        HideRules = await Task.Run(() =>
        {
            if (restore) services.Store.SetExcluded(false, services.Store.TransactionIds(rule, ledger, hidden: true));
            services.Store.DeleteHideRule(rule.Id);
            return services.Store.HideRules(ledger);
        });
        Raise(Slice.HideRules);
        await ReloadTransactions();
    });

    // Combining

    public IReadOnlyList<Transaction> Linked(Transaction transaction) => _linkedByParent.GetValueOrDefault(transaction.Id, []);

    /// <summary>What a top-level entry counts as: its own amount plus everything combined into it.</summary>
    public Money NetAmount(Transaction transaction) =>
        // Combining refuses mixed currencies; the filter only keeps a later
        // edit to one side from turning into a crash.
        Linked(transaction).Where(t => t.Amount.Currency == transaction.Amount.Currency)
            .Aggregate(transaction.Amount, (sum, t) => sum + t.Amount);

    /// <summary>
    /// What an entry could be combined with: visible top-level entries in the
    /// same currency. Without a search, the ones within 60 days of it; with one,
    /// matches from any date.
    /// </summary>
    public Task<List<Transaction>> CombineCandidates(Transaction anchor, string? search, int days = 60) => Load((store, ledger) =>
    {
        var query = string.IsNullOrWhiteSpace(search)
            ? new TransactionFilter { LedgerId = ledger, From = anchor.BookingDate.AddDays(-days), To = anchor.BookingDate.AddDays(days + 1) }
            : new TransactionFilter { LedgerId = ledger, SearchText = search, Limit = 300 };
        return store.Transactions(query).Where(t => t.Id != anchor.Id && t.Amount.Currency == anchor.Amount.Currency).ToList();
    }, []);

    /// <summary>The entry a group would be kept as.</summary>
    public Transaction? GroupParent(IReadOnlyCollection<Transaction> items) =>
        Transaction.GroupParent(items, _linkedByParent.Keys.ToHashSet());

    public Task Combine(IReadOnlyCollection<Transaction> items) => Try(async services =>
    {
        if (GroupParent(items) is not { } parent) return;
        await Off(() => services.Store.Combine(parent.Id, items.Select(t => t.Id)));
        await ReloadTransactions();
    });

    public Task Separate(Transaction transaction) => Try(async services =>
    {
        await Off(() => services.Store.Separate(transaction.Id));
        await ReloadTransactions();
    });

    public Task SeparateAll(Transaction parent) => Try(async services =>
    {
        await Off(() => services.Store.SeparateAll(parent.Id));
        await ReloadTransactions();
    });

    // Savings and stocks

    public List<Holding> HoldingsOf(HoldingKind kind) => Holdings.Where(h => h.Kind == kind).ToList();
    public IReadOnlyList<HoldingEntry> EntriesOf(Holding holding) => _holdingEntries.GetValueOrDefault(holding.Id, []);
    public List<HoldingMath.Position> Timeline(Holding holding) => HoldingMath.Timeline(EntriesOf(holding));

    /// <summary>What a holding is worth now, and what has gone into it. Null until its first entry.</summary>
    public HoldingMath.Position? PositionOf(Holding holding, DateTime? asOf = null) =>
        HoldingMath.PositionAsOf(asOf ?? DateTime.Now, Timeline(holding));

    private Task ChangeHoldings(Action<LedgerStore, Guid> change) => Try(async services =>
    {
        if (CurrentLedgerId is not { } ledger) return;
        var loaded = await Task.Run(() =>
        {
            change(services.Store, ledger);
            return (Holdings: services.Store.Holdings(ledger), Entries: services.Store.HoldingEntries(ledger));
        });
        if (ledger != CurrentLedgerId) return;
        Holdings = loaded.Holdings;
        _holdingEntries = loaded.Entries.GroupBy(e => e.HoldingId).ToDictionary(g => g.Key, g => g.ToList());
        Raise(Slice.Holdings);
    });

    public Task CreateHolding(Holding holding, IReadOnlyList<HoldingEntry> opening) =>
        ChangeHoldings((store, ledger) => store.CreateHolding(holding, ledger, opening));
    public Task UpdateHolding(Holding holding) => ChangeHoldings((store, _) => store.UpdateHolding(holding));
    public Task DeleteHolding(Holding holding) => ChangeHoldings((store, _) => store.DeleteHolding(holding.Id));
    public Task SaveHoldingEntry(HoldingEntry entry) => ChangeHoldings((store, _) => store.SaveHoldingEntry(entry));
    public Task DeleteHoldingEntry(HoldingEntry entry) => ChangeHoldings((store, _) => store.DeleteHoldingEntry(entry.Id));

    // Mortgage

    /// <summary>The budget's mortgage. A budget has one at most, though the storage would hold more.</summary>
    public Mortgage? Mortgage => Mortgages.Count > 0 ? Mortgages[0] : null;
    public IReadOnlyList<MortgageRepayment> RepaymentsOn(Mortgage mortgage) => _repayments.GetValueOrDefault(mortgage.Id, []);

    private Task<bool> ChangeMortgage(Action<LedgerStore, Guid> change) => Try(async services =>
    {
        if (CurrentLedgerId is not { } ledger) return;
        var loaded = await Task.Run(() =>
        {
            change(services.Store, ledger);
            return (Mortgages: services.Store.Mortgages(ledger), Repayments: services.Store.MortgageRepayments(ledger));
        });
        if (ledger != CurrentLedgerId) return;
        Mortgages = loaded.Mortgages;
        _repayments = loaded.Repayments.GroupBy(r => r.MortgageId).ToDictionary(g => g.Key, g => g.ToList());
        Raise(Slice.Mortgage);
    });

    public Task SaveMortgage(Mortgage mortgage) => ChangeMortgage((store, ledger) => store.SaveMortgage(mortgage, ledger));
    public Task DeleteMortgage(Mortgage mortgage) => ChangeMortgage((store, _) => store.DeleteMortgage(mortgage.Id));
    public Task SaveRepayment(MortgageRepayment repayment) => ChangeMortgage((store, _) => store.SaveMortgageRepayment(repayment));
    public Task DeleteRepayment(MortgageRepayment repayment) => ChangeMortgage((store, _) => store.DeleteMortgageRepayment(repayment.Id));

    /// <summary>Replaces the budget's mortgage with a backup's, plan and repayments both, or sets it up from one.</summary>
    public async Task RestoreMortgage(string json)
    {
        var existing = Mortgage;
        MortgageBackup backup;
        try
        {
            backup = MortgageBackup.Read(json, existing?.Id ?? Guid.NewGuid(), existing?.Currency ?? PrimaryCurrency, existing?.CreatedAt ?? DateTime.Now);
        }
        catch (BudgetException e)
        {
            ErrorMessage = e.Message;
            return;
        }
        if (!await ChangeMortgage((store, ledger) => store.ReplaceMortgage(backup.Mortgage, ledger, backup.Repayments))) return;
        var count = backup.Repayments.Count;
        NoticeMessage = $"Restored the mortgage plan and {count} repayment{(count == 1 ? "" : "s")} from the backup.";
    }

    // Analytics

    private static (DateTime Start, DateTime End) MonthRange(DateTime month) => (month.StartOfMonth(), month.StartOfMonth().AddMonths(1));

    public Task<List<CategoryTotal>> Spending(DateTime month)
    {
        var ((start, end), currency) = (MonthRange(month), PrimaryCurrency);
        return Load((store, ledger) => store.SpendingByCategory(ledger, start, end, currency), []);
    }

    public Task<List<CategoryTotal>> Income(DateTime month)
    {
        var ((start, end), currency) = (MonthRange(month), PrimaryCurrency);
        return Load((store, ledger) => store.IncomeByCategory(ledger, start, end, currency), []);
    }

    /// <summary>What makes up one category's figure for a month. A null category is the uncategorised bucket.</summary>
    public Task<List<CategoryEntry>> EntriesIn(Guid? categoryId, DateTime month)
    {
        var ((start, end), currency) = (MonthRange(month), PrimaryCurrency);
        return Load((store, ledger) => store.Entries(ledger, categoryId, start, end, currency), []);
    }

    public Task<List<DayTotal>> DailyTotals(DateTime month)
    {
        var ((start, end), currency) = (MonthRange(month), PrimaryCurrency);
        return Load((store, ledger) => store.DailyTotals(ledger, start, end, currency), []);
    }

    public Task<List<DayPoint>> CumulativeSpend(DateTime month)
    {
        var ((start, end), currency) = (MonthRange(month), PrimaryCurrency);
        return Load((store, ledger) => store.CumulativeSpend(ledger, start, end, currency), []);
    }

    public Task<List<CounterpartyTotal>> TopCounterparties(DateTime month, int limit = 8)
    {
        var ((start, end), currency) = (MonthRange(month), PrimaryCurrency);
        return Load((store, ledger) => store.TopCounterparties(ledger, start, end, currency, limit), []);
    }

    public Task<List<MonthNet>> MonthlyTrend(int months = 12)
    {
        var currency = PrimaryCurrency;
        return Load((store, ledger) => store.MonthlyNet(ledger, currency, months), []);
    }

    public Task<List<CategoryMonthPoint>> CategoryTrend(int months = 6)
    {
        var currency = PrimaryCurrency;
        return Load((store, ledger) => store.CategoryTrend(ledger, months, currency), []);
    }

    /// <summary>The first month this budget has anything in, so month steppers stop at the start of the history.</summary>
    public async Task<DateTime?> EarliestEntryMonth() =>
        (await Load((store, ledger) => store.EarliestBookingDate(ledger), null))?.StartOfMonth();

    public Task<List<BudgetLine>> BudgetLines(DateTime month) =>
        Load((store, ledger) => store.BudgetLines(month.StartOfMonth(), ledger), []);

    public Task SaveBudgetLine(BudgetLine line) => Try(services => Off(() => services.Store.SaveBudgetLine(line)));

    // Manual entry

    /// <summary>
    /// Records a transaction the user typed in. The direction decides the sign,
    /// so nobody has to type a minus.
    /// </summary>
    public Task AddManualTransaction(Money amount, bool isIncome, DateTime date, string payee, string? note, Guid? categoryId, Guid? accountId) => Try(async services =>
    {
        if (CurrentLedgerId is not { } ledger) return;
        var magnitude = Math.Abs(amount.MinorUnits);
        await Off(() => services.Store.InsertManualTransaction(new Transaction
        {
            AccountId = accountId ?? services.Store.ManualAccount(amount.Currency, ledger).Id,
            DedupeKey = "",
            BookingDate = date,
            Amount = new Money(isIncome ? magnitude : -magnitude, amount.Currency),
            CounterpartyName = payee.Length == 0 ? null : payee,
            RemittanceInfo = note,
            CategoryId = categoryId,
            IsCategoryManual = categoryId is not null
        }));
        await ReloadAll();
    });

    public Task UpdateTransaction(Transaction transaction) => Try(async services =>
    {
        await Off(() => services.Store.UpdateTransaction(transaction));
        await ReloadTransactions();
    });

    public Task DeleteTransaction(Transaction transaction) => Try(async services =>
    {
        await Off(() => services.Store.DeleteTransaction(transaction.Id));
        await ReloadAll();
    });

    /// <summary>Only entries keyed in by hand can be edited freely or deleted: a synced one would just come back.</summary>
    public static bool IsManual(Transaction transaction) => transaction.DedupeKey.StartsWith("manual|", StringComparison.Ordinal);
}
