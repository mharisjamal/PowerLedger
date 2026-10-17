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
                LiquidGlassSources.Override = source => LiquidGlassProofTests.Behind(ground, source, 1440, 900);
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
}
