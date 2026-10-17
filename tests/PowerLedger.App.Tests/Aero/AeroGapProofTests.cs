using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PowerLedger.App.Aero;

namespace PowerLedger.App.Tests;

/// <summary>
/// Plan AG, the Aero mockup gaps: the App drawn over the mockup's own background (ref\Main-bg.png, the board without its
/// glass, rendered in headless Edge) for a pixel diff against the board (ref\Main.png) and against the board with a dialog
/// over it (ref\Dialog.png): the Dashboard at rest, the top bar's capsule open, and an empty dialog over the Dashboard,
/// clear and in the theme's dialog tint. Proof only: drawn when PL_PROOF_DIR names a folder holding the references.
/// </summary>
[Trait("Category", "UI")]
[Collection(AeroMotionScope.Name)]
public class AeroGapProofTests
{
    private static string? Proof => Environment.GetEnvironmentVariable("PL_PROOF_DIR") is { Length: > 0 } dir && Directory.Exists(dir) ? dir : null;

    /// <summary>The dialog the proofs open: the App's A.Modal, 460 wide, with an empty body 200 high (244 with its padding).</summary>
    internal const double DialogBody = 200;

    [Fact]
    public void The_dashboard_the_open_capsule_and_a_dialog_over_the_mockups_background()
    {
        if (Proof is not { } dir || !File.Exists(Path.Combine(dir, "ref", "Main-bg.png"))) return;
        var output = Path.Combine(dir, "app");
        Directory.CreateDirectory(output);
        foreach (var theme in new[] { Theme.Dark, Theme.Light })
        {
            using var saver = new FakeSaver();
            UiHarness.OnUi(() =>
            {
                var ground = LiquidGlassProofTests.Load(Path.Combine(dir, "ref", "Main-bg.png"));
                // A menu's window has no picture of its own here: its render below lays the board's background under it.
                LiquidGlassSources.Override = source => source.RootVisual is Window
                    ? LiquidGlassProofTests.Behind(ground, source, 1440, 900)
                    : new FakeGlassSource(null, Rect.Empty);
                var window = AeroHost.Window(AeroFixtures.Shell(saver), theme);
                using var motion = AeroMotion.Force(true);
                window.Width = 1440;
                window.Height = 900;
                window.Show();
                try
                {
                    UiHarness.Pump(TimeSpan.FromMilliseconds(600));
                    LiquidGlassProofTests.ClientOf(window, 1440, 900);
                    window.Page = Page.Dashboard;
                    UiHarness.Pump(TimeSpan.FromMilliseconds(1500));
                    MockupData.Apply(window);
                    UiHarness.Pump(TimeSpan.FromMilliseconds(500));
                    window.UpdateLayout();
                    void Save(string name) => LiquidGlassProofTests.Write(LiquidGlassProofTests.Over(ground, window, 1440, 900), Path.Combine(output, $"{name}-{theme}.png"));
                    Save("dashboard");

                    var capsule = (UIElement)window.FindName("TopGroup");
                    capsule.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
                    UiHarness.Pump(TimeSpan.FromMilliseconds(500));
                    window.UpdateLayout();
                    Save("capsule-open");
                    capsule.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
                    UiHarness.PumpUntil(() => !window.WindowButtonsOpen, TimeSpan.FromSeconds(10), "the capsule folding");
                    UiHarness.Pump(TimeSpan.FromMilliseconds(300));

                    var modal = window.OpenModal(null, new Border { Height = DialogBody });
                    UiHarness.Pump(TimeSpan.FromMilliseconds(800));
                    window.UpdateLayout();
                    Save("dialog");
                    if (modal.Background is LinearGradientBrush { GradientStops.Count: 2 } fill)
                        File.WriteAllText(Path.Combine(output, $"dialog-tint-{theme}.txt"), $"{Css(fill.GradientStops[0].Color)} {Css(fill.GradientStops[1].Color)} {Css((Color)window.FindResource("A.C.Scrim"))}");
                    modal.Background = Brushes.Transparent;
                    UiHarness.Pump(TimeSpan.FromMilliseconds(500));
                    window.UpdateLayout();
                    Save("dialog-clear");
                    window.CloseModal(restoreFocus: false);

                    // The household menu as it hangs from Home, its glass over the page: drawn on its own (a render of the window
                    // leaves popups out), its frost lined up where it hangs over the board.
                    var home = (FrameworkElement)window.FindName("HouseholdButton");
                    home.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, home));
                    UiHarness.Pump(TimeSpan.FromMilliseconds(600));
                    var menu = window.OpenMenu!;
                    var pane = (GlassPanel)menu.Template.FindName("PART_Glass", menu);
                    var homeBox = home.TransformToAncestor(window).TransformBounds(new Rect(home.RenderSize));
                    var hangs = new Point(homeBox.Right - pane.ActualWidth, homeBox.Bottom + 8);
                    UiHarness.Find<ContentGlass>(pane)!.Place(hangs, (Visual)window.FindName("Root"));
                    UiHarness.Pump(TimeSpan.FromMilliseconds(300));
                    var shown = new RenderTargetBitmap((int)Math.Ceiling(pane.ActualWidth), (int)Math.Ceiling(pane.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                    var drawn = new DrawingVisual();
                    using (var dc = drawn.RenderOpen())
                    {
                        dc.DrawImage(new CroppedBitmap(ground, new Int32Rect((int)hangs.X, (int)hangs.Y, shown.PixelWidth, shown.PixelHeight)), new Rect(0, 0, shown.PixelWidth, shown.PixelHeight));
                        dc.DrawRectangle(new VisualBrush(pane), null, new Rect(0, 0, pane.ActualWidth, pane.ActualHeight));
                    }
                    shown.Render(drawn);
                    LiquidGlassProofTests.Write(shown, Path.Combine(output, $"menu-{theme}.png"));
                    menu.IsOpen = false;
                }
                finally
                {
                    window.CloseForSwitch();
                    LiquidGlassSources.Override = null;
                    UiHarness.NoCapture();
                }
            });
        }
    }

    private static string Css(Color c) => FormattableString.Invariant($"rgba({c.R},{c.G},{c.B},{c.A / 255.0:0.###})");

    /// <summary>
    /// What the dialog's glass ought to show, worked out on the CPU (GlassRecipeCpu, the recipe's passes at their precision):
    /// the recipe over the page under the dialog with the scrim on it, for the board's page (Edge's) and the App's own
    /// (the dashboard proof). Each is set against the dialog as drawn (Edge's, the App's), away from the edge's glow: how
    /// near each renderer's dialog comes to the recipe over its own page, apart from how near the two pages are.
    /// </summary>
    [Fact]
    public void The_dialogs_glass_against_the_recipe_over_each_page()
    {
        if (Proof is not { } dir || !File.Exists(Path.Combine(dir, "app", "dialog-clear-Dark.png"))) return;
        var lines = UiHarness.OnUi(() =>
        {
            var box = new Int32Rect(490, 328, 460, 244);
            var inner = new Int32Rect(20, 20, box.Width - 40, box.Height - 40);
            byte[] Pixels(string file)
            {
                var bitmap = new FormatConvertedBitmap(LiquidGlassProofTests.Load(Path.Combine(dir, file)), PixelFormats.Pbgra32, null, 0);
                var pixels = new byte[box.Width * box.Height * 4];
                bitmap.CopyPixels(box, pixels, box.Width * 4, 0);
                return pixels;
            }
            byte[] Expected(string page)
            {
                var pixels = Pixels(page);
                for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)Math.Round(pixels[i] * 0.6);   // the dark scrim, black at 40 %
                for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
                return GlassRecipeCpu.Draw(pixels, box.Width, box.Height, 1, LiquidGlassRecipe.Brightness, LiquidGlassRecipe.BlurDeviation, LiquidGlassRecipe.Scale);
            }
            string Compare(string name, byte[] a, byte[] b)
            {
                var errors = new List<int>();
                for (var y = inner.Y; y < inner.Y + inner.Height; y++)
                {
                    for (var x = inner.X; x < inner.X + inner.Width; x++)
                    {
                        for (var c = 0; c < 3; c++) errors.Add(Math.Abs(a[(y * box.Width + x) * 4 + c] - b[(y * box.Width + x) * 4 + c]));
                    }
                }
                return FormattableString.Invariant($"{name}: mean {errors.Average():0.00}, within 8 {errors.Count(e => e <= 8) / (double)errors.Count:P1}");
            }
            var edge = Pixels(Path.Combine("ref", "Dialog.png"));
            var app = Pixels(Path.Combine("app", "dialog-clear-Dark.png"));
            var fromEdgePage = Expected(Path.Combine("ref", "Main.png"));
            var fromAppPage = Expected(Path.Combine("app", "dashboard-Dark.png"));
            void Save(byte[] pixels, string name)
                => LiquidGlassProofTests.Write(BitmapSource.Create(box.Width, box.Height, 96, 96, PixelFormats.Pbgra32, null, pixels, box.Width * 4), Path.Combine(dir, "app", name));
            Save(fromEdgePage, "dialog-recipe-edge-page.png");
            Save(fromAppPage, "dialog-recipe-app-page.png");
            return new[]
            {
                Compare("Edge's dialog against the recipe over Edge's page", edge, fromEdgePage),
                Compare("the App's dialog against the recipe over the App's page", app, fromAppPage),
                Compare("the recipe over the two pages", fromEdgePage, fromAppPage),
                Compare("the two dialogs", edge, app),
            };
        });
        File.WriteAllLines(Path.Combine(dir, "app", "dialog-recipe.txt"), lines);
    }
}
