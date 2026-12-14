using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace ModernLauncher;

/// <summary>
/// Measures how long the launcher takes to appear. Written only when MODERNLAUNCHER_PERF_LOG names a file,
/// so normal use writes nothing.
/// </summary>
public partial class MainWindow
{
    internal double? LastShowMilliseconds { get; private set; }
    private bool _startupMeasured;

    /// <summary>Time to rebuild and lay out the whole window, the main cost of showing it.</summary>
    internal double MeasureRender()
    {
        var watch = Stopwatch.StartNew();
        Render();
        UpdateLayout();
        return watch.Elapsed.TotalMilliseconds;
    }

    private void MeasureShow(Stopwatch watch)
    {
        // ContextIdle runs after layout and rendering of the shown window.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            LastShowMilliseconds = watch.Elapsed.TotalMilliseconds;
            WriteTiming("show", LastShowMilliseconds.Value);
        }), DispatcherPriority.ContextIdle);
    }

    private void MeasureStartup()
    {
        if (_startupMeasured) return;
        _startupMeasured = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            using var process = Process.GetCurrentProcess();
            WriteTiming("startup", (DateTime.Now - process.StartTime).TotalMilliseconds);
        }), DispatcherPriority.ContextIdle);
    }

    private static void WriteTiming(string kind, double milliseconds)
    {
        var log = Environment.GetEnvironmentVariable("MODERNLAUNCHER_PERF_LOG");
        if (string.IsNullOrWhiteSpace(log)) return;
        try { File.AppendAllText(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{kind}\t{milliseconds:F0}ms{Environment.NewLine}"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
