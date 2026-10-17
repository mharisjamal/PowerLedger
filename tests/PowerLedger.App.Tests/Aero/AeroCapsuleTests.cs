using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PowerLedger.App.Aero;
using Shouldly;

namespace PowerLedger.App.Tests;

/// <summary>
/// Plan AG, Aero item 1: the top bar's right capsule is the mockup's at rest (Main: right 14, top 28, 236 by 50, the
/// Alerts, Overlay and Home buttons centred on it), and the window's own minimise, maximise and close are still in it:
/// they open at its left end when the pointer comes onto the capsule or the keyboard into it, the glass growing leftward
/// so nothing under the pointer moves, and fold away a moment after both have gone.
/// </summary>
[Trait("Category", "UI")]
[Collection(AeroMotionScope.Name)]
public class AeroCapsuleTests
{
    /// <summary>The Aero window at the board's 1440 by 900 client, reduced motion unless asked otherwise.</summary>
    private static void OnBoard(Action<AeroWindow> check, bool reduced = true)
        => UiHarness.OnUi(() =>
        {
            using var saver = new FakeSaver();
            var window = AeroHost.Window(AeroFixtures.Shell(saver));
            using var motion = AeroMotion.Force(reduced);
            window.Width = 1440;
            window.Height = 900;
            window.Show();
            try
            {
                UiHarness.Pump(TimeSpan.FromMilliseconds(400));
                LiquidGlassProofTests.ClientOf(window, 1440, 900);
                UiHarness.Pump(TimeSpan.FromMilliseconds(200));
                window.UpdateLayout();
                check(window);
            }
            finally
            {
                window.CloseForSwitch();
            }
        });

    private static Rect Box(FrameworkElement e, Visual root) => e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));

    private static FrameworkElement Named(AeroWindow window, string name) => (FrameworkElement)window.FindName(name);

    private static void Enter(UIElement element) => element.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });

    private static void Leave(UIElement element) => element.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });

    /// <summary>At rest the capsule is the mockup's box (x 1190, y 28, 236 by 50), its three buttons centred on it, and the
    /// window's buttons take no room in it.</summary>
    [Fact]
    public void At_rest_the_capsule_is_the_mockups_with_its_buttons_centred()
        => OnBoard(window =>
        {
            var capsule = Named(window, "TopGroup");
            var box = Box(capsule, window);
            // Within the 125 % display's rounding of the stage's 14 (the audit's +0.4 to +0.8).
            box.X.ShouldBe(1190, 1, "the mockup's right 14");
            box.Y.ShouldBe(28, 1);
            box.Width.ShouldBe(236, 0.5);
            box.Height.ShouldBe(50, 0.5);
            Named(window, "WindowButtons").ActualWidth.ShouldBe(0, 0.01, "folded away at rest");
            var tools = Box(Named(window, "Tools"), window);
            (tools.Left - box.Left).ShouldBe(box.Right - tools.Right, 1, "the mockup centres the capsule's buttons");
            window.WindowButtonsOpen.ShouldBeFalse();
        });

    /// <summary>The pointer on the capsule opens the window's buttons at its left end, in the mockup's button size (44 by
    /// 40) past a hairline: the capsule grows leftward and what was under the pointer stays where it was. Gone, they fold
    /// away once the pointer has been off it a moment, and the capsule is the mockup's again.</summary>
    [Fact]
    public void The_pointer_on_the_capsule_opens_the_window_buttons_at_its_left_end_and_nothing_else_moves()
        => OnBoard(window =>
        {
            var capsule = Named(window, "TopGroup");
            var household = Named(window, "HouseholdButton");
            var (capsuleBefore, homeBefore) = (Box(capsule, window), Box(household, window));
            Enter(capsule);
            UiHarness.Pump(TimeSpan.FromMilliseconds(100));
            window.UpdateLayout();
            window.WindowButtonsOpen.ShouldBeTrue();
            var buttons = MidnightHost.AllOf<Button>(Named(window, "WindowButtons")).ToList();
            buttons.Select(AutomationProperties.GetName).ShouldBe(["Minimize", "Maximize", "Close"]);
            buttons.ShouldAllBe(b => b.ActualWidth == 44 && b.ActualHeight == 40, "the mockup's capsule buttons");
            var open = Box(capsule, window);
            open.Right.ShouldBe(capsuleBefore.Right, 0.5, "it grows leftward");
            open.Width.ShouldBeGreaterThan(capsuleBefore.Width + 100);
            Box(household, window).ShouldBe(homeBefore, "nothing under the pointer moves");
            var close = Box(buttons[2], window);
            close.Right.ShouldBeLessThan(Box(Named(window, "BellPill"), window).Left, "the window's buttons before the bell");
            close.Left.ShouldBeGreaterThanOrEqualTo(open.Left, "inside the capsule");
            // Reduced motion keeps a short fade (AeroMotion.ReducedFade, 200 ms) where the width jumps: it ends lit.
            UiHarness.PumpUntil(() => Named(window, "WindowButtons").Opacity >= 0.999, TimeSpan.FromSeconds(10), "the window's buttons' fade");

            var left = System.Diagnostics.Stopwatch.StartNew();
            Leave(capsule);
            window.WindowButtonsOpen.ShouldBeTrue("not at once: the pointer may only be passing");
            UiHarness.PumpUntil(() => !window.WindowButtonsOpen, TimeSpan.FromSeconds(10), "the window's buttons folding away");
            left.Elapsed.ShouldBeGreaterThanOrEqualTo(AeroWindow.WindowButtonsLinger - TimeSpan.FromMilliseconds(20), "a moment after the pointer left");
            UiHarness.Pump(TimeSpan.FromMilliseconds(100));
            window.UpdateLayout();
            Named(window, "WindowButtons").ActualWidth.ShouldBe(0, 0.01);
            Box(capsule, window).ShouldBe(capsuleBefore, "the mockup's again");
        });

    /// <summary>The keyboard reaches the window's buttons in the order they are drawn, and opens them as it comes into
    /// the capsule; they stay open while it is in there, the pointer gone or not.</summary>
    [Fact]
    public void The_keyboard_opens_the_window_buttons_and_keeps_them_open_while_it_is_in_the_capsule()
        => OnBoard(window =>
        {
            var minimize = UiHarness.Find<Button>(window, b => AutomationProperties.GetName(b) == "Minimize")!;
            minimize.Focus().ShouldBeTrue("folded, still in the tab order");
            UiHarness.Pump(TimeSpan.FromMilliseconds(100));
            window.UpdateLayout();
            window.WindowButtonsOpen.ShouldBeTrue();
            Named(window, "WindowButtons").ActualWidth.ShouldBeGreaterThan(100);
            minimize.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            UiHarness.Pump(AeroWindow.WindowButtonsLinger * 2);
            window.WindowButtonsOpen.ShouldBeTrue("the keyboard is still on Maximize");
            UiHarness.Find<TextBox>(window, t => t.Name == "Search")!.Focus();
            UiHarness.PumpUntil(() => !window.WindowButtonsOpen, TimeSpan.FromSeconds(10), "the keyboard leaving the capsule folding them");
        });

    /// <summary>With motion on, the capsule opens on the spring and folds on the glide, never through a width below
    /// nothing; under reduced motion (the tests' default) the width is there at once and only the fade is left.</summary>
    [Fact]
    public void With_motion_the_capsule_springs_open_and_glides_shut()
        => OnBoard(window =>
        {
            var capsule = Named(window, "TopGroup");
            var buttons = Named(window, "WindowButtons");
            var widths = new List<double>();
            void Sample(object? sender, EventArgs e) => widths.Add(buttons.Width);
            System.Windows.Media.CompositionTarget.Rendering += Sample;
            try
            {
                Enter(capsule);
                buttons.HasAnimatedProperties.ShouldBeTrue("it moves, rather than jumping");
                buttons.Width.ShouldBeLessThan(AeroWindow.WindowButtonsWidth, "not there at once");
                UiHarness.Pump(TimeSpan.FromMilliseconds(AeroMotion.Capsule + 100));
                window.UpdateLayout();
                buttons.ActualWidth.ShouldBe(AeroWindow.WindowButtonsWidth, 0.5);
                Leave(capsule);
                UiHarness.PumpUntil(() => !window.WindowButtonsOpen, TimeSpan.FromSeconds(10), "the window's buttons folding away");
                UiHarness.Pump(TimeSpan.FromMilliseconds(AeroMotion.Capsule + 200));
                window.UpdateLayout();
                buttons.ActualWidth.ShouldBe(0, 0.01);
            }
            finally
            {
                System.Windows.Media.CompositionTarget.Rendering -= Sample;
            }
            widths.ShouldAllBe(w => w >= 0, "never a width below nothing");
        }, reduced: false);

    /// <summary>A narrow window's capsule keeps to its buttons, as before: the mockup's width is the wide layout's.</summary>
    [Fact]
    public void A_narrow_windows_capsule_is_only_as_wide_as_its_buttons()
        => UiHarness.OnUi(() =>
        {
            using var saver = new FakeSaver();
            var window = AeroHost.Window(AeroFixtures.Shell(saver));
            using var motion = AeroMotion.Force(true);
            window.Width = 900;
            window.Height = 700;
            window.Show();
            try
            {
                UiHarness.Pump(TimeSpan.FromMilliseconds(400));
                window.UpdateLayout();
                var capsule = Named(window, "TopGroup");
                var tools = Named(window, "Tools");
                capsule.ActualWidth.ShouldBe(tools.ActualWidth + 12, 0.5, "its padding and its buttons");
            }
            finally
            {
                window.CloseForSwitch();
            }
        });
}
