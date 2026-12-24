using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Budget.Banking;
using Budget.Look;
using Budget.Services;
using Budget.Shell;

namespace Budget;

internal sealed class App : Application
{
    public static AppModel Model { get; private set; } = null!;
    public static MainWindow Window { get; private set; } = null!;

    [STAThread]
    private static int Main(string[] arguments)
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Budget");
        var isTrial = false;
        string? address = null;
        for (var i = 0; i < arguments.Length; i++)
        {
            // Another folder is another, separate Budget: for trying things out
            // without touching the real one.
            if (arguments[i] == "--data" && i + 1 < arguments.Length) (data, isTrial) = (arguments[++i], true);
            else if (arguments[i].StartsWith(BankAuthCoordinator.CallbackScheme + ":", StringComparison.OrdinalIgnoreCase)) address = arguments[i];
        }

        using var instance = new SingleInstance(data);
        if (!instance.IsFirst)
        {
            instance.Send(address ?? "");
            return 0;
        }

        if (!isTrial) LinkScheme.Register();
        var app = Create(data, new ProtectedSecrets(Path.Combine(data, "credentials.dat")), OpenInBrowser);
        // Messages arrive on a thread of their own.
        instance.Listen(message => Window.Dispatcher.BeginInvoke(() =>
        {
            Window.BringForward();
            if (Uri.TryCreate(message, UriKind.Absolute, out var url)) Model.HandleAuthCallback(url);
        }));
        Window.Show();
        return app.Run();
    }

    /// <summary>Everything but showing the window, so a test can use other storage and another browser.</summary>
    public static App Create(string dataFolder, ISecretStore secrets, Func<Uri, bool> openBrowser, HttpClient? http = null)
    {
        var app = new App { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) => OnUnhandled(dataFolder, e);
        Theme.Follow(app);
        Model = new AppModel(dataFolder, secrets, openBrowser, http);
        app.MainWindow = Window = new MainWindow();
        return app;
    }

    public static bool OpenInBrowser(Uri url)
    {
        // Only ever the web: these addresses come from a server.
        if (url.Scheme != Uri.UriSchemeHttps) return false;
        try
        {
            using var started = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>
    /// A drawing or click that goes wrong costs a line in the banner, not the
    /// app: everything typed is already saved. The details go to a file that
    /// holds no amounts or names, only where in the code it happened.
    /// </summary>
    private static void OnUnhandled(string folder, DispatcherUnhandledExceptionEventArgs e)
    {
        try { File.WriteAllText(Path.Combine(folder, "last-error.txt"), $"{DateTime.Now:u}\n{e.Exception.GetType()}\n{e.Exception.StackTrace}"); }
        catch (IOException) { }
        if (Model.Status == AppStatus.Loading) return;
        e.Handled = true;
        Model.ErrorMessage = $"Something went wrong: {e.Exception.Message}";
    }
}
