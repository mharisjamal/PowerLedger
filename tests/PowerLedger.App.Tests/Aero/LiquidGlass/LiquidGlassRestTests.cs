using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PowerLedger.App.Aero;
using Shouldly;
using Xunit.Abstractions;

namespace PowerLedger.App.Tests;

/// <summary>
/// Perf review 17 on the real screen: a hidden window's glass rests (its GPU path, the monitor's capture and device, the
/// Direct3D 9Ex bridge all let go), keeps its tone, stays at rest while hidden whatever switch flips, and shown again
/// takes the path afresh: its first frame shows the desktop as it is now, not as it was.
/// </summary>
public class LiquidGlassRestTests(ITestOutputHelper output)
{
    private static WindowGlassSource Source(LiquidGlassBackdrop glass)
        => LiquidGlassSources.Live.OfType<WindowGlassSource>().Single(s => s.Gpu?.Composes(glass) == true || s.Resting || s.Gpu != null);

    [Fact]
    public void Hidden_the_glass_rests_and_shown_again_it_draws_the_desktop_as_it_is_now()
        => UiHarness.OnUi(() => ScreenCapture.Aware(() =>
        {
            LiquidGlassSources.Override = null;
            LiquidGlassSources.ExcludeFromCapture = true;
            LiquidGlassSources.AllowScreenshots = false;
            LiquidGlassSources.GpuAllowed = true;
            LiquidGlassGovernor.Reset();
            var desk = ScreenCapture.Show(new Border { Background = new SolidColorBrush(Color.FromRgb(46, 139, 87)) }, 0, 0, 10, 10);
            desk.Topmost = true;
            (desk.Left, desk.Top, desk.Width, desk.Height) = (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            var glass = new LiquidGlassBackdrop { CornerRadius = new CornerRadius(0), Width = 240, Height = 160, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            var window = ScreenCapture.Show(new Grid { Background = Brushes.Magenta, Children = { glass } }, 300, 200, 240, 160);
            window.Topmost = true;
            try
            {
                UiHarness.PumpUntil(() => glass.Composed && Source(glass).Gpu!.Frames > 0 && glass.Tone != null, TimeSpan.FromSeconds(20), "a frame and a tone on the GPU path");
                var source = Source(glass);
                var tone = glass.Tone;

                // Shown, nothing rests.
                LiquidGlassSources.Rest().ShouldBe(0);
                source.Resting.ShouldBeFalse();

                window.Hide();
                LiquidGlassSources.Rest().ShouldBe(1);
                source.Resting.ShouldBeTrue();
                source.Gpu.ShouldBeNull();
                glass.OnGpu.ShouldBeFalse();
                MonitorCapture.SessionCount.ShouldBe(0, "the last window gone, the capture goes");
                MonitorCapture.AwaitEnded(TimeSpan.FromSeconds(2)).ShouldBeTrue("the capture's thread, and its device, ended");
                D3D9Bridge.Release();
                D3D9Bridge.Count.ShouldBe(0);

                // A switch flipped while hidden doesn't wake it; nor does time.
                LiquidGlassSources.AllowScreenshots = true;
                LiquidGlassSources.AllowScreenshots = false;
                UiHarness.Pump(TimeSpan.FromMilliseconds(500));
                source.Resting.ShouldBeTrue();
                MonitorCapture.SessionCount.ShouldBe(0);
                glass.Tone.ShouldBe(tone, "the ink stays as it was");

                // The desktop changes while the glass rests.
                ((Border)desk.Content).Background = new SolidColorBrush(Color.FromRgb(70, 130, 180));
                UiHarness.Pump(TimeSpan.FromMilliseconds(300));
                var watch = Stopwatch.StartNew();
                window.Show();
                source.Resting.ShouldBeFalse("awake as it shows");
                glass.OnGpu.ShouldBeTrue("on the GPU path before WPF draws the window");
                UiHarness.PumpUntil(() => source.Gpu is { Frames: > 0 }, TimeSpan.FromSeconds(10), "the first frame after the rest");
                output.WriteLine($"first frame {watch.ElapsedMilliseconds} ms after show");
                UiHarness.Pump(TimeSpan.FromMilliseconds(300));
                var read = source.Gpu!.ReadAsync(glass);
                UiHarness.PumpUntil(() => read.IsCompleted, TimeSpan.FromSeconds(10), "the read back");
                var pixels = read.Result;
                var shown = 0;
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    // The new colour brightened by 1.1: (77, 143, 198), within the 8 bit linearRGB trip's steps.
                    if (pixels[i + 3] == 255 && Math.Abs(pixels[i + 2] - 77) <= 3 && Math.Abs(pixels[i + 1] - 143) <= 3 && Math.Abs(pixels[i] - 198) <= 3) shown++;
                }
                output.WriteLine($"pixels showing the desktop as it is now: {shown} of {pixels.Length / 4}");
                (shown / (double)(pixels.Length / 4)).ShouldBeGreaterThan(0.99);
            }
            finally
            {
                window.Close();
                desk.Close();
            }
            return 0;
        }));
}
