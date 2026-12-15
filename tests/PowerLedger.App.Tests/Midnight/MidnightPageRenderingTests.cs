using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.Time.Testing;
using PowerLedger.Contracts;
using PowerLedger.Core;
using PowerLedger.Storage;
using Shouldly;
using static PowerLedger.App.Tests.MidnightHost;
using static PowerLedger.App.Tests.UiHarness;

namespace PowerLedger.App.Tests;

/// <summary>
/// Plan O tasks M2-1 to M2-4: Midnight's History, Report, Household and Settings pages over the Classic ViewModels,
/// drawn in both Midnight palettes at the page's full length, and in the room a short window (880 × 560) leaves a page,
/// where each scrolls and cuts nothing off at the side. Each page is checked for what it must show, without a ViewModel
/// of its own to test.
/// </summary>
[Trait("Category", "UI")]
public class MidnightPageRenderingTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 8, 14, 32, 7, TimeSpan.Zero);
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    /// <summary>The room a short Midnight window leaves a page: 880 less the 232 px sidebar, 560 less the 56 px top bar and the page header row.</summary>
    private const double ShortWidth = 880 - 232;
    private const double ShortHeight = 560 - 56 - 64;

    [Fact]
    public void History_shows_the_range_pills_the_chart_card_and_a_row_per_part_with_its_share_bar_in_both_themes()
    {
        Directory.CreateDirectory(Folder);
        OnUi(() =>
        {
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                using var styles = Midnight(theme);
                var model = BreakdownScreen();
                model.Range.Choice = RangeChoice.SevenDays;
                model.Show();
                var view = new Midnight.HistoryView { DataContext = model };
                using var page = Page(view, 1010);
                var pills = AllOf<RadioButton>(view).Where(p => p.Content is string && p.IsVisible).ToList();
                pills.Select(p => p.Content).ShouldBe(["Last hour", "Today", "7 days", "30 days", "Last year", "This month", "Last month", "Custom", "W", "Wh"], ignoreOrder: true, theme.ToString());
                pills.Where(p => p.IsChecked == true).Select(p => p.Content).ShouldBe(["7 days", "W"], ignoreOrder: true, theme.ToString());
                Find<StackedChart>(view).ShouldNotBeNull(theme.ToString()).ActualHeight.ShouldBe(300, theme.ToString());

                // A row per part and the total, each part with a bar as long as its share of the track.
                var rows = Find<ItemsControl>(view, items => items.ItemsSource == model.Parts).ShouldNotBeNull(theme.ToString());
                model.Parts.Count.ShouldBe(5, theme.ToString());
                foreach (var part in model.Parts)
                {
                    var row = rows.ItemContainerGenerator.ContainerFromItem(part).ShouldBeAssignableTo<DependencyObject>(theme.ToString());
                    Find<TextBlock>(row, t => t.Text == part.Name).ShouldNotBeNull($"{part.Name} on {theme}");
                    Find<TextBlock>(row, t => t.Text == part.Energy).ShouldNotBeNull($"{part.Name} on {theme}");
                    var bar = Find<ShareBar>(row, b => System.Windows.Automation.AutomationProperties.GetName(b) == $"{part.Name} share").ShouldNotBeNull($"{part.Name} on {theme}");
                    if (part.Part is null) bar.Visibility.ShouldBe(Visibility.Hidden, theme.ToString());
                    else (bar.Value, bar.ActualWidth).ShouldBe((part.Fraction, 120.0), $"{part.Name} on {theme}");
                }
                page.Render($"midnight-history-{theme}.png");

                // The Dashboard's hour and year, which BreakdownViewModel's range resolves as it is, in minutes and in days.
                pills.Single(p => Equals(p.Content, "Last hour")).IsChecked = true;
                model.Range.Choice.ShouldBe(RangeChoice.LastHour, theme.ToString());
                Pump(TimeSpan.FromMilliseconds(300));
                page.Host.UpdateLayout();
                model.Heading.ShouldStartWith("Last hour · 1-min", customMessage: theme.ToString());
                pills.Where(p => p.IsChecked == true).Select(p => p.Content).ShouldBe(["Last hour", "W"], ignoreOrder: true, theme.ToString());
                page.Render($"midnight-history-hour-{theme}.png");
                pills.Single(p => Equals(p.Content, "Last year")).IsChecked = true;
                model.Range.Choice.ShouldBe(RangeChoice.LastYear, theme.ToString());
                Pump(TimeSpan.FromMilliseconds(300));
                model.Heading.ShouldStartWith("Last 365 days · daily", customMessage: theme.ToString());

                model.Range.Choice = RangeChoice.Custom;
                Pump(TimeSpan.FromMilliseconds(300));
                page.Host.UpdateLayout();
                Find<DatePicker>(view).ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeTrue(theme.ToString());
                page.Render($"midnight-history-custom-{theme}.png");
            }
        });
        Sizes(30_000, "history", "history-hour", "history-custom");
    }

    /// <summary>Plan AE: Midnight's History lists the range's apps in a card of their own, the Apps ledger as a table:
    /// each line's icon, name, kWh, share and cost, the fixed lines set apart, the total; a line's tooltip and help text
    /// say what it holds, and a screen reader hears its name, energy, share and cost.</summary>
    [Fact]
    public void History_lists_the_ranges_apps_in_a_table_in_both_themes()
    {
        Directory.CreateDirectory(Folder);
        OnUi(() =>
        {
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                using var styles = Midnight(theme);
                var model = BreakdownScreen();
                model.Show();
                var view = new Midnight.HistoryView { DataContext = model };
                using var page = Page(view, 1010);
                PumpUntil(() => AllOf<AppIcon>(view).Where(i => i.Path is { } p && File.Exists(p)).All(i => i.Image is not null), TimeSpan.FromSeconds(10), "the icons");
                Find<TextBlock>(view, t => t.Text == "By app").ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeTrue(theme.ToString());
                var table = Find<ItemsControl>(view, items => items.ItemsSource == model.Apps).ShouldNotBeNull(theme.ToString());
                table.Items.Count.ShouldBe(model.Apps.Count, theme.ToString());
                model.Apps.Count.ShouldBe(12, theme.ToString());
                Find<TextBlock>(view, t => t.Text == "Apps counted from 9:00 AM today.").ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeTrue(theme.ToString());
                foreach (var app in model.Apps)
                {
                    var row = (FrameworkElement)table.ItemContainerGenerator.ContainerFromItem(app);
                    Find<TextBlock>(row, t => t.Text == app.Name).ShouldNotBeNull($"{app.Name} on {theme}");
                    Find<TextBlock>(row, t => t.Text == app.Energy).ShouldNotBeNull($"{app.Name} on {theme}");
                    Find<TextBlock>(row, t => t.Text == app.Cost).ShouldNotBeNull($"{app.Name} on {theme}");
                    var line = Find<Border>(row, b => b.Name == "Line")!;
                    System.Windows.Automation.AutomationProperties.GetName(line).ShouldBe(app.Spoken, $"{app.Name} on {theme}");
                }
                page.Render($"midnight-history-apps-{theme}.png");
            }
        });
        Sizes(30_000, "history-apps");
    }

    /// <summary>Plan AE: under Where the power went, today's top app and its energy, a quiet line that opens History,
    /// where Midnight lists each app.</summary>
    [Fact]
    public void The_dashboard_names_todays_top_app_under_where_the_power_went_and_opens_history()
    {
        Directory.CreateDirectory(Folder);
        OnUi(() =>
        {
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                using var styles = Midnight(theme);
                var model = MidnightFixtures.DashboardScreen(MidnightFixtures.NowScreen());
                model.Show();
                var view = new DashboardView { DataContext = model };
                using var page = Page(view, 1010);
                var line = (Button)view.FindName("TopApp");
                line.IsVisible.ShouldBeTrue(theme.ToString());
                System.Windows.Automation.AutomationProperties.GetName(line).ShouldBe("Top app today: Google Chrome, 0.344 kWh", theme.ToString());
                Find<TextBlock>(line, t => t.Text == "Top app today: Google Chrome, 0.344 kWh").ShouldNotBeNull(theme.ToString());
                // Drawn whole without the cut-off walk: the parts' rows reach 8 px past the card's text by design, for their hover wash.
                RenderWhole(page.Host, page.Host.Background, $"midnight-dashboard-apps-{theme}.png");
            }

            // Review item 16: a name as long as a program's description runs is cut short with an ellipsis, its chevron whole
            // inside the card, in the short window's width too.
            foreach (var width in new[] { 1010, ShortWidth })
            {
                using var styles = Midnight(Theme.Dark);
                var model = MidnightFixtures.DashboardScreen(MidnightFixtures.NowScreen(), apps: new FakeAppHistory { Answer = _ => AppsFixtures.LongNamed() });
                model.Show();
                var view = new DashboardView { DataContext = model };
                using var page = Page(view, width);
                var line = (Button)view.FindName("TopApp");
                var text = Find<TextBlock>(line, t => t.Text.StartsWith("Top app today: ", StringComparison.Ordinal))!;
                text.TextTrimming.ShouldBe(TextTrimming.CharacterEllipsis);
                if (width == ShortWidth) AeroPages.Written(text).ShouldBeGreaterThan(text.ActualWidth + 1, "cut short in the short window");
                var card = AeroPages.Ancestor<Border>(line, b => b.Style == view.FindResource("M.Card"))!;
                var chevron = Find<TextBlock>(line, t => t.Text == "")!;
                chevron.TranslatePoint(new Point(chevron.ActualWidth, 0), card).X.ShouldBeLessThanOrEqualTo(card.ActualWidth - card.Padding.Right + 0.5, $"at {width}");
            }

            using var saver = new FakeSaver();
            var shell = MidnightFixtures.Shell(saver);
            var window = MidnightFixtures.Window(shell, Theme.Dark);
            window.Show();
            try
            {
                Pump(TimeSpan.FromMilliseconds(800));
                var line = Find<Button>(window, b => b.Name == "TopApp").ShouldNotBeNull();
                line.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(300));
                shell.Page.ShouldBe(PowerLedger.App.Page.Breakdown);
            }
            finally
            {
                window.CloseForSwitch();
            }
        });
        Sizes(30_000, "dashboard-apps");
    }

    [Fact]
    public void Report_shows_the_export_row_and_the_sheet_as_cards_and_its_png_export_draws_the_sheet_in_both_themes()
    {
        Directory.CreateDirectory(Folder);
        OnUi(() =>
        {
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                using var styles = Midnight(theme);
                using var saver = new FakeSaver();
                var model = ReportScreen(saver);
                model.Show();
                var view = new Midnight.ReportView { DataContext = model };
                using var page = Page(view, 1010);
                AllOf<Button>(view).Where(b => b.TemplatedParent is null).Select(b => b.Content)
                    .ShouldBe(["PDF", "PNG", "CSV · 1 h", "CSV · 1 min", "CSV · raw"], ignoreOrder: true, theme.ToString());
                AllOf<RadioButton>(view).Where(p => p.IsVisible).Select(p => p.Content)   // the Report keeps Classic's six ranges
                    .ShouldBe(["Today", "7 days", "30 days", "This month", "Last month", "Custom"], ignoreOrder: true, theme.ToString());
                Find<CheckBox>(view, c => Equals(c.Content, "Include my household")).ShouldNotBeNull(theme.ToString()).Visibility.ShouldBe(Visibility.Collapsed, theme.ToString());
                foreach (var title in new[] { "Bill", "Time", "By component", "Everyday equivalents", "Idle waste", "Data quality", "Daily energy" })
                {
                    Find<TextBlock>(view, t => t.Text == title).ShouldNotBeNull($"{title} on {theme}").IsVisible.ShouldBeTrue($"{title} on {theme}");
                }
                Find<TextBlock>(view, t => t.Text == model.Data.Title).ShouldNotBeNull(theme.ToString());
                Find<TextBlock>(view, t => t.Text == model.Data.Energy).ShouldNotBeNull(theme.ToString());
                page.Render($"midnight-report-{theme}.png");

                // PNG draws the sheet, the element named Sheet, into the file the saver names.
                view.FindName("Sheet").ShouldBeOfType<Grid>(theme.ToString());
                Find<Button>(view, b => Equals(b.Content, "PNG")).ShouldNotBeNull(theme.ToString()).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                new FileInfo(saver.Chosen).Length.ShouldBeGreaterThan(30_000, theme.ToString());
                File.Copy(saver.Chosen, Path.Combine(Folder, $"midnight-report-picture-{theme}.png"), overwrite: true);
            }
        });
        Sizes(30_000, "report");
    }

    [Fact]
    public void Household_shows_three_ledger_cards_a_row_per_pc_with_its_share_bar_and_the_manage_and_sign_in_cards_in_both_themes()
    {
        Directory.CreateDirectory(Folder);
        OnUi(() =>
        {
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                using var styles = Midnight(theme);
                var model = HouseholdScreen();
                model.Show();
                var view = new Midnight.HouseholdView { DataContext = model };
                using var page = Page(view, 1010);
                foreach (var title in new[] { "Today", "This week", "This month", "Your PCs", "Manage this household", "Sign in" })
                {
                    Find<TextBlock>(view, t => t.Text == title).ShouldNotBeNull($"{title} on {theme}").IsVisible.ShouldBeTrue($"{title} on {theme}");
                }
                Find<TextBlock>(view, t => t.Text == "Household").ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeFalse($"the explainer on {theme}");
                Find<TextBlock>(view, t => t.Text == "46.8").ShouldNotBeNull($"this month's energy on {theme}");

                // A row per PC: this one with no Remove, each with its bar as long as its share of the month.
                var rows = Find<ItemsControl>(view, items => items.ItemsSource == model.Members).ShouldNotBeNull(theme.ToString());
                model.Members.Count.ShouldBe(2, theme.ToString());
                foreach (var member in model.Members)
                {
                    var row = rows.ItemContainerGenerator.ContainerFromItem(member).ShouldBeAssignableTo<DependencyObject>(theme.ToString());
                    Find<TextBlock>(row, t => t.Text == member.Name).ShouldNotBeNull($"{member.Name} on {theme}");
                    Find<TextBlock>(row, t => t.Text == member.Energy).ShouldNotBeNull($"{member.Name} on {theme}");
                    Find<TextBlock>(row, t => t.Text == "this PC").ShouldNotBeNull($"{member.Name} on {theme}").IsVisible.ShouldBe(member.IsThisPc, $"{member.Name} on {theme}");
                    Find<Button>(row, b => Equals(b.Content, "Remove")).ShouldNotBeNull($"{member.Name} on {theme}").IsVisible.ShouldBe(!member.IsThisPc, $"{member.Name} on {theme}");
                    Find<Button>(row, b => Equals(b.Content, "Remove its rows")).ShouldNotBeNull($"{member.Name} on {theme}").IsVisible.ShouldBeFalse($"{member.Name} on {theme}");
                    Find<ShareBar>(row, b => System.Windows.Automation.AutomationProperties.GetName(b) == $"{member.Name} share").ShouldNotBeNull($"{member.Name} on {theme}")
                        .Value.ShouldBe(member.Share, $"{member.Name} on {theme}");
                    Find<Initials>(row).ShouldNotBeNull($"{member.Name} on {theme}").Member.ShouldBe(member.Name, $"{member.Name} on {theme}");
                }
                AllOf<Button>(view).Count(b => Equals(b.Content, "Add a PC") && b.IsVisible).ShouldBe(1, theme.ToString());
                page.Render($"midnight-household-{theme}.png");
            }
        });
        Sizes(30_000, "household");
    }

    [Fact]
    public void Household_before_one_exists_shows_the_explainer_with_add_a_pc_and_a_left_member_offers_to_remove_its_rows()
    {
        Directory.CreateDirectory(Folder);
        OnUi(() =>
        {
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                using var styles = Midnight(theme);

                var none = NoHouseholdScreen();
                none.Show();
                var explainer = new Midnight.HouseholdView { DataContext = none };
                using (var page = Page(explainer, 1010))
                {
                    Find<TextBlock>(explainer, t => t.Text == HouseholdViewModel.Explanation).ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeTrue(theme.ToString());
                    Find<TextBlock>(explainer, t => t.Text == "Your PCs").ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeFalse(theme.ToString());
                    var add = AllOf<Button>(explainer).Where(b => Equals(b.Content, "Add a PC") && b.IsVisible).ToList();
                    add.Count.ShouldBe(1, theme.ToString());
                    add[0].Style.ShouldBe(explainer.FindResource("M.Button.Primary"), theme.ToString());
                    Find<TextBlock>(explainer, t => t.Text == "Sign in").ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeTrue(theme.ToString());
                    page.Render($"midnight-household-none-{theme}.png");
                }

                var left = LeftMemberScreen();
                left.Show();
                left.AskRemove.Execute(left.Members.Single(m => m.IsLeft));
                var members = new Midnight.HouseholdView { DataContext = left };
                using (var page = Page(members, 1010))
                {
                    var rows = Find<ItemsControl>(members, items => items.ItemsSource == left.Members).ShouldNotBeNull(theme.ToString());
                    var row = rows.ItemContainerGenerator.ContainerFromItem(left.Members.Single(m => m.IsLeft)).ShouldBeAssignableTo<DependencyObject>(theme.ToString());
                    Find<Button>(row, b => Equals(b.Content, "Remove its rows")).ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeTrue(theme.ToString());
                    Find<Button>(row, b => Equals(b.Content, "Remove")).ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeFalse(theme.ToString());
                    // The confirm block lives in the Manage card here and in the explainer card before a household exists; the visible one counts.
                    Find<TextBlock>(members, t => t.Text == "Remove Laptop-2's rows? This can't be undone." && t.IsVisible).ShouldNotBeNull(theme.ToString());
                    Find<Button>(members, b => Equals(b.Content, "Confirm") && b.IsVisible).ShouldNotBeNull(theme.ToString());
                    page.Render($"midnight-household-left-{theme}.png");
                }
            }
        });
        Sizes(10_000, "household-none", "household-left");   // two short cards, and a table of two rows
    }

    /// <summary>Households design §3: on a Public network the page says to keep it open on both PCs, beside Add a PC, and
    /// offers Windows' network settings, before a household exists and in one, in both themes.</summary>
    [Fact]
    public void Household_on_a_public_network_says_so_beside_add_a_pc_and_offers_network_settings()
    {
        Directory.CreateDirectory(Folder);
        OnUi(() =>
        {
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                using var styles = Midnight(theme);
                foreach (var (model, name) in new[] { (PublicScreen(householdId: null), "none"), (PublicScreen("hh1"), "member") })
                {
                    model.Show();
                    var view = new Midnight.HouseholdView { DataContext = model };
                    using var page = Page(view, 1010);
                    var notes = AllOf<TextBlock>(view).Where(t => t.Text == HouseholdViewModel.PublicNetworkNote && t.IsVisible).ToList();
                    notes.Count.ShouldBe(1, $"{name} on {theme}");
                    AllOf<Button>(view).Count(b => Equals(b.Content, "Network settings") && b.IsVisible).ShouldBe(1, $"{name} on {theme}");
                    page.Render($"midnight-household-public-{name}-{theme}.png");
                }
            }
        });
        Sizes(10_000, "household-public-none", "household-public-member");
    }

    [Fact]
    public void Settings_shows_each_section_as_a_card_with_the_look_and_theme_pills_and_the_privacy_switches_in_both_themes()
    {
        Directory.CreateDirectory(Folder);
        OnUi(() =>
        {
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                using var styles = Midnight(theme);
                var model = SettingsScreen();
                model.Show();
                model.Service.RamIsDdr5 = true;   // saved itself, so the line that says how the last save went shows
                model.Service.Message.ShouldBe("Saved.");
                var view = new Midnight.SettingsView { DataContext = model };
                using var page = Page(view, 1010);
                foreach (var title in new[] { "Tariff", "Machine", "Sampling and history", "Calibration", "Preferences", "Privacy", "Household", "About" })
                {
                    var eyebrow = Find<TextBlock>(view, t => t.Text == title).ShouldNotBeNull($"{title} on {theme}");
                    eyebrow.IsVisible.ShouldBeTrue($"{title} on {theme}");
                    Ancestor<Border>(eyebrow, b => b.Style == view.FindResource("M.Card")).ShouldNotBeNull($"{title} in a card on {theme}");
                }
                AllOf<RadioButton>(view).Where(p => p.Content is "Classic" or "Midnight" or "Aero" or "Like Windows" or "Dark" or "Light").Count().ShouldBe(6, theme.ToString());
                AllOf<RadioButton>(view).Where(p => p.Content is "Like Windows").Single().IsChecked.ShouldBe(true, theme.ToString());
                var switches = AllOf<ToggleButton>(view).Where(t => t is not CheckBox and not RadioButton).ToList();
                switches.Select(t => t.Content).ShouldContain("Crash and sensor reports", theme.ToString());
                var toggle = (Style)view.FindResource("M.Switch");
                switches.ShouldAllBe(t => t.Style == toggle || t.Style!.BasedOn == toggle, theme.ToString());
                model.Service.Monitors.Count.ShouldBe(2, theme.ToString());
                foreach (var monitor in model.Service.Monitors)
                {
                    Find<TextBox>(view, box => System.Windows.Automation.AutomationProperties.GetName(box) == $"Watts for {monitor.Name}").ShouldNotBeNull($"{monitor.Name} on {theme}")
                        .IsVisible.ShouldBeTrue($"{monitor.Name} on {theme}");
                }
                var saved = Find<TextBlock>(view, t => t.Text == "Saved.").ShouldNotBeNull(theme.ToString());
                saved.IsVisible.ShouldBeTrue(theme.ToString());
                // How a save went, in the secondary ink: Midnight's amber means Estimating, and its accent is under 4.5:1 as text on a dark card.
                saved.Foreground.ShouldBe(view.FindResource("M.Ink2"), theme.ToString());
                // A switch's words take the card's width before they wrap: the monitors' line fits on one at this width.
                var oneLine = Find<TextBlock>(view, t => t.Text == "In the tray, when you sign in").ShouldNotBeNull(theme.ToString()).ActualHeight;
                Find<TextBlock>(view, t => t.Text.StartsWith("Read monitors' brightness", StringComparison.Ordinal)).ShouldNotBeNull(theme.ToString())
                    .ActualHeight.ShouldBe(oneLine, theme.ToString());
                page.Render($"midnight-settings-{theme}.png");

                // The look sits under the theme, as in Classic's Settings, and is chosen as the theme is, through SettingsViewModel.Look (F6).
                double Top(string label) => Find<TextBlock>(view, t => t.Text == label).ShouldNotBeNull(label).TranslatePoint(default, view).Y;
                Top("Look").ShouldBeGreaterThan(Top("Theme"), theme.ToString());
                Top("Look").ShouldBeLessThan(Top("Start with Windows"), theme.ToString());
                // Rows of pills and rows of switches keep one rhythm.
                (Top("Start with Windows") - Top("Look")).ShouldBe(Top("Look") - Top("Theme"), 1, theme.ToString());
                (Top("Monitors") - Top("Start with Windows")).ShouldBe(Top("Look") - Top("Theme"), 1, theme.ToString());
                var looks = AllOf<RadioButton>(view).Where(p => p.Content is "Classic" or "Midnight" or "Aero").ToList();
                looks.Count.ShouldBe(3, theme.ToString());
                looks.Single(p => p.IsChecked == true).Content.ShouldBe("Midnight", theme.ToString());   // the default look
                looks.Single(p => Equals(p.Content, "Classic")).IsChecked = true;
                model.Look.ShouldBe(Look.Classic, theme.ToString());
                looks.Single(p => p.IsChecked == true).Content.ShouldBe("Classic", theme.ToString());
            }
        });
        Sizes(30_000, "settings");
    }

    /// <summary>Plan AG: the smart plug's card, for a service that reads plugs, with a Shelly in use and its reading as it comes,
    /// then Home Assistant's panel with its sensors listed: in Midnight's card, its pills, outline buttons and wells, in both
    /// themes, to <c>midnight-settings-plug-*.png</c>, nothing cut off.</summary>
    [Fact]
    public void Settings_draws_the_smart_plug_card_with_a_plug_in_use_and_home_assistant_s_sensors()
    {
        Directory.CreateDirectory(Folder);
        OnUi(() =>
        {
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                using var styles = Midnight(theme);
                var link = new FakeLink
                {
                    Status = Statuses.ReadingPlugs(Statuses.WithMonitors(Statuses.Dell, Statuses.Portable) with { PowerDevices = [Statuses.Ups, Statuses.PowerSupply] }),
                    Settings = ServiceSettings.Default with { Plug = new PlugSettings { Kind = PlugKind.Shelly, Address = "192.168.1.40", Name = "PC plug" } },
                    FoundPlugsAnswer = new FoundPlugsOutcome(Statuses.Plugs, null),
                };
                link.Connect(true);
                var model = new SettingsViewModel(link, new FakeMachineHistory(),
                    new FakeUiSettings { Current = UiPreferences.Default with { Look = Look.Midnight, LookIntroduced = true } }, UiThreads.Inline,
                    new FakeTimeProvider(Now), TimeZoneInfo.Utc, English, "USD");
                model.Show();
                var view = new Midnight.SettingsView { DataContext = model };
                using var page = Page(view, 1010);
                model.Service.Plug.FindAsync(null).Wait();
                page.Host.UpdateLayout();

                var title = Find<TextBlock>(view, t => t.Text == "Smart plug").ShouldNotBeNull(theme.ToString());
                title.IsVisible.ShouldBeTrue(theme.ToString());
                Ancestor<Border>(title, b => b.Style == view.FindResource("M.Card")).ShouldNotBeNull($"the plug in a card on {theme}");
                Find<TextBlock>(view, t => t.Text == "PC plug at 192.168.1.40").ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeTrue();
                Find<TextBlock>(view, t => t.Text == "63 W at the wall").ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeTrue();
                Find<TextBlock>(view, t => t.Text == "in use" && t.IsVisible).ShouldNotBeNull("the plug in use is marked so in the list");
                AllOf<RadioButton>(view).Where(p => p.Content is "A plug on this network" or "Home Assistant" or "This PC only" or "This PC and its monitors")
                    .ShouldAllBe(p => p.Style!.BasedOn == view.FindResource("M.Pill") || p.Style == view.FindResource("M.Pill"));
                AllOf<Button>(view).Where(b => b.Content is "Find plugs" or "Find it" or "Stop using it")
                    .ShouldAllBe(b => b.Style == view.FindResource("M.Button.Outline"));
                page.Render($"midnight-settings-plug-{theme}.png");

                link.PlugReadAnswer = _ => new PlugOutcome(true, "", Sensors: Statuses.Sensors);
                model.Service.Plug.Panel = PlugPanel.HomeAssistant;
                model.Service.Plug.HomeAssistantAddress = "http://homeassistant.local:8123";
                model.Service.Plug.ConnectAsync().Wait();
                page.Host.UpdateLayout();
                Find<TextBlock>(view, t => t.Text == "PC plug Power · 63.2 W").ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeTrue();
                Find<TextBlock>(view, t => t.Text == "PC plug Energy · 12.3 kWh").ShouldNotBeNull(theme.ToString()).IsVisible.ShouldBeTrue();
                AllOf<PasswordBox>(view).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Home Assistant access token")
                    .Style.ShouldBe(view.FindResource("Secret"));
                page.Render($"midnight-settings-plug-home-assistant-{theme}.png");
            }
        });
        Sizes(30_000, "settings-plug", "settings-plug-home-assistant");
    }

    /// <summary>
    /// A page's buttons wear the corners and the hover wash their style names. The template reads them from the Wash
    /// attached properties, which a Binding path can't find on an internal class (it fails with a PathError, leaving square
    /// corners and no wash); a TemplateBinding can.
    /// </summary>
    [Fact]
    public void The_pages_buttons_take_their_corners_and_wash_from_their_style()
        => OnUi(() =>
        {
            using var styles = Midnight(Theme.Dark);
            var model = HouseholdScreen();
            model.Show();
            var view = new Midnight.HouseholdView { DataContext = model };
            using var page = Page(view, 1010);
            var buttons = AllOf<Button>(view).Where(b => b.IsVisible).ToList();
            buttons.ShouldNotBeEmpty();
            foreach (var button in buttons)
            {
                var face = button.Template.FindName("Face", button).ShouldBeOfType<Border>($"{button.Content}");
                face.CornerRadius.ShouldBe(Wash.GetCorner(button), $"{button.Content}");
                var wash = (Border)button.Template.FindName("Wash", button).ShouldBeOfType<Border>($"{button.Content}").Child;
                wash.Background.ShouldBe(Wash.GetBrush(button), $"{button.Content}");
                wash.Opacity.ShouldBe(Wash.GetStrength(button), $"{button.Content}");
            }
        });

    /// <summary>The same behaviour Classic's Settings has, through the shared SettingsEntry behaviour (M2-4).</summary>
    [Fact]
    public void Settings_saves_a_typed_value_once_enter_is_pressed_and_a_tick_at_once()
        => OnUi(() =>
        {
            using var styles = Midnight(Theme.Dark);
            var link = new FakeLink();
            var model = SettingsScreen(link);
            model.Show();
            var view = new Midnight.SettingsView { DataContext = model };
            var window = Dressed(new Window
            {
                Content = view, Width = 1010, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0,
                ShowInTaskbar = false, ShowActivated = false,
            });
            window.Show();
            try
            {
                Pump(TimeSpan.FromMilliseconds(300));
                var fans = Find<TextBox>(view, box => System.Windows.Automation.AutomationProperties.GetName(box) == "Fans").ShouldNotBeNull();
                FocusManager.SetFocusedElement(window, fans);
                fans.Text = "3";
                link.Writes.ShouldBeEmpty();
                fans.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(fans), 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
                ((ServiceSettings)link.Writes[^1]).Profile.FanCount.ShouldBe(3);

                Find<CheckBox>(view, box => Equals(box.Content, "DDR5")).ShouldNotBeNull().IsChecked = true;
                ((ServiceSettings)link.Writes[^1]).Profile.RamIsDdr5.ShouldBeTrue();
                link.Writes.Count.ShouldBe(2);
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void The_pages_scroll_in_the_room_a_short_window_leaves_and_cut_nothing_off_at_the_side()
    {
        Directory.CreateDirectory(Folder);
        OnUi(() =>
        {
            using var styles = Midnight(Theme.Dark);
            foreach (var (name, view) in ShortPages())
            {
                var window = Dressed(new Window
                {
                    Content = view, Width = ShortWidth, Height = ShortHeight,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowInTaskbar = false, ShowActivated = false,
                    ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.None,
                });
                window.SetResourceReference(Control.BackgroundProperty, "M.Ground");
                window.Show();
                try
                {
                    Pump(TimeSpan.FromMilliseconds(600));
                    var scroller = view.Content.ShouldBeOfType<ScrollViewer>(name);
                    (scroller.ExtentHeight > scroller.ViewportHeight).ShouldBeTrue($"{name} is {scroller.ExtentHeight:0} tall in a view {scroller.ViewportHeight:0} tall");
                    scroller.ComputedVerticalScrollBarVisibility.ShouldBe(Visibility.Visible, name);
                    RenderWhole(view, window.Background, $"midnight-short-{name}-whole.png");
                    CutOff(view).ShouldBeEmpty(name);
                    foreach (var note in AllOf<TextBlock>(view).Where(t => t.IsVisible && t.Text.Contains("brightness", StringComparison.Ordinal) && t.Text.Contains(" · ", StringComparison.Ordinal)))
                    {
                        note.ActualWidth.ShouldBeGreaterThan(200, $"{name}: a monitor's notes wrap under its figure rather than into a sliver");
                    }
                    Render(window, (int)ShortWidth, (int)ShortHeight, $"midnight-short-{name}.png");
                    scroller.ScrollToEnd();
                    Pump(TimeSpan.FromMilliseconds(200));
                    scroller.VerticalOffset.ShouldBe(Math.Max(0, scroller.ExtentHeight - scroller.ViewportHeight), 0.5, $"the end of {name} is out of reach");
                    Render(window, (int)ShortWidth, (int)ShortHeight, $"midnight-short-{name}-end.png");
                }
                finally
                {
                    window.Close();
                }
            }
        });
    }

    /// <summary>The pages a short window shows, each with the data the Classic renders use.</summary>
    private static IEnumerable<(string Name, UserControl View)> ShortPages()
    {
        var history = BreakdownScreen();
        history.Range.Choice = RangeChoice.SevenDays;
        history.Show();
        yield return ("history", new Midnight.HistoryView { DataContext = history });
        var report = ReportScreen(new FakeSaver());
        report.Show();
        yield return ("report", new Midnight.ReportView { DataContext = report });
        var household = HouseholdScreen();
        household.Show();
        yield return ("household", new Midnight.HouseholdView { DataContext = household });
        var settings = SettingsScreen();
        settings.Show();
        yield return ("settings", new Midnight.SettingsView { DataContext = settings });
    }

    /// <summary>Settings against a running service, as the Classic renders show it: a tariff, this laptop's detection, two
    /// external monitors, and a UPS and a power supply read over USB. The service is <paramref name="link"/> when given.</summary>
    private static SettingsViewModel SettingsScreen(FakeLink? link = null)
    {
        link ??= new FakeLink();
        link.Status = Statuses.WithMonitors(Statuses.Dell, Statuses.Portable) with { PowerDevices = [Statuses.Ups, Statuses.PowerSupply] };
        link.Connect(true);
        return new SettingsViewModel(link, new FakeMachineHistory(), new FakeUiSettings(), UiThreads.Inline, new FakeTimeProvider(Now), TimeZoneInfo.Utc, English, "USD");
    }

    /// <summary>The nearest <typeparamref name="T"/> above <paramref name="element"/> that <paramref name="match"/> accepts.</summary>
    private static T? Ancestor<T>(DependencyObject element, Func<T, bool> match)
        where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is T candidate && match(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>A household of two PCs, as the Classic renders show it: this desktop, well ahead this month, and a laptop last seen three days ago.</summary>
    private static HouseholdViewModel HouseholdScreen()
    {
        var link = new FakeLink
        {
            Status = Statuses.Running() with { Household = new HouseholdStatus("hh1", "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null) },
        };
        link.Connect(true);
        var history = new FakeHouseholdHistory
        {
            Answer = _ => new HouseholdSnapshot(
                new HouseholdRangeTotals(1.62, [new CurrencyCost("USD", 0.28m)], []),
                new HouseholdRangeTotals(11.4, [new CurrencyCost("USD", 1.94m)], []),
                new HouseholdRangeTotals(46.8, [new CurrencyCost("USD", 7.96m)], [new DeviceEnergy("aaaa", 34.2), new DeviceEnergy("bbbb", 12.6)]),
                [
                    new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now.AddDays(-40), null, Now.AddMinutes(-2)),
                    new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now.AddDays(-20), null, Now.AddDays(-3)),
                ]),
        };
        return new HouseholdViewModel(link, history, UiThreads.Inline, new FakeTimeProvider(Now), TimeZoneInfo.Utc, English, FakeAccount.Model(link));
    }

    /// <summary>No household yet, and no rows left from one.</summary>
    private static HouseholdViewModel NoHouseholdScreen()
    {
        var link = new FakeLink();
        link.Connect(true);
        return new HouseholdViewModel(link, new FakeHouseholdHistory(), UiThreads.Inline, new FakeTimeProvider(Now), TimeZoneInfo.Utc, English, FakeAccount.Model(link));
    }

    /// <summary>This PC on Wi-Fi Windows calls Public, with no household yet or as a member of one.</summary>
    private static HouseholdViewModel PublicScreen(string? householdId)
    {
        var link = new FakeLink
        {
            Status = Statuses.Running() with
            {
                Household = new HouseholdStatus(householdId, "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null, Network: NetworkCategory.Public),
            },
        };
        link.Connect(true);
        var history = new FakeHouseholdHistory
        {
            Answer = _ => householdId is null ? FakeHouseholdHistory.Empty : FakeHouseholdHistory.Empty with
            {
                Members = [new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now.AddDays(-40), null, Now)],
            },
        };
        return new HouseholdViewModel(link, history, UiThreads.Inline, new FakeTimeProvider(Now), TimeZoneInfo.Utc, English, FakeAccount.Model(link));
    }

    /// <summary>A household whose laptop left three days ago and whose rows are still on file (task 0.8's removeOldRows).</summary>
    private static HouseholdViewModel LeftMemberScreen()
    {
        var link = new FakeLink
        {
            Status = Statuses.Running() with { Household = new HouseholdStatus("hh1", "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null) },
        };
        link.Connect(true);
        var history = new FakeHouseholdHistory
        {
            Answer = _ => new HouseholdSnapshot(
                new HouseholdRangeTotals(0, [], []), new HouseholdRangeTotals(0, [], []), new HouseholdRangeTotals(0, [], []),
                [
                    new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now.AddDays(-40), null, Now),
                    new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now.AddDays(-20), Now.AddDays(-3), Now.AddDays(-3)),
                ]),
        };
        return new HouseholdViewModel(link, history, UiThreads.Inline, new FakeTimeProvider(Now), TimeZoneInfo.Utc, English, FakeAccount.Model(link));
    }

    /// <summary>September so far on the same machine the Classic renders show, with a tariff and a plan that sleeps after three hours.</summary>
    private static ReportViewModel ReportScreen(FakeSaver saver)
    {
        var history = new FakeRangeHistory
        {
            Answer = range =>
            {
                var report = Reports.Typical(range);
                var weights = report.Days.Select((_, i) => 0.7 + 0.15 * (i * 3 % 5)).ToList();
                var days = report.Days.Select((d, i) => d with { EnergyKwh = report.Totals.EnergyKwh * weights[i] / weights.Sum() }).ToList();
                return report with { Days = days };
            },
        };
        return new ReportViewModel(new FakeLink(), history, new FakeHouseholdHistory(), new FakeSleep(), saver, _ => [], UiThreads.Inline,
            new FakeTimeProvider(Now), TimeZoneInfo.Utc, English, 0.38);
    }

    /// <summary>Each page's PNG in both themes holds at least <paramref name="atLeast"/> bytes: a page drawn, not a blank.</summary>
    private static void Sizes(long atLeast, params string[] names)
    {
        foreach (var name in names)
        {
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                new FileInfo(Path.Combine(Folder, $"midnight-{name}-{theme}.png")).Length.ShouldBeGreaterThan(atLeast, $"{name} on {theme}");
            }
        }
    }

    /// <summary>
    /// What <paramref name="view"/> cuts off: anything that runs past the side of the page's scroller or past the inside of
    /// its card, and any one-line text wider than the room it was given, which is clipped without an ellipsis.
    /// </summary>
    private static List<string> CutOff(FrameworkElement view)
    {
        var problems = new List<string>();
        var scroller = Find<ScrollViewer>(view)!;
        var flat = (Style)scroller.FindResource("M.Card.Flat");
        foreach (var element in AllOf<FrameworkElement>((DependencyObject)scroller.Content).Where(e => e.IsVisible && e is TextBlock or Button or Border))
        {
            var right = element.TranslatePoint(new Point(element.ActualWidth, 0), scroller).X;
            if (right > scroller.ViewportWidth + 0.5) problems.Add($"{Describe(element)} runs past the side");
            if (Ancestor<Border>(element, b => IsCard(b, flat)) is { } card
                && right > card.TranslatePoint(new Point(card.ActualWidth - card.BorderThickness.Right - card.Padding.Right, 0), scroller).X + 0.5)
            {
                problems.Add($"{Describe(element)} runs past its card");
            }
            if (element is TextBlock { TextWrapping: TextWrapping.NoWrap, TextTrimming: TextTrimming.None } line && line.Text.Length > 0)
            {
                // Wider than its own width, or than the slot its panel gave it, which WPF clips to.
                var room = Math.Min(line.ActualWidth, LayoutInformation.GetLayoutSlot(line).Width - line.Margin.Left - line.Margin.Right);
                if (Written(line) > room + 1) problems.Add($"{Describe(line)} is cut off at {room:0} of {Written(line):0}");
            }
            // Or inside a panel that ran out of room and was clipped with it, as a row of pieces in a narrow column is.
            if (element is TextBlock { Text.Length: > 0 } text)
            {
                for (var parent = VisualTreeHelper.GetParent(text) as FrameworkElement; parent is not null && parent != scroller; parent = VisualTreeHelper.GetParent(parent) as FrameworkElement)
                {
                    if (LayoutInformation.GetLayoutClip(parent) is not { } clip || clip.Bounds.IsEmpty) continue;
                    var end = text.TranslatePoint(new Point(text.ActualWidth, 0), parent).X;
                    if (end > clip.Bounds.Right + 1) problems.Add($"{Describe(text)} is clipped by {Describe(parent)} at {clip.Bounds.Right:0} of {end:0}");
                }
            }
        }
        return problems;
    }

    /// <summary>How wide <paramref name="line"/>'s text is set in its own face and size, padding included.</summary>
    private static double Written(TextBlock line)
    {
        var face = new Typeface(line.FontFamily, line.FontStyle, line.FontWeight, line.FontStretch);
        var text = new FormattedText(line.Text, CultureInfo.CurrentUICulture, line.FlowDirection, face, line.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(line).PixelsPerDip);
        return text.WidthIncludingTrailingWhitespace + line.Padding.Left + line.Padding.Right;
    }

    /// <summary>Whether <paramref name="border"/> is a card: its style is <paramref name="flat"/> or built on it, as M.Card and the Report's two-column cards are.</summary>
    private static bool IsCard(Border border, Style flat)
    {
        for (var style = border.Style; style is not null; style = style.BasedOn)
        {
            if (style == flat) return true;
        }
        return false;
    }

    private static string Describe(FrameworkElement element) => element switch
    {
        TextBlock text => $"text \"{text.Text}\"",
        Button button => $"button {button.Content}",
        _ => element.GetType().Name + (element.Name.Length > 0 ? " " + element.Name : ""),
    };

    /// <summary>The Midnight theme the pages this test builds are drawn in, until disposed; the tests of one class run one at a time.</summary>
    private static Theme? _theme;

    /// <summary>
    /// The pages this test builds wear Midnight's palette for <paramref name="theme"/> until disposed, and nothing else:
    /// each page carries Midnight's styles itself, as it must when the window's DataTemplate builds it outside the window's
    /// tree. The palette goes on each page's window, not the application (review 11), so no other test's render takes it up.
    /// </summary>
    private static IDisposable Midnight(Theme theme)
    {
        _theme = theme;
        return new Worn();
    }

    /// <summary>A page's window in the palette <see cref="Midnight"/> chose.</summary>
    private static Window Dressed(Window window) => MidnightHost.Dressed(window, _theme ?? throw new InvalidOperationException("Midnight(theme) first."));

    /// <summary>A page laid out at <paramref name="width"/> and its whole length, on Midnight's ground, as the window's page host would show it.</summary>
    private static PageHost Page(FrameworkElement view, double width)
    {
        view.Width = width;
        var host = new Border { Child = view };
        host.SetResourceReference(Border.BackgroundProperty, "M.Ground");
        var window = Dressed(new Window
        {
            Content = host, SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0,
            ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
        });
        window.Show();
        Pump(TimeSpan.FromMilliseconds(600));
        host.UpdateLayout();
        return new PageHost(host, window, _theme!.Value);
    }

    private sealed class Worn : IDisposable
    {
        public void Dispose() => _theme = null;
    }

    /// <summary>
    /// The whole of the page under <paramref name="root"/> to <paramref name="name"/> on <paramref name="ground"/>: what the
    /// page's scroller holds, at its full length, which a window no taller than the screen, or a short one, would cut off.
    /// </summary>
    private static void RenderWhole(FrameworkElement root, Brush ground, string name)
    {
        root.UpdateLayout();
        var content = (FrameworkElement)Find<ScrollViewer>(root)!.Content;
        var width = (int)Math.Ceiling(root.ActualWidth);
        var height = (int)Math.Ceiling(content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
        var back = new DrawingVisual();
        using (var context = back.RenderOpen()) context.DrawRectangle(ground, null, new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(back);
        bitmap.Render(content);   // at its offset in the scroller, the page's margin
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(Folder, name));
        png.Save(file);
    }

    private sealed record PageHost(Border Host, Window Window, Theme Theme) : IDisposable
    {
        /// <summary>The whole page to <paramref name="name"/> on Midnight's ground, then what it cuts off, of which there is
        /// nothing. Review 11: the ground drawn is this theme's Midnight ground, so a render in another test's palette fails.</summary>
        public void Render(string name)
        {
            var ground = ((SolidColorBrush)ThemeManager.Palette(Look.Midnight, Theme)["M.Ground"]).Color;
            PixelOf(Host, (int)Math.Ceiling(Host.ActualWidth), 40, 2, 2).ShouldBe(ground, $"{name}: Midnight's {Theme} ground");
            RenderWhole(Host, Host.Background, name);
            CutOff(Host).ShouldBeEmpty(name);
        }

        public void Dispose() => Window.Close();
    }

    /// <summary>The same machine's last seven days the Classic renders show: asleep overnight, working days, quiet evenings.</summary>
    private static BreakdownViewModel BreakdownScreen()
    {
        var link = new FakeLink();
        link.Connect(true);
        var history = new FakeRangeHistory { Answer = range => Reports.Typical(range) with { Series = Week(range) } };
        return new BreakdownViewModel(link, history, UiThreads.Inline, new FakeTimeProvider(Now), TimeZoneInfo.Utc, English,
            // Apps counted from 9:00 this morning, so the table says so (review item 9).
            apps: new FakeAppHistory { Answer = _ => AppsFixtures.Day() with { CountedSince = new DateTimeOffset(2026, 9, 8, 9, 0, 0, TimeSpan.Zero) } });
    }

    private static IReadOnlyList<Aggregate> Week(DateRange range)
    {
        var series = new List<Aggregate>();
        var seed = 5;
        double Noise()
        {
            seed = (seed * 9301 + 49297) % 233280;
            return seed / 233280.0 - 0.5;
        }
        for (var start = range.From; start < range.To; start += range.Bucket)
        {
            var hour = start.Hour;
            var (watts, on) = hour switch
            {
                < 7 or 23 => (0.0, 0.0),
                7 => (16 + Noise() * 2, 1800.0),
                < 12 => (36 + Noise() * 10, 3600.0),
                < 13 => (18 + Noise() * 3, 3600.0),
                < 18 => (42 + Noise() * 14, 3600.0),
                _ => (15 + Noise() * 3, 3600.0),
            };
            var wh = watts * on / 3600;
            series.Add(Aggregate.Empty(start) with
            {
                EnergyWh = wh, CpuWh = wh * 0.45, GpuWh = wh * 0.1, DisplayWh = 4 * on / 3600, RestWh = wh * 0.45 - 4 * on / 3600,
                OnSeconds = on, GapSeconds = 3600 - on,
            });
        }
        return series;
    }
}
