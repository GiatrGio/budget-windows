using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Budget.Services;

/// <summary>
/// Keeps one Budget running per data folder. The bank's reply arrives as a
/// budgetapp:// address, for which Windows starts the app again; that second
/// copy hands the address to the first and leaves.
/// </summary>
internal sealed partial class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipe;
    private readonly CancellationTokenSource _stop = new();

    public bool IsFirst { get; }

    public SingleInstance(string dataFolder)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataFolder).ToUpperInvariant())))[..16];
        _pipe = $"Budget-{key}";
        _mutex = new Mutex(false, $@"Local\Budget-{key}");
        try { IsFirst = _mutex.WaitOne(0); }
        catch (AbandonedMutexException) { IsFirst = true; }
    }

    /// <summary>Passes a message to the copy already running: an address, or nothing to just bring it forward.</summary>
    public void Send(string message)
    {
        try
        {
            // Only the program the user just started may put a window in front,
            // so it passes that right on.
            AllowSetForegroundWindow(-1);
            using var pipe = new NamedPipeClientStream(".", _pipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(4000);
            using var writer = new StreamWriter(pipe);
            writer.Write(message);
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { /* It is closing; nothing to hand over to. */ }
    }

    public async void Listen(Action<string> received)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_pipe, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var reader = new StreamReader(pipe);
                received(await reader.ReadToEndAsync(_stop.Token));
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(200); }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (IsFirst) _mutex.ReleaseMutex();
        _mutex.Dispose();
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
