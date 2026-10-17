using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.Time.Testing;
using PowerLedger.App.Aero;
using Shouldly;

namespace PowerLedger.App.Tests;

/// <summary>
/// Aero look design §5: the glass watts overlay over <see cref="NowViewModel.Live"/>, drawn in both themes over a dark
/// and a bright desktop, with and without its sparkline, and with no reading; and its menu, each choice saved through
/// <see cref="SettingsViewModel.Overlay"/>. PNGs go to <c>%TEMP%\powerledger-renders\aero-overlay-*</c>. Where it sits on
/// the real displays is <see cref="OverlayPlacementTests"/>' and the on-screen check's.
/// </summary>
[Trait("Category", "UI")]
[Collection(AeroMotionScope.Name)]   // the overlay's GlassMaterial sets AeroMotion's override, one for the process
public class OverlayWindowTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    private static SettingsViewModel Settings(FakeUiSettings ui) => new(
        new FakeLink(), new FakeMachineHistory(), ui, UiThreads.Inline, new FakeTimeProvider(MidnightFixtures.Now), TimeZoneInfo.Utc, English, "USD");

    /// <summary>A Now screen that has had no reading.</summary>
    private static NowViewModel Waiting() => new(
        new FakeLink(), new FakeHistory(), UiThreads.Inline, new FakeTimeProvider(MidnightFixtures.Now), TimeZoneInfo.Utc, English, 0.4, () => { });

    private static OverlayWindow Overlay(NowViewModel now, SettingsViewModel settings, Theme theme, OverlaySettings shown)
    {
        var window = AeroHost.Dressed(new OverlayWindow(now, settings) { Placing = false, Left = -20000, Top = 0 }, theme);
        window.Apply(shown);
        window.ShowOverlay();
        UiHarness.Pump(TimeSpan.FromMilliseconds(700));   // the pill's entrance is over
        window.UpdateLayout();
        return window;
    }

    [Theory]
    [InlineData("Dark", "reading", true)]
    [InlineData("Dark", "reading", false)]
    [InlineData("Dark", "none", true)]
    [InlineData("Light", "reading", true)]
    [InlineData("Light", "reading", false)]
    [InlineData("Light", "none", true)]
    public void It_draws_the_watts_the_sparkline_or_no_reading(string themeName, string reading, bool sparkline)
        => UiHarness.OnUi(() =>
        {
            var theme = Enum.Parse<Theme>(themeName);
            var now = reading == "reading" ? MidnightFixtures.NowScreen() : Waiting();
            var window = Overlay(now, Settings(new FakeUiSettings()), theme, OverlaySettings.Default with { Enabled = true, Sparkline = sparkline });
            try
            {
                var number = UiHarness.Find<RollingNumber>(window)!;
                UiHarness.Find<PulseDot>(window)!.Breathes.ShouldBeFalse("the live dot is still: a breathing ring would redraw the overlay all the time");
                var spark = UiHarness.Find<Aero.Sparkline>(window)!;
                var none = UiHarness.Find<TextBlock>(window, t => t.Text == "No reading")!;
                if (reading == "reading")
                {
                    number.Text.ShouldBe(Math.Round(now.Live.Watts).ToString("0", CultureInfo.InvariantCulture));
                    window.Reading.ShouldBe($"{number.Text} watts now");
                    none.Visibility.ShouldBe(Visibility.Collapsed);
                    spark.Samples!.Count.ShouldBeGreaterThan(30, "a minute of readings, of which the sparkline draws the last 30 s");
                }
                else
                {
                    window.Reading.ShouldBe("No reading");
                    none.Visibility.ShouldBe(Visibility.Visible);
                    number.Visibility.ShouldBe(Visibility.Collapsed);
                }
                spark.Visibility.ShouldBe(sparkline ? Visibility.Visible : Visibility.Collapsed);
                var room = (FrameworkElement)window.Content;
                room.ActualWidth.ShouldBeGreaterThan(80);
                room.ActualHeight.ShouldBe(58, 0.5, "the kit's watts pill, 58 high");
                window.ActualHeight.ShouldBe(60, 1, "a pixel of room each side for the edge, no more: nothing is painted outside the capsule (to the device pixel: 58 at 125 % is 72.5 px, laid on 72)");

                Directory.CreateDirectory(UiHarness.Folder);
                foreach (var (desk, backdrop) in new[] { ("dark", Colors.Black), ("bright", Color.FromRgb(0xE8, 0xEC, 0xF2)) })
                {
                    window.Background = new SolidColorBrush(backdrop);
                    window.UpdateLayout();
                    var name = $"aero-overlay-{themeName.ToLowerInvariant()}-{reading}-{(sparkline ? "spark" : "plain")}-{desk}.png";
                    UiHarness.Render(window, (int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), name);
                    File.Exists(Path.Combine(UiHarness.Folder, name)).ShouldBeTrue();
                }
            }
            finally
            {
                window.Close();
            }
        });

    /// <summary>Plan AG: under the watts, the app or two busiest right now, by the service's last look, each with its watts,
    /// in the kit's 58 high pill and no wider than the watts make it; a long name ends in an ellipsis, and with nothing busy
    /// the line goes. A screen reader hears them after the watts.</summary>
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Under_the_watts_it_names_the_app_or_two_busiest_right_now(string themeName)
        => UiHarness.OnUi(() =>
        {
            var theme = Enum.Parse<Theme>(themeName);
            var link = new FakeLink();
            var now = new NowViewModel(link, new FakeHistory(), UiThreads.Inline, new FakeTimeProvider(MidnightFixtures.Now), TimeZoneInfo.Utc, English, 0.4, () => { }, viewer: 7);
            link.Connect(true);
            link.Push(Frames.At(MidnightFixtures.Now.AddSeconds(-1), totalW: 48.2));
            var window = Overlay(now, Settings(new FakeUiSettings()), theme, OverlaySettings.Default with { Enabled = true });
            try
            {
                var line = UiHarness.Find<TextBlock>(window, t => t.Name == "TopApps")!;
                line.IsVisible.ShouldBeFalse("no look yet");
                var room = (FrameworkElement)window.Content;
                var bare = room.ActualWidth;

                link.Push(Frames.At(MidnightFixtures.Now, totalW: 48.2) with
                {
                    Apps =
                    [
                        new PowerLedger.Contracts.LiveApp(@"c:\program files\google\chrome\application\chrome.exe", "Google Chrome", null, 12.4, true, 7),
                        new PowerLedger.Contracts.LiveApp("pkg:MSTeams_8wekyb3d8bbwe", "Microsoft Teams", null, 3.6, false, 7),
                        new PowerLedger.Contracts.LiveApp(@"c:\tools\quiet.exe", "Quiet", null, 0.3, false, 7),
                    ],
                });
                UiHarness.Pump(TimeSpan.FromMilliseconds(400));
                window.UpdateLayout();
                line.IsVisible.ShouldBeTrue();
                line.Text.ShouldBe("Google Chrome 12 W", "two names this long don't fit beside each other: the busiest alone");
                window.Reading.ShouldBe("48 watts now; Google Chrome 12 watts, Microsoft Teams 4 watts");
                room.ActualHeight.ShouldBe(58, 0.5, "the kit's watts pill, 58 high, with the line under the watts");
                room.ActualWidth.ShouldBe(bare, 0.5, "the line takes the width the watts make and no more");
                AeroPages.Written(line).ShouldBeLessThanOrEqualTo(line.ActualWidth + 0.5);
                Directory.CreateDirectory(UiHarness.Folder);
                window.Background = new SolidColorBrush(theme == Theme.Dark ? Colors.Black : Color.FromRgb(0xE8, 0xEC, 0xF2));
                window.UpdateLayout();
                UiHarness.Render(window, (int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), $"aero-overlay-{themeName.ToLowerInvariant()}-apps.png");

                link.Push(Frames.At(MidnightFixtures.Now.AddSeconds(4), totalW: 48.2) with
                {
                    Apps = [new PowerLedger.Contracts.LiveApp("code", "Code", null, 12.4, true, 7), new PowerLedger.Contracts.LiveApp("teams", "Teams", null, 3.6, false, 0)],
                });
                UiHarness.Pump(TimeSpan.FromMilliseconds(100));
                window.UpdateLayout();
                line.Text.ShouldBe("Code 12 W · Teams 4 W", "two short names fit");
                room.ActualWidth.ShouldBe(bare, 0.5);

                var longName = new string('x', 30) + " Helper for something";
                link.Push(Frames.At(MidnightFixtures.Now.AddSeconds(4.5), totalW: 48.2) with { Apps = [new PowerLedger.Contracts.LiveApp("long", longName, null, 20, false, 7)] });
                UiHarness.Pump(TimeSpan.FromMilliseconds(100));
                window.UpdateLayout();
                line.Text.ShouldBe(longName + " 20 W");
                line.TextTrimming.ShouldBe(TextTrimming.CharacterEllipsis);
                AeroPages.Written(line).ShouldBeGreaterThan(line.ActualWidth, "one name too long for the row ends in an ellipsis");
                room.ActualWidth.ShouldBe(bare, 0.5);

                link.Push(Frames.At(MidnightFixtures.Now.AddSeconds(5), totalW: 9.8) with { Apps = [] });
                UiHarness.Pump(TimeSpan.FromMilliseconds(100));
                line.IsVisible.ShouldBeFalse("nothing busy");
                window.Reading.ShouldBe("10 watts now");
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void Each_reading_rolls_the_number_to_the_new_watts()
        => UiHarness.OnUi(() =>
        {
            var link = new FakeLink();
            var now = new NowViewModel(link, new FakeHistory(), UiThreads.Inline, new FakeTimeProvider(MidnightFixtures.Now), TimeZoneInfo.Utc, English, 0.4, () => { });
            link.Connect(true);
            var window = Overlay(now, Settings(new FakeUiSettings()), Theme.Dark, OverlaySettings.Default with { Enabled = true });
            try
            {
                window.Reading.ShouldBe("No reading");

                link.Push(Frames.At(MidnightFixtures.Now, totalW: 212.4));

                UiHarness.Find<RollingNumber>(window)!.Text.ShouldBe("212");
                window.Reading.ShouldBe("212 watts now");
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void Its_menu_saves_each_choice_through_settings()
        => UiHarness.OnUi(() =>
        {
            var ui = new FakeUiSettings { Current = UiPreferences.Default with { Overlay = OverlaySettings.Default with { Enabled = true } } };
            var settings = Settings(ui);
            var window = Overlay(MidnightFixtures.NowScreen(), settings, Theme.Dark, settings.Overlay);
            try
            {
                void Choose(string header)
                {
                    var item = window.OpenMenu().Items.OfType<MenuItem>().Single(i => (string)i.Header == header);
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    window.Apply(settings.Overlay);   // as the host does on the change
                }

                window.OpenMenu().Items.OfType<MenuItem>().Where(i => i.IsChecked).Select(i => (string)i.Header)
                    .ShouldBe(["Top right", "100%", "Show the last 30 seconds"]);

                Choose("Bottom left");
                settings.Overlay.Position.ShouldBe(OverlayPosition.BottomLeft);
                Choose("Free (drag it anywhere)");
                settings.Overlay.Position.ShouldBe(OverlayPosition.Free);
                Choose("70%");
                settings.Overlay.Opacity.ShouldBe(0.7);
                Choose("Show the last 30 seconds");
                settings.Overlay.Sparkline.ShouldBeFalse();
                UiHarness.Find<Aero.Sparkline>(window)!.Visibility.ShouldBe(Visibility.Collapsed);
                Choose("Close overlay");
                settings.Overlay.Enabled.ShouldBeFalse();

                ui.Changes.ShouldBe(["overlay on BottomLeft", "overlay on Free", "overlay on Free", "overlay on Free", "overlay off Free"]);
                window.OpenMenu().Items.OfType<MenuItem>().Where(i => i.IsChecked).Select(i => (string)i.Header)
                    .ShouldBe(["Free (drag it anywhere)", "70%"]);
            }
            finally
            {
                window.Close();
            }
        });

    /// <summary>Aero look design §3: the pill takes the glass as Settings has it, live, as the main window does.</summary>
    [Fact]
    public void It_takes_the_accent_chosen_in_settings_at_once()
        => UiHarness.OnUi(() =>
        {
            var app = Application.Current.Resources.MergedDictionaries;
            var before = app.Count;
            using var theme = new ThemeManager(Application.Current, ThemeChoice.Dark);
            if (app.Count == before + 1) app.RemoveAt(0);   // the palette goes on the window drawn (review 11)
            var settings = Settings(new FakeUiSettings());
            var window = AeroHost.Dressed(new OverlayWindow(MidnightFixtures.NowScreen(), settings, theme) { Placing = false, Left = -20000, Top = 0 }, Theme.Dark);
            try
            {
                window.Apply(OverlaySettings.Default with { Enabled = true });
                window.ShowOverlay();
                Color Dot() => ((SolidColorBrush)MidnightHost.AllOf<System.Windows.Shapes.Ellipse>(window).First().Fill).Color;
                Dot().ShouldBe((Color)window.FindResource("A.C.Accent.Lime"));

                settings.GlassSection.Accent = GlassAccent.Rose;
                UiHarness.Pump(TimeSpan.FromMilliseconds(100));   // the material repaints at background priority

                Dot().ShouldBe((Color)window.FindResource("A.C.Accent.Rose"));
            }
            finally
            {
                window.Close();
            }
        });

    /// <summary>The overlay is a tool window: never in the taskbar or Alt Tab.</summary>
    [Fact]
    public void It_stays_out_of_the_taskbar_and_alt_tab()
        => UiHarness.OnUi(() =>
        {
            var window = Overlay(Waiting(), Settings(new FakeUiSettings()), Theme.Dark, OverlaySettings.Default with { Enabled = true });
            try
            {
                window.ShowInTaskbar.ShouldBeFalse();
                window.Topmost.ShouldBeTrue();
                OverlayWindowProbe.IsToolWindow(window).ShouldBeTrue();
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void Closed_it_fades_and_goes()
        => UiHarness.OnUi(() =>
        {
            var window = Overlay(Waiting(), Settings(new FakeUiSettings()), Theme.Dark, OverlaySettings.Default with { Enabled = true });
            var closed = false;
            window.Closed += (_, _) => closed = true;

            window.CloseOverlay();
            UiHarness.Pump(TimeSpan.FromMilliseconds(500));

            closed.ShouldBeTrue();
        });

    /// <summary>The displays Windows lists here: at least one, one of them the main one, each with a work area inside it.</summary>
    [Fact]
    public void Windows_lists_the_displays_with_their_scales()
    {
        var displays = OverlayNative.Displays();

        displays.ShouldNotBeEmpty();
        displays.Count(d => d.Primary).ShouldBe(1);
        displays.ShouldAllBe(d => d.Scale >= 1 && d.Bounds.Contains(d.WorkArea));
    }

    private static class OverlayWindowProbe
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

        public static bool IsToolWindow(Window window)
            => ((long)GetWindowLongPtr(new System.Windows.Interop.WindowInteropHelper(window).Handle, -20) & 0x80) != 0;
    }
}
