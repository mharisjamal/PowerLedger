using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shouldly;
using static PowerLedger.App.Tests.UiHarness;

namespace PowerLedger.App.Tests;

/// <summary>
/// Plan AG: the background alerts' switch in each look's Settings, with the apps told not to and the way back, and the
/// window a background alert opens, in each look's palette and both themes; drawn to
/// %TEMP%\powerledger-renders\*-alerts-*.png, each checked for what it must show and for words cut off.
/// </summary>
[Trait("Category", "UI")]
public class BackgroundAlertRenderingTests
{
    public static TheoryData<string, string> Looks => new()
    {
        { "Aero", "Dark" }, { "Aero", "Light" }, { "Midnight", "Dark" }, { "Midnight", "Light" }, { "Classic", "Dark" }, { "Classic", "Light" },
    };

    private static FakeUiSettings Ui(Look look) => new()
    {
        Current = UiPreferences.Default with { Look = look, LookIntroduced = true, AeroApproved = true },
    };

    [Theory]
    [MemberData(nameof(Looks))]
    public void Settings_switches_the_alerts_and_lists_the_apps_told_not_to_with_a_way_back(string lookName, string themeName)
    {
        var (look, theme) = (Enum.Parse<Look>(lookName), Enum.Parse<Theme>(themeName));
        OnUi(() =>
        {
            var ui = Ui(look);
            var settings = MidnightFixtures.SettingsScreen(ui);
            settings.Show();
            FrameworkElement view = look switch
            {
                Look.Aero => new Aero.SettingsView { DataContext = settings },
                Look.Midnight => new Midnight.SettingsView { DataContext = settings },
                _ => new SettingsView { DataContext = settings },
            };
            var window = Host(view, look, theme);
            try
            {
                var alerts = (ToggleButton)view.FindName("AlertsSwitch");
                alerts.IsChecked.ShouldBe(false);
                ((FrameworkElement)view.FindName("QuietApps")).IsVisible.ShouldBeFalse();
                alerts.IsChecked = true;
                ui.Current.BackgroundAlerts.ShouldBeTrue();

                ui.QuietApp("pkg:MSTeams_8wekyb3d8bbwe", "Microsoft Teams");
                ui.QuietApp(@"c:\program files (x86)\steam\steam.exe", "Steam");
                settings.RefreshQuietApps();
                Pump(TimeSpan.FromMilliseconds(100));
                var quiet = (TextBlock)view.FindName("QuietApps");
                (quiet.IsVisible, quiet.Text).ShouldBe((true, "Not for Microsoft Teams and Steam"));
                var again = Find<Button>(view, b => Equals(b.Content, "Tell me about them again")).ShouldNotBeNull();
                again.IsVisible.ShouldBeTrue();
                foreach (var text in new[] { quiet, Find<TextBlock>(view, t => t.Text == "Tell me when an app uses power in the background")! })
                {
                    AeroPages.Written(text).ShouldBeLessThanOrEqualTo(text.ActualWidth + 1, $"\"{text.Text}\" cut off");
                }
                RenderRegion(window, AeroPages.Ancestor<StackPanel>(alerts)!, (FrameworkElement)VisualTreeHelper.GetParent(quiet), $"{look.ToString().ToLowerInvariant()}-settings-alerts-{theme}.png");

                again.Command.Execute(null);
                ui.Current.QuietApps.ShouldBeEmpty();
                Pump(TimeSpan.FromMilliseconds(100));
                quiet.IsVisible.ShouldBeFalse();
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [MemberData(nameof(Looks))]
    public void A_background_alerts_window_says_what_the_app_did_and_offers_its_two_answers(string lookName, string themeName)
    {
        var (look, theme) = (Enum.Parse<Look>(lookName), Enum.Parse<Theme>(themeName));
        OnUi(() =>
        {
            UseTheme(theme);
            var model = new BackgroundAlertViewModel(new BackgroundAlert("pkg:MSTeams_8wekyb3d8bbwe", "Microsoft Teams", null, 15), new FakeUiSettings(), () => { });
            var window = new BackgroundAlertWindow(model)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowInTaskbar = false, ShowActivated = false,
            };
            if (look != Look.Classic) window.Resources.MergedDictionaries.Add(ThemeManager.Palette(look, theme));
            window.Show();
            try
            {
                Pump(TimeSpan.FromMilliseconds(300));
                Find<TextBlock>(window, t => t.Text == "Microsoft Teams is using power in the background").ShouldNotBeNull();
                Find<TextBlock>(window, t => t.Text.StartsWith("It has drawn over 10 W", StringComparison.Ordinal)).ShouldNotBeNull();
                var content = (FrameworkElement)window.Content;
                foreach (var label in new[] { "Not for this app", "See apps" })
                {
                    var button = Find<Button>(window, b => Equals(b.Content, label)).ShouldNotBeNull(label);
                    button.TranslatePoint(new Point(0, button.ActualHeight), content).Y.ShouldBeLessThanOrEqualTo(content.ActualHeight, label);
                    var words = Find<TextBlock>(button)!;
                    AeroPages.Written(words).ShouldBeLessThanOrEqualTo(words.ActualWidth + 1, $"{label} cut off");
                }
                Render(window, (int)window.ActualWidth, (int)window.ActualHeight, $"{look.ToString().ToLowerInvariant()}-alerts-window-{theme}.png");
                new FileInfo(Path.Combine(Folder, $"{look.ToString().ToLowerInvariant()}-alerts-window-{theme}.png")).Length.ShouldBeGreaterThan(3_000);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>A Settings page in <paramref name="look"/>'s palette and styles, on its ground, tall enough for every row.</summary>
    private static Window Host(FrameworkElement view, Look look, Theme theme)
    {
        if (look == Look.Classic) UseTheme(theme);
        var window = new Window
        {
            Content = view, Width = 1100, Height = 3400, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0,
        };
        if (look == Look.Aero) AeroHost.Dressed(window, theme);
        else if (look == Look.Midnight) MidnightHost.Dressed(window, theme);
        window.SetResourceReference(Control.BackgroundProperty, look switch { Look.Aero => "Brush.Ground", Look.Midnight => "M.Ground", _ => "Brush.Panel" });
        window.Show();
        Pump(TimeSpan.FromMilliseconds(500));
        window.UpdateLayout();
        return window;
    }

    /// <summary>From <paramref name="first"/>'s top to <paramref name="last"/>'s bottom, the window's width, drawn as the
    /// window shows it, with a little room above and below.</summary>
    private static void RenderRegion(Window window, FrameworkElement first, FrameworkElement last, string name)
    {
        var root = (FrameworkElement)window.Content;
        // The two and what lies between them into view together: the page is taller than the window a screen allows.
        var span = last.TranslatePoint(new Point(0, last.ActualHeight), first).Y;
        first.BringIntoView(new Rect(0, 0, first.ActualWidth, span));
        Pump(TimeSpan.FromMilliseconds(100));
        window.UpdateLayout();
        var (width, height) = ((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight));
        var top = Math.Max(0, (int)Math.Floor(first.TranslatePoint(new Point(0, 0), window).Y) - 12);
        var bottom = Math.Min(height, (int)Math.Ceiling(last.TranslatePoint(new Point(0, last.ActualHeight), window).Y) + 12);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var ground = new DrawingVisual();
        using (var context = ground.RenderOpen()) context.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
        bitmap.Render(ground);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(new CroppedBitmap(bitmap, new Int32Rect(0, top, width, bottom - top))));
        Directory.CreateDirectory(Folder);
        using (var file = File.Create(Path.Combine(Folder, name))) png.Save(file);
        new FileInfo(Path.Combine(Folder, name)).Length.ShouldBeGreaterThan(3_000, name);
    }
}
