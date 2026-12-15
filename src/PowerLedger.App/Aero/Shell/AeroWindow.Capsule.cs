using System.Windows;
using System.Windows.Threading;
using PowerLedger.App.Aero;

namespace PowerLedger.App;

/// <summary>
/// The top bar's right capsule (Plan AG, Aero item 1). At rest it is the mockup's: 236 wide, the Alerts, Overlay and Home
/// buttons centred on it. The window's own minimise, maximise and close are in it too, at no width: the pointer coming onto
/// the capsule, or the keyboard into it, opens them at its left end past a hairline. The glass grows leftward on the
/// spring and the buttons are drawn where its edge uncovers them, so nothing already under the pointer moves; a moment
/// after the pointer and the keyboard have both gone they fold away on the glide. Under reduced motion the width is there
/// at once and only the fade is left. Folded, the buttons stay in the tab order and in the automation tree.
/// </summary>
internal partial class AeroWindow
{
    /// <summary>The mockup's capsule width, which the wide layout keeps at rest.</summary>
    internal const double CapsuleWidth = 236;

    /// <summary>The window's buttons open: three of the mockup's 44 wide buttons and the hairline after them (1 wide, 2
    /// either side).</summary>
    internal const double WindowButtonsWidth = (3 * 44) + 1 + (2 * 2);

    /// <summary>How long the window's buttons stay open after the pointer and the keyboard have left the capsule: long
    /// enough for a pointer only passing over the edge.</summary>
    internal static readonly TimeSpan WindowButtonsLinger = TimeSpan.FromMilliseconds(700);

    private DispatcherTimer? _fold;

    /// <summary>Whether the window's buttons are open (or opening) on the capsule.</summary>
    internal bool WindowButtonsOpen { get; private set; }

    /// <summary>Called once the window's parts exist.</summary>
    private void StartCapsule()
    {
        TopGroup.MouseEnter += (_, _) => OpenWindowButtons();
        TopGroup.MouseLeave += (_, _) => FoldSoon();
        TopGroup.IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if ((bool)e.NewValue) OpenWindowButtons();
            else FoldSoon();
        };
        Tools.SizeChanged += (_, _) => CentreTools();
    }

    /// <summary>The capsule's width at rest for the layout, the mockup's in the wide one, and its buttons centred on it.</summary>
    private void FitCapsule(bool narrow)
    {
        TopGroup.MinWidth = narrow ? 0 : CapsuleWidth;
        CentreTools();
    }

    /// <summary>
    /// The mockup centres its buttons on the capsule. They keep that place from its right edge whatever the window's buttons
    /// do, so the room the capsule has to spare at rest sits on both sides of them; opening, the window's buttons take the
    /// left side's first, then the glass grows.
    /// </summary>
    private void CentreTools()
    {
        var spare = Math.Max(0, (TopGroup.MinWidth - TopGroup.Padding.Left - TopGroup.Padding.Right - Tools.ActualWidth) / 2);
        if (Math.Abs(Tools.Margin.Right - spare) > 0.01) Tools.Margin = new Thickness(0, 0, spare, 0);
    }

    private void OpenWindowButtons()
    {
        _fold?.Stop();
        if (WindowButtonsOpen) return;
        WindowButtonsOpen = true;
        WindowButtonsRow.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        AeroMotion.Move(WindowButtons, WidthProperty, WindowButtonsRow.DesiredSize.Width, AeroMotion.Capsule, AeroMotion.Spring);
        AeroMotion.Fade(WindowButtons, OpacityProperty, 1, AeroMotion.Capsule, AeroMotion.Glide);
    }

    /// <summary>Folds the window's buttons away once the pointer and the keyboard have been off the capsule a moment.</summary>
    private void FoldSoon()
    {
        if (!WindowButtonsOpen) return;
        _fold ??= new DispatcherTimer(WindowButtonsLinger, DispatcherPriority.Background, (_, _) =>
        {
            _fold!.Stop();
            if (TopGroup.IsMouseOver || TopGroup.IsKeyboardFocusWithin) return;
            FoldWindowButtons();
        }, Dispatcher);
        _fold.Stop();
        _fold.Start();
    }

    private void FoldWindowButtons()
    {
        if (!WindowButtonsOpen) return;
        WindowButtonsOpen = false;
        // The glide, never the spring: it never takes the width below nothing.
        AeroMotion.Move(WindowButtons, WidthProperty, 0, AeroMotion.Capsule, AeroMotion.Glide);
        AeroMotion.Fade(WindowButtons, OpacityProperty, 0, AeroMotion.Capsule, AeroMotion.Glide);
    }
}
