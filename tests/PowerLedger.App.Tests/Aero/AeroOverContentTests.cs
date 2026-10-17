using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PowerLedger.App.Aero;
using Shouldly;

namespace PowerLedger.App.Tests;

/// <summary>
/// Plan AG, Aero item 3: glass that floats over the App's own content refracts that content, as the mockup's backdrop
/// filter refracts the page, not only what is behind the window. A dialog, a toast, the update dialog and a menu each lay
/// the window's content under their glass through the recipe (ContentGlass), lined up where they rest; a dialog's and a
/// toast's own glass is drawn over that content in WPF's order (OverContent).
/// </summary>
[Trait("Category", "UI")]
[Collection(AeroMotionScope.Name)]
public class AeroOverContentTests
{
    private static void OnWindow(Action<AeroWindow> test)
        => UiHarness.OnUi(() =>
        {
            using var saver = new FakeSaver();
            var window = AeroHost.Window(AeroFixtures.Shell(saver));
            using var reduced = AeroMotion.Force(true);
            window.Width = 1440;
            window.Height = 900;
            window.Show();
            try
            {
                UiHarness.Pump(TimeSpan.FromMilliseconds(400));
                test(window);
            }
            finally
            {
                window.OpenMenu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
                window.CloseForSwitch();
            }
        });

    private static Rect Viewbox(ContentGlass glass, string layer)
        => UiHarness.Find<System.Windows.Shapes.Rectangle>(glass, r => r.Fill is VisualBrush { Visual: FrameworkElement { Name: var n } } && n == layer)!.Fill is VisualBrush b
            ? b.Viewbox : Rect.Empty;

    /// <summary>A dialog lays the stage and the scrim under its glass, lined up with where it rests: the stage's brush
    /// reads the window's coordinates (a VisualBrush draws the stage with its margin), the box less the passes' margin.</summary>
    [Fact]
    public void A_dialog_lays_the_stage_and_the_scrim_under_its_glass_where_it_rests()
        => OnWindow(window =>
        {
            var modal = window.OpenModal(null, new Border { Height = 200 });
            UiHarness.Pump(TimeSpan.FromMilliseconds(400));
            window.UpdateLayout();
            var glass = UiHarness.Find<ContentGlass>(modal)!;
            glass.IsReady.ShouldBeTrue();
            glass.Layers.OfType<FrameworkElement>().Select(l => l.Name).ShouldBe(["Room", "Stage"]);
            var at = modal.TranslatePoint(new Point(0, 0), window);
            var stage = Viewbox(glass, "Stage");
            var margin = (stage.Width - modal.ActualWidth) / 2;
            margin.ShouldBeGreaterThan(0);
            stage.X.ShouldBe(at.X - margin, 0.01, "the window's coordinates, the stage's margin in its brush already");
            stage.Y.ShouldBe(at.Y - margin, 0.01);
            UiHarness.Find<System.Windows.Shapes.Rectangle>(glass, r => r.Fill is SolidColorBrush && r.Opacity == ((Border)window.FindName("Scrim")).Opacity)
                .ShouldNotBeNull("the scrim, its brush and fade the window's own");
            UiHarness.Find<LiquidGlassBackdrop>(modal)!.OverContent.ShouldBeTrue();
        });

    /// <summary>A toast floats over a dialog when one is open: the dialogs are under its glass too.</summary>
    [Fact]
    public void A_toast_lays_an_open_dialog_under_its_glass_too()
        => OnWindow(window =>
        {
            window.Toast("Saved");
            UiHarness.Pump(TimeSpan.FromMilliseconds(300));
            var toast = UiHarness.Find<GlassPanel>((DependencyObject)window.FindName("ToastHost"))!;
            var glass = UiHarness.Find<ContentGlass>(toast)!;
            glass.Layers.OfType<FrameworkElement>().Select(l => l.Name).ShouldBe(["Room", "Stage", "ModalHost"]);
            UiHarness.Find<LiquidGlassBackdrop>(toast)!.OverContent.ShouldBeTrue();
        });

    /// <summary>The update dialog, which blocks the page while an update is required, is frosted as any other.</summary>
    [Fact]
    public void The_update_dialog_lays_the_page_under_its_glass_as_any_other()
        => OnWindow(window =>
        {
            var modal = (GlassPanel)window.FindName("UpdateModal");
            var glass = UiHarness.Find<ContentGlass>(modal)!;
            glass.Layers.OfType<FrameworkElement>().Select(l => l.Name).ShouldBe(["Room", "Stage"]);
            UiHarness.Find<LiquidGlassBackdrop>(modal)!.OverContent.ShouldBeTrue();
        });

    /// <summary>A menu hangs over the window in a window of its own: its frost lays this window's whole content under its
    /// glass, lined up where the menu rests on the screen.</summary>
    [Fact]
    public void A_menu_lays_the_windows_content_under_its_glass_where_it_hangs()
        => OnWindow(window =>
        {
            var bell = UiHarness.Find<Button>(window, b => b.Name == "BellButton")!;
            bell.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, bell));
            UiHarness.Pump(TimeSpan.FromMilliseconds(400));
            var menu = window.OpenMenu!;
            var pane = (GlassPanel)menu.Template.FindName("PART_Glass", menu);
            var glass = UiHarness.Find<ContentGlass>(pane)!;
            glass.Layers.OfType<FrameworkElement>().Select(l => l.Name).ShouldBe(["Root"]);
            var root = (FrameworkElement)window.FindName("Root");
            var expected = root.PointFromScreen(pane.PointToScreen(new Point(0, 0)));
            var box = Viewbox(glass, "Root");
            var margin = (box.Width - pane.ActualWidth) / 2;
            box.X.ShouldBe(expected.X - margin, 0.6, "where the menu hangs over the window");
            box.Y.ShouldBe(expected.Y - margin, 0.6);
        });
}
