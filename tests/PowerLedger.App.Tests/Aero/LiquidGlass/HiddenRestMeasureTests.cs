using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PowerLedger.App.Aero;
using Xunit.Abstractions;

namespace PowerLedger.App.Tests;

/// <summary>
/// Perf review 17's measurement, in this test process as the harness (never the installed App): the Aero window over
/// the real GPU glass with its intro video played, then hidden, then rested, then shown again. Private bytes, working
/// set and the managed heap's commit at each step. A measurement, not a gate: run by hand.
/// </summary>
public class HiddenRestMeasureTests(ITestOutputHelper output)
{
    private static string Sample(string step)
    {
        var info = GC.GetGCMemoryInfo();
        using var me = Process.GetCurrentProcess();
        me.Refresh();
        return $"{step}: private {me.PrivateMemorySize64 / 1048576.0:F0} MB, working set {me.WorkingSet64 / 1048576.0:F0} MB, managed heap {GC.GetTotalMemory(false) / 1048576.0:F0} MB (committed {info.TotalCommittedBytes / 1048576.0:F0} MB), modules {me.Modules.Count}";
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public void Hidden_the_app_lets_go_of_its_glass_and_video()
        => UiHarness.OnUi(() => ScreenCapture.Aware(() =>
        {
            LiquidGlassSources.ExcludeFromCapture = true;
            LiquidGlassSources.AllowScreenshots = false;
            LiquidGlassSources.GpuAllowed = true;
            var desk = ScreenCapture.Show(new Border { Background = new SolidColorBrush(Color.FromRgb(70, 130, 180)) }, 0, 0, 10, 10);
            (desk.Left, desk.Top, desk.Width, desk.Height) = (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            using var saver = new FakeSaver();
            var shell = AeroFixtures.Shell(saver);
            var intro = new AeroIntro(IntroMedia.Installed, MediaIntroPlayer.Open, shell.Settings);
            var window = AeroHost.Window(shell, Theme.Dark, intro: intro);
            LiquidGlassSources.Override = null;
            (window.Left, window.Top, window.Width, window.Height) = (60, 40, 1100, 700);
            window.Show();
            try
            {
                output.WriteLine(Sample("before the window settles"));
                UiHarness.Pump(TimeSpan.FromSeconds(4));
                window.WatchIntroVideo(null);
                UiHarness.Pump(TimeSpan.FromSeconds(6));
                output.WriteLine($"intro {intro.State}");
                output.WriteLine(Sample("shown, glass and intro"));
                window.Hide();
                UiHarness.Pump(TimeSpan.FromSeconds(3));
                output.WriteLine(Sample("hidden 3 s (today: all that happens)"));
                var watch = Stopwatch.StartNew();
                window.RestIntroVideo();
                UiHarness.Pump(TimeSpan.FromSeconds(1));
                output.WriteLine(Sample("intro closed"));
                LiquidGlassSources.Rest();
                MonitorCapture.AwaitEnded(TimeSpan.FromSeconds(1));
                D3D9Bridge.Release();
                UiHarness.Pump(TimeSpan.FromSeconds(1));
                output.WriteLine(Sample("glass let go"));
                watch.Restart();
                MemoryRest.Release(window);
                output.WriteLine($"rest took {watch.ElapsedMilliseconds} ms");
                UiHarness.Pump(TimeSpan.FromSeconds(2));
                output.WriteLine(Sample("hidden, rested"));
                watch.Restart();
                window.Show();
                var gpu = () => LiquidGlassSources.Live.OfType<WindowGlassSource>().Select(s => s.Gpu).FirstOrDefault(g => g is { Frames: > 0 });
                UiHarness.PumpUntil(() => gpu() != null, TimeSpan.FromSeconds(10), "the glass's first frame after the rest");
                output.WriteLine($"first glass frame {watch.ElapsedMilliseconds} ms after show");
                UiHarness.Pump(TimeSpan.FromSeconds(3));
                output.WriteLine(Sample("shown again"));
            }
            finally
            {
                window.CloseForSwitch();
                desk.Close();
            }
            return 0;
        }));
}
