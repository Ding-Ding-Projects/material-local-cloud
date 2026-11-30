using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace LocalCloud.Client.Guard;

/// <summary>
/// One app per person. The first launch owns a mutex and a local pipe that only the current user may open;
/// a second launch asks the first to come forward and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop = new();
    private readonly string _pipe;
    private Task? _server;

    private SingleInstance(Mutex mutex, string pipe) { _mutex = mutex; _pipe = pipe; }

    /// <summary>Raised on a background thread when another launch asked this one to come forward.</summary>
    public event Action? FocusRequested;

    private static string Suffix(string name)
    {
        var sid = OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName : Environment.UserName;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name + "|" + sid)))[..24];
    }

    /// <summary>The first caller gets an instance; later callers get null after the first one was asked to focus.</summary>
    public static SingleInstance? TryAcquire(string name, TimeSpan? wait = null)
    {
        var suffix = Suffix(name);
        var mutex = new Mutex(false, @"Local\mlc-app-" + suffix);
        bool owned;
        try { owned = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { owned = true; }
        var pipe = "mlc-focus-" + suffix;
        if (owned) return new SingleInstance(mutex, pipe);
        mutex.Dispose();
        Ask(pipe, wait ?? TimeSpan.FromSeconds(3));
        return null;
    }

    private static void Ask(string pipe, TimeSpan wait)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect((int)wait.TotalMilliseconds);
            client.WriteByte(1);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { }
    }

    public void Listen() => _server = Task.Run(Serve);

    private async Task Serve()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var server = CreateServer();
                await server.WaitForConnectionAsync(_stop.Token);
                var buffer = new byte[1];
                var read = await server.ReadAsync(buffer, _stop.Token);
                if (read == 1 && buffer[0] == 1) FocusRequested?.Invoke();
            }
            catch (OperationCanceledException) { return; }
            catch (IOException) { await Task.Delay(200); }
        }
    }

    private NamedPipeServerStream CreateServer()
    {
        if (!OperatingSystem.IsWindows()) return new NamedPipeServerStream(_pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(_pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 64, 64, security);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _server?.Wait(1000); } catch (AggregateException) { }
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex.Dispose();
        _stop.Dispose();
    }
}
