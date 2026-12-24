# How this relates to the Mac app

The Mac app (SwiftUI) is the original. This follows it screen by screen, down to
the wording, colours and spacing. A change in one should be made in the other.

## The same

- The database: same tables, same schema version, same identity for each
  transaction. A `budget.sqlite` from one opens in the other.
- The arithmetic. `tests/Budget.Tests/mac-mortgage-figures.json` holds figures
  produced by the Mac app; the mortgage code must match them to the cent, so
  resist tidying it.
- The bank connection, through the same redirect page.

## Different on purpose

| Mac | Windows |
|---|---|
| Keychain | DPAPI: `credentials.dat`, readable by this Windows account only |
| Sheets attached to the window | Dialogs inside the window, dimmed behind, like Windows' own |
| ⌘R | Ctrl+R or F5; Ctrl+F searches in Activity |
| SF Pro | Segoe UI Variable, or Segoe UI on Windows 10 |
| SF Symbols | Fluent UI System Icons |
| Window title bar | Windows' caption buttons with snap layouts, and Mica on Windows 11 |
| Credentials pasted by hand | A setup guide that takes the downloaded key file |

The database stores icons by their SF Symbols name on both. `tools/make-icons.py`
maps each name to a Fluent icon and writes `src/Budget/Assets/icons.txt`; add a
line there when the Mac app gains an icon.

SF Pro Expanded has no counterpart on Windows, so headings are in Segoe UI Black.
