using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PowerLedger.App.Aero;

namespace PowerLedger.App.Tests;

/// <summary>
/// Plan AG, Aero item 3, on the real screen (the GPU path, as the App draws): the Aero window at the board's 1440 by 900,
/// its top left on the screen's, over the board's background shown full screen and handed to the engine as the desktop
/// (MonitorCapture.StillPicture), the Dashboard with the board's figures, and an empty dialog open over it, clear and in
/// the theme's dialog tint. The dialog is grabbed from the screen (BitBlt, our windows let into capture) into
/// app\screen-dialog-*.png, for a diff against Edge's dialog at the display's scale (ref\Dialog-*-125.png). Proof only:
/// drawn when PL_PROOF_DIR holds ref\Main-bg-125.png. It uses nothing newer than the build before Plan AG, so the same
/// test measures both.
/// </summary>
[Trait("Category", "UI")]
[Collection(AeroMotionScope.Name)]
public class AeroOnScreenProofTests
{
    private static string? Proof => Environment.GetEnvironmentVariable("PL_PROOF_DIR") is { Length: > 0 } dir && Directory.Exists(dir) ? dir : null;

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [Fact]
    public void A_dialog_over_the_dashboard_on_the_screen()
    {
        if (Proof is not { } dir || !File.Exists(Path.Combine(dir, "ref", "Main-bg-125.png"))) return;
        var output = Path.Combine(dir, "app");
        Directory.CreateDirectory(output);
        var label = Environment.GetEnvironmentVariable("PL_PROOF_LABEL") is { Length: > 0 } l ? l : "now";
        UiHarness.OnUi(() => LiquidGlassScreen(() =>
        {
            var picture = LiquidGlassProofTests.Load(Path.Combine(dir, "ref", "Main-bg-125.png"));
            MonitorCapture.StillPicture = picture;
            LiquidGlassSources.ExcludeFromCapture = false;
            var image = new Image { Source = picture, Stretch = Stretch.None };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            var desk = ScreenCapture.Show(new Border { Background = Brushes.Black, Child = image }, 0, 0, 10, 10);
            var scale = VisualTreeHelper.GetDpi(desk).DpiScaleX;
            (desk.Left, desk.Top, desk.Width, desk.Height) = (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            (image.Width, image.Height) = (picture.PixelWidth / scale, picture.PixelHeight / scale);
            using var saver = new FakeSaver();
            var window = AeroHost.Window(AeroFixtures.Shell(saver), Theme.Dark);
            LiquidGlassSources.Override = null;   // the live glass, after the harness's own (AeroHost hands every window none)
            using var motion = AeroMotion.Force(true);
            (window.Left, window.Top, window.Width, window.Height, window.Topmost) = (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, 1440, 900, true);
            window.Show();
            try
            {
                UiHarness.Pump(TimeSpan.FromSeconds(1));
                LiquidGlassProofTests.ClientOf(window, 1440, 900);
                window.Page = Page.Dashboard;
                UiHarness.Pump(TimeSpan.FromSeconds(2));
                MockupData.Apply(window);
                var modal = window.OpenModal(null, new Border { Height = 200 });
                UiHarness.Pump(TimeSpan.FromSeconds(2));
                void Grab(string name)
                {
                    DwmFlush();
                    var at = modal.PointToScreen(new Point(0, 0));
                    int x = (int)Math.Round(at.X), y = (int)Math.Round(at.Y), w = (int)Math.Round(modal.ActualWidth * scale), h = (int)Math.Round(modal.ActualHeight * scale);
                    var pixels = ScreenCapture.Grab(x, y, w, h);
                    for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
                    LiquidGlassProofTests.Write(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4), Path.Combine(output, $"screen-{name}-{label}.png"));
                    var glass = UiHarness.Find<LiquidGlassBackdrop>(modal)!;
                    var state = string.Join(" | ", LiquidGlassSources.Live.OfType<WindowGlassSource>().Select(s => s.Gpu?.State ?? s.Kind.ToString()));
                    File.WriteAllText(Path.Combine(output, $"screen-{name}-{label}.txt"),
                        FormattableString.Invariant($"{x} {y} {w} {h} {scale}\ndialog glass: on GPU {glass.OnGpu}, composed {glass.Composed}, shows GPU picture {glass.ShowsGpu}, kind {glass.Kind}\n{state}"));
                }
                Grab("dialog");
                modal.Background = Brushes.Transparent;
                UiHarness.Pump(TimeSpan.FromSeconds(1.5));
                Grab("dialog-clear");
            }
            finally
            {
                window.CloseForSwitch();
                desk.Close();
                MonitorCapture.StillPicture = null;
                LiquidGlassSources.ExcludeFromCapture = true;
                UiHarness.NoCapture();
            }
            return 0;
        }));
    }

    private static T LiquidGlassScreen<T>(Func<T> work) => ScreenCapture.Aware(work);
}
