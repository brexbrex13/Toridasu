using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace ModernLauncher.Windows;

/// <summary>
/// One launcher per Windows session; a second launch requests foreground activation and may hand
/// over a short message (a <c>modernlauncher:</c> link) through a pipe only the same user can open.
/// </summary>
internal sealed class SingleInstanceCoordinator : IDisposable
{
    private const int MaxMessageBytes = 4096;
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activation;
    private readonly RegisteredWaitHandle _subscription;
    private readonly CancellationTokenSource _listening = new();
    private readonly Task _listener;

    private SingleInstanceCoordinator(Mutex mutex, EventWaitHandle activation, RegisteredWaitHandle subscription,
        string pipeName, Action<string?> onActivationRequested)
    {
        _mutex = mutex;
        _activation = activation;
        _subscription = subscription;
        _listener = Task.Run(() => ListenAsync(pipeName, onActivationRequested, _listening.Token));
    }

    public static SingleInstanceCoordinator? TryAcquire(string identity, Action<string?> onActivationRequested,
        string? message = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        ArgumentNullException.ThrowIfNull(onActivationRequested);

        var name = @"Local\ModernLauncher-" + identity;
        var pipeName = PipeName(identity);
        var mutex = new Mutex(true, name + "-mutex", out var firstInstance);
        if (!firstInstance)
        {
            // Windows only lets the process the user just started take the foreground; pass that right on.
            AllowSetForegroundWindow(AsfwAny);
            try
            {
                if (message is not null && TrySend(pipeName, message)) return null;
                // The other process may still be starting; it will show its own window in that case.
                using var signal = EventWaitHandle.OpenExisting(name + "-activate");
                signal.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { }
            finally { mutex.Dispose(); }
            return null;
        }

        try
        {
            var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-activate");
            try
            {
                var subscription = ThreadPool.RegisterWaitForSingleObject(signal, (_, timedOut) =>
                {
                    if (timedOut) return;
                    try { onActivationRequested(null); }
                    catch (Exception) { /* Never crash the launcher from a thread-pool callback. */ }
                }, null, Timeout.Infinite, false);
                return new SingleInstanceCoordinator(mutex, signal, subscription, pipeName, onActivationRequested);
            }
            catch { signal.Dispose(); throw; }
        }
        catch
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
            throw;
        }
    }

    // Pipe names are machine-wide, so include the user and session to keep instances apart.
    private static string PipeName(string identity)
    {
        var user = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        return "ModernLauncher-" + identity + "-" + user + "-" + Process.GetCurrentProcess().SessionId;
    }

    private static bool TrySend(string pipeName, string message)
    {
        var bytes = Encoding.UTF8.GetBytes(message);
        if (bytes.Length > MaxMessageBytes) return false;
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task ListenAsync(string pipeName, Action<string?> callback, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                var buffer = new byte[MaxMessageBytes + 1];
                var total = 0;
                int read;
                while (total < buffer.Length &&
                       (read = await server.ReadAsync(buffer.AsMemory(total), token).ConfigureAwait(false)) > 0)
                    total += read;
                if (total <= MaxMessageBytes)
                {
                    try { callback(Encoding.UTF8.GetString(buffer, 0, total)); }
                    catch (Exception) { /* Never stop listening because of one bad request. */ }
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception)
            {
                try { await Task.Delay(250, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    public void Dispose()
    {
        _listening.Cancel();
        try { _listener.Wait(1000); } catch (AggregateException) { }
        _listening.Dispose();
        _subscription.Unregister(null);
        _activation.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }

    private const int AsfwAny = -1;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
