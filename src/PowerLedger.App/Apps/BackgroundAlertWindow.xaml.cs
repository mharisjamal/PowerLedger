using System.Windows;
using System.Windows.Input;

namespace PowerLedger.App;

/// <summary>A background alert's window (Plan AG): opened from its notification, closing once answered; Esc closes it
/// and changes nothing.</summary>
public partial class BackgroundAlertWindow : Window
{
    /// <summary>Room left above and below the window on a screen too short for all of it.</summary>
    private const double ScreenMargin = 24;

    internal BackgroundAlertWindow(BackgroundAlertViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        model.Closed += Close;
        MaxHeight = Math.Max(240, SystemParameters.WorkArea.Height - 2 * ScreenMargin);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
    }
}
