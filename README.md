# Budget for Windows

A personal budget for Windows 10 and 11 that keeps everything on your own PC:
what came in, what went out and where it went, with your bank's transactions
arriving by themselves. It is the Windows edition of the Mac app Budget, with
the same screens and figures.

## Install

1. Download **Budget-Setup** from the latest release.
2. Open it. Windows may say *Windows protected your PC*, because the installer
   is not signed with a paid certificate. Choose **More info**, then **Run anyway**.
3. Budget opens, and a guide walks you through connecting your bank. It takes
   about fifteen minutes, once. You can skip it and add entries by hand.

It needs 64-bit Windows 10 (1809 or later) or Windows 11, installs for your
account only, and never asks for an administrator. Installing a newer version
over it keeps your data.

## Connecting a bank

Banks share data only through licensed companies. Budget uses
[Enable Banking](https://enablebanking.com), which is free for your own personal
accounts. Everybody makes their **own** account there: the free plan only reads
accounts you link yourself, so one person's registration cannot serve another.

The guide in the app has every step. In short:

1. Sign in at Enable Banking with your email address.
2. Under **API applications**, register an application in the **Production**
   environment, with `https://giatrgio.github.io/budget-auth/` as redirect URL.
   Your browser downloads a `.pem` key file.
3. Give Budget that file.
4. On the same page, press **Activate by linking accounts** and link each bank.
5. In Budget, choose **Connect a bank** and approve once more.

Most banks ask you to approve again after 180 days. Budget counts down to it.

## Where things are

| What | Where |
|---|---|
| Entries, categories, budgets | `%LOCALAPPDATA%\Budget\budget.sqlite` |
| The bank key | `%LOCALAPPDATA%\Budget\credentials.dat`, encrypted by Windows for your account |
| The app | `%LOCALAPPDATA%\Programs\Budget` |

Uninstalling removes the app and leaves the first two, so installing again picks
up where you were. Delete the folder to remove everything. Budget talks to
`api.enablebanking.com` and to nothing else. See [privacy](docs/PRIVACY.md) and
[terms](docs/TERMS.md).

## Development

C# on .NET 10 and WPF, without XAML. It compiles on a Mac or Linux too; running
it takes Windows.

```
dotnet run --project src/Budget                                # Windows
dotnet run --project tests/Budget.Tests                        # the logic, anywhere
dotnet run --project tests/Budget.Screens -- pictures sample   # every screen, Windows
installer/build.ps1                                            # the installer, needs Inno Setup 6
```

To look around without touching your own data, fill a folder with made-up
entries and open that:

```
dotnet run --project tests/Budget.Tests -- --sample C:\Temp\sample
Budget.exe --data C:\Temp\sample
```

| Folder | Holds |
|---|---|
| `src/Budget.Core` | Database, bank sync, mortgage arithmetic; no Windows in it |
| `src/Budget/Look` | Theme, icons, charts and the pieces screens are built from |
| `src/Budget/Screens`, `Sheets` | The pages, and what opens over them |
| `src/Budget/Services` | Protected storage, one running copy, the `budgetapp:` address |
| `tests/Budget.Tests` | Checks for the logic, including mortgage figures taken from the Mac app |
| `tests/Budget.Screens` | Opens the app on made-up data and photographs every screen |

Every push builds the installer on a real Windows machine, installs it, starts
the app, updates it and uninstalls it. To release, change `<Version>` in
`Directory.Build.props`, push a tag like `v1.0.1`, and attach the installer from
that build to a release. [PORTING.md](docs/PORTING.md) says what differs from the
Mac app and why. Other people's work in here is listed in
[THIRD-PARTY.md](docs/THIRD-PARTY.md).
