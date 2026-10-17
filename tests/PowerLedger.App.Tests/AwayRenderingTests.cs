using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.Time.Testing;
using PowerLedger.App.Aero;
using Shouldly;
using static PowerLedger.App.Tests.UiHarness;

namespace PowerLedger.App.Tests;

/// <summary>
/// Plan AG: the "While you were away" card on Aero's Insights, Midnight's Dashboard and Classic's Now, in both themes, with
/// the apps that kept the PC busy and in its empty states; drawn to %TEMP%\powerledger-renders\*-away-*.png, each checked
/// for what it must show and, on Aero's page, for text cut off.
/// </summary>
[Trait("Category", "UI")]
public class AwayRenderingTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    private static AwayViewModel Away(Core.AwayTime? away)
    {
        var model = new AwayViewModel(new FakeAwayHistory { Answer = away }, UiThreads.Inline, new FakeTimeProvider(AwayViewModelTests.Now), TimeZoneInfo.Utc, English);
        model.Show();
        return model;
    }

    public static TheoryData<string, int> AeroSizes => new() { { "Dark", 1100 }, { "Light", 1100 }, { "Dark", 640 }, { "Light", 640 } };

    [Theory]
    [MemberData(nameof(AeroSizes))]
    public void Aeros_insights_lists_the_apps_that_kept_the_pc_busy_while_nobody_was_there(string look, int width)
    {
        var theme = Enum.Parse<Theme>(look);
        OnUi(() =>
        {
            var model = new InsightsViewModel(new FakeInsights(), UiThreads.Inline, new FakeTimeProvider(AwayViewModelTests.Now), TimeZoneInfo.Utc, English,
                Away(AwayViewModelTests.Night()));
            model.Refresh();
            var (window, view) = AeroPage(model, theme, width);
            try
            {
                Icons(view);
                var panel = (FrameworkElement)view.FindName("AwayPanel");
                panel.IsVisible.ShouldBeTrue();
                ((TextBlock)view.FindName("AwayWhen")).Text.ShouldBe("Yesterday, 23:10 to today, 07:05");
                ((FrameworkElement)view.FindName("AwayEmpty")).IsVisible.ShouldBeFalse();
                var rows = (ItemsControl)view.FindName("AwayRows");
                rows.Items.Count.ShouldBe(3);
                var first = (FrameworkElement)rows.ItemContainerGenerator.ContainerFromIndex(0);
                Find<TextBlock>(first, t => t.Text == "Kept your PC busy for 2 h 10 m").ShouldNotBeNull();
                Find<TextBlock>(first, t => t.Text == "40 Wh").ShouldNotBeNull();
                AutomationProperties.GetName(Find<Border>(first)!).ShouldBe("Microsoft Teams kept your PC busy for 2 hours 10 minutes, 40 watt-hours");
                NothingCut(view, $"{theme} {width}");
                Render(window, $"aero-insights-away-{theme}-{width}.png");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Aeros_card_says_why_it_has_no_apps(string look)
    {
        var theme = Enum.Parse<Theme>(look);
        OnUi(() =>
        {
            var model = new InsightsViewModel(new FakeInsights(), UiThreads.Inline, new FakeTimeProvider(AwayViewModelTests.Now), TimeZoneInfo.Utc, English, Away(null));
            model.Refresh();
            var (window, view) = AeroPage(model, theme, 1100);
            try
            {
                var empty = (TextBlock)view.FindName("AwayEmpty");
                (empty.IsVisible, empty.Text).ShouldBe((true, "Nothing yet. After a time away, the apps that kept your PC busy show here."));
                ((ItemsControl)view.FindName("AwayRows")).Items.Count.ShouldBe(0);
                NothingCut(view, theme.ToString());
                Render(window, $"aero-insights-away-none-{theme}.png");
            }
            finally
            {
                window.Close();
            }

            // A page with no card to show has none.
            var bare = new InsightsViewModel(new FakeInsights(), UiThreads.Inline, new FakeTimeProvider(AwayViewModelTests.Now), TimeZoneInfo.Utc, English);
            var (other, page) = AeroPage(bare, theme, 1100);
            try
            {
                ((FrameworkElement)page.FindName("AwayPanel")).Visibility.ShouldBe(Visibility.Collapsed);
            }
            finally
            {
                other.Close();
            }
        });
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Midnights_dashboard_lists_them_in_a_card_under_where_the_power_went(string look)
    {
        var theme = Enum.Parse<Theme>(look);
        OnUi(() =>
        {
            var model = MidnightFixtures.DashboardScreen(MidnightFixtures.NowScreen(Away(AwayViewModelTests.Night())));
            model.Show();
            var view = new DashboardView { DataContext = model, Width = 1010 };
            var window = Host(view, w => MidnightHost.Dressed(w, theme), "M.Ground");
            try
            {
                Icons(view);
                var card = (FrameworkElement)view.FindName("AwayCard");
                card.IsVisible.ShouldBeTrue();
                ((TextBlock)view.FindName("AwayWhen")).Text.ShouldBe("Yesterday, 23:10 to today, 07:05");
                var rows = (ItemsControl)view.FindName("AwayRows");
                rows.Items.Count.ShouldBe(3);
                Find<TextBlock>(rows, t => t.Text == "Kept your PC busy for 20 m").ShouldNotBeNull();
                Render(card, $"midnight-dashboard-away-{theme}.png");
            }
            finally
            {
                window.Close();
            }

            var bare = MidnightFixtures.DashboardScreen(MidnightFixtures.NowScreen());
            var plain = new DashboardView { DataContext = bare, Width = 1010 };
            var other = Host(plain, w => MidnightHost.Dressed(w, theme), "M.Ground");
            try
            {
                ((FrameworkElement)plain.FindName("AwayCard")).Visibility.ShouldBe(Visibility.Collapsed);
            }
            finally
            {
                other.Close();
            }
        });
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Classics_now_lists_them_as_a_ledger_of_their_own(string look)
    {
        var theme = Enum.Parse<Theme>(look);
        OnUi(() =>
        {
            UseTheme(theme);
            var view = new NowView { DataContext = MidnightFixtures.NowScreen(Away(AwayViewModelTests.Night())), Width = 900 };
            var window = Host(view, w => w, "Brush.Panel");
            try
            {
                Icons(view);
                var away = (FrameworkElement)view.FindName("Away");
                away.IsVisible.ShouldBeTrue();
                ((TextBlock)view.FindName("AwayWhen")).Text.ShouldBe("YESTERDAY, 23:10 TO TODAY, 07:05");
                ((ItemsControl)view.FindName("AwayRows")).Items.Count.ShouldBe(3);
                Find<TextBlock>(away, t => t.Text == "Google Chrome").ShouldNotBeNull();
                Render(away, $"classic-now-away-{theme}.png");
            }
            finally
            {
                window.Close();
            }

            var empty = new NowView { DataContext = MidnightFixtures.NowScreen(Away(AwayViewModelTests.Night() with { Apps = [] })), Width = 900 };
            var other = Host(empty, w => w, "Brush.Panel");
            try
            {
                var text = (TextBlock)empty.FindName("AwayEmpty");
                (text.IsVisible, text.Text).ShouldBe((true, "Nothing kept your PC busy while you were away."));
                Render((FrameworkElement)empty.FindName("Away"), $"classic-now-away-nothing-{theme}.png");
            }
            finally
            {
                other.Close();
            }
        });
    }

    /// <summary>The icons of the programs that are on this PC, read before the render, as the Apps renders wait for them.</summary>
    private static void Icons(FrameworkElement view)
        => PumpUntil(() => MidnightHost.AllOf<AppIcon>(view).Where(i => i.Path is { } p && File.Exists(p)).All(i => i.Image is not null), TimeSpan.FromSeconds(10), "the icons");

    /// <summary>Aero's Insights page at <paramref name="width"/> on a window dressed in Aero's palette, over a backdrop.</summary>
    private static (Window Window, InsightsView View) AeroPage(InsightsViewModel model, Theme theme, int width)
    {
        var view = new InsightsView { DataContext = model, Width = width };
        var backdrop = new Border
        {
            Padding = new Thickness(24),
            Child = view,
            Background = theme == Theme.Dark
                ? new LinearGradientBrush(Color.FromRgb(0x23, 0x2A, 0x4A), Color.FromRgb(0x4A, 0x2E, 0x3A), 45)
                : new LinearGradientBrush(Color.FromRgb(0xC9, 0xD6, 0xF0), Color.FromRgb(0xF0, 0xD9, 0xC4), 45),
        };
        var window = AeroHost.Dressed(Plain(backdrop), theme);
        window.Show();
        Pump(TimeSpan.FromMilliseconds(300));
        backdrop.UpdateLayout();
        return (window, view);
    }

    /// <summary>A page on its look's ground, in a window <paramref name="dress"/> puts the look's palette on.</summary>
    private static Window Host(FrameworkElement view, Func<Window, Window> dress, string ground)
    {
        var host = new Border { Child = view };
        host.SetResourceReference(Border.BackgroundProperty, ground);
        var window = dress(Plain(host));
        window.Show();
        Pump(TimeSpan.FromMilliseconds(400));
        host.UpdateLayout();
        return window;
    }

    private static Window Plain(FrameworkElement content) => new()
    {
        Content = content, SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0,
        ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
    };

    private static void Render(Window window, string name)
    {
        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();
        UiHarness.Render(content, (int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), name);
        new FileInfo(Path.Combine(Folder, name)).Length.ShouldBeGreaterThan(5_000, name);
    }

    /// <summary>One part of a page, on its own ground as the page shows it, to <paramref name="name"/>: scrolled into view,
    /// the window's content drawn whole, and the part cut out of it.</summary>
    private static void Render(FrameworkElement part, string name)
    {
        part.BringIntoView();
        Pump(TimeSpan.FromMilliseconds(100));
        var root = (FrameworkElement)Window.GetWindow(part)!.Content;
        root.UpdateLayout();
        var (rootWidth, rootHeight) = ((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight));
        var at = part.TranslatePoint(new Point(-8, -8), root);   // with a little of the ground round it, so a glyph at its edge shows whole
        var (x, y) = (Math.Max(0, (int)Math.Floor(at.X)), Math.Max(0, (int)Math.Floor(at.Y)));
        var width = Math.Min((int)Math.Ceiling(part.ActualWidth) + 16, rootWidth - x);
        var height = Math.Min((int)Math.Ceiling(part.ActualHeight) + 16, rootHeight - y);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(rootWidth, rootHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(new System.Windows.Media.Imaging.CroppedBitmap(bitmap, new Int32Rect(x, y, width, height))));
        Directory.CreateDirectory(Folder);
        using (var file = File.Create(Path.Combine(Folder, name))) png.Save(file);
        new FileInfo(Path.Combine(Folder, name)).Length.ShouldBeGreaterThan(3_000, name);
    }

    /// <summary>No shown text is narrower than it needs to be unless it wraps or ends in an ellipsis by design.</summary>
    private static void NothingCut(FrameworkElement view, string where)
    {
        foreach (var text in MidnightHost.AllOf<TextBlock>(view).Where(t => t.IsVisible && t.TextWrapping == TextWrapping.NoWrap && t.TextTrimming == TextTrimming.None))
        {
            var natural = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight };
            System.Windows.Documents.Typography.SetNumeralAlignment(natural, System.Windows.Documents.Typography.GetNumeralAlignment(text));
            natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            text.ActualWidth.ShouldBeGreaterThanOrEqualTo(natural.DesiredSize.Width - 0.5, $"\"{text.Text}\" is cut off at {where}");
        }
    }
}
