using Budget.Banking;
using Microsoft.Win32;

namespace Budget.Services;

/// <summary>
/// Tells Windows that budgetapp:// addresses open this app. The installer does
/// it too; doing it again at every start keeps it right when the app is run
/// from another folder.
/// </summary>
internal static class LinkScheme
{
    public static void Register()
    {
        if (Environment.ProcessPath is not { } exe) return;
        try
        {
            using var scheme = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{BankAuthCoordinator.CallbackScheme}");
            scheme.SetValue("", "URL:Budget bank sign-in");
            scheme.SetValue("URL Protocol", "");
            using var icon = scheme.CreateSubKey("DefaultIcon");
            icon.SetValue("", $"\"{exe}\",0");
            using var command = scheme.CreateSubKey(@"shell\open\command");
            command.SetValue("", $"\"{exe}\" \"%1\"");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            // Locked down by policy. Only connecting a bank needs it, and that will say what went wrong.
        }
    }
}
