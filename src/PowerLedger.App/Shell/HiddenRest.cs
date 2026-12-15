using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using PowerLedger.App.Aero;

namespace PowerLedger.App;

/// <summary>
/// Perf review 17: once no App window has shown (every one hidden to the tray or minimised, the overlay too) for
/// <see cref="After"/>, the App rests once (<see cref="MemoryRest"/>). One timer, armed only while nothing shows and
/// stopped when it fires or a window shows; nothing else wakes while hidden. Shown again, what was let go is made again
/// as it is needed. Call on the UI thread.
/// </summary>
internal sealed class HiddenRest(Action rest, TimeSpan? after = null) : IDisposable
{
    /// <summary>How long every window stays hidden before the App rests.</summary>
    public static readonly TimeSpan After = TimeSpan.FromMinutes(1);

    private DispatcherTimer? _timer;
    private bool _shows = true;

    /// <summary>Whether the App has rested since a window last showed, for the tests.</summary>
    public bool Rested { get; private set; }

    /// <summary>Whether the timer is armed, for the tests.</summary>
    internal bool Waiting => _timer is { IsEnabled: true };

    /// <summary>Any window shows now (WindowWatch.Shows): hidden, the timer arms; shown, it stops.</summary>
    public void Shows(bool shows)
    {
        if (shows == _shows) return;
        _shows = shows;
        if (shows)
        {
            _timer?.Stop();
            Rested = false;
            return;
        }
        if (Rested) return;
        _timer ??= new DispatcherTimer(after ?? After, DispatcherPriority.Background, OnTick, Dispatcher.CurrentDispatcher);
        _timer.Stop();
        _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _timer?.Stop();
        if (_shows || Rested) return;
        Rested = true;
        rest();
    }

    public void Dispose() => _timer?.Stop();
}

/// <summary>
/// What the App lets go of at rest (perf review 17): an intro video still open and its decoder; every hidden window's
/// liquid glass, and once all have gone, each monitor's capture with its device (trimmed first), desktop duplication,
/// desktop copy, move maps and swap chains, and the Direct3D 9Ex bridge; then the managed heap is compacted and handed
/// back, and the working set trimmed. Each is made again on show as it is needed. On the UI thread.
/// </summary>
internal static class MemoryRest
{
    /// <summary>Rests with <paramref name="windows"/> (the shell's window: an Aero one's intro closes).</summary>
    public static void Release(params Window?[] windows)
    {
        foreach (var window in windows)
        {
            if (window is AeroWindow aero) aero.RestIntroVideo();
        }
        LiquidGlassSources.Rest();
        // A session ends its thread, and its device, once its last window has gone: at once, as it was waiting.
        if (MonitorCapture.SessionCount == 0 && MonitorCapture.AwaitEnded(TimeSpan.FromSeconds(1))) D3D9Bridge.Release();
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);
}
