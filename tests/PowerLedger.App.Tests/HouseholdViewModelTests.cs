using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using PowerLedger.Contracts;
using PowerLedger.Storage;
using Shouldly;

namespace PowerLedger.App.Tests;

public class HouseholdViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 8, 14, 32, 0, TimeSpan.Zero);
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly FakeHouseholdHistory _history = new();
    private readonly FakeLink _link = new();

    private HouseholdViewModel Model() => new(_link, _history, UiThreads.Inline, _clock, TimeZoneInfo.Utc, English, FakeAccount.Model(_link));

    private static ServiceStatus InHousehold(string deviceId = "aaaa", string name = "Desktop-1", string? problem = null, bool recoveryMissing = false)
        => Statuses.Running() with
        {
            Household = new HouseholdStatus("hh1", deviceId, name, ChassisKind.Desktop, true, [], problem, RecoveryMissing: recoveryMissing),
        };

    private static HouseholdSnapshot SnapshotWith(IReadOnlyList<HouseholdMemberRow> members, IReadOnlyList<DeviceEnergy>? month = null) => new(
        new HouseholdRangeTotals(0, [], []), new HouseholdRangeTotals(0, [], []), new HouseholdRangeTotals(0, [], month ?? []), members);

    /// <summary>Review finding A11: storage is read even with no current household, so old rows left behind by one this
    /// PC has since left can still be pointed out — there just are none here.</summary>
    [Fact]
    public void With_no_household_the_page_explains_the_feature_and_still_checks_storage_for_old_rows()
    {
        _link.Status = Statuses.Running() with { Household = new HouseholdStatus(null, "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null) };
        _link.Connect(true);
        var model = Model();

        model.Show();

        model.HasHousehold.ShouldBeFalse();
        model.Message.ShouldBe(HouseholdViewModel.Explanation);
        model.HasMessage.ShouldBeTrue();
        model.Members.ShouldBeEmpty();
        model.HasOldRows.ShouldBeFalse();
        _history.Reads.Count.ShouldBe(1);
    }

    /// <summary>Review finding A11: the App never writes household_rows, so this only says the rows are there.</summary>
    [Fact]
    public void With_no_household_a_member_row_still_on_file_shows_as_old_rows()
    {
        _link.Status = Statuses.Running() with { Household = new HouseholdStatus(null, "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null) };
        _link.Connect(true);
        _history.Answer = _ => FakeHouseholdHistory.Empty with
        {
            Members = [new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now, null, Now)],
        };
        var model = Model();

        model.Show();

        model.HasHousehold.ShouldBeFalse();
        model.HasOldRows.ShouldBeTrue();
    }

    [Fact]
    public void Not_connected_to_the_service_reads_as_no_household_too()
    {
        var model = Model();
        model.Show();

        model.HasHousehold.ShouldBeFalse();
        model.Message.ShouldBe(HouseholdViewModel.Explanation);
    }

    [Fact]
    public void Today_this_week_and_this_month_show_energy_and_cost_grouped_by_currency()
    {
        _link.Status = InHousehold();
        _link.Connect(true);
        _history.Answer = _ => new HouseholdSnapshot(
            new HouseholdRangeTotals(1.5, [new CurrencyCost("USD", 0.25m)], []),
            new HouseholdRangeTotals(10.0, [new CurrencyCost("USD", 1.6m)], []),
            new HouseholdRangeTotals(40.0, [new CurrencyCost("USD", 6.4m), new CurrencyCost("EUR", 1.1m)], []),
            []);
        var model = Model();

        model.Show();

        model.HasHousehold.ShouldBeTrue();
        model.Message.ShouldBeNull();
        model.HasMessage.ShouldBeFalse();
        model.Today.Title.ShouldBe("Today");
        model.Today.Energy.ShouldBe("1.50");
        model.Today.Costs.ShouldBe([new HouseholdCostLine("USD", Money.Format(0.25m, "USD", English))]);
        model.Week.Energy.ShouldBe("10.0");
        model.Month.Energy.ShouldBe("40.0");
        model.Month.Costs.Count.ShouldBe(2);   // shown side by side, never converted into one
        model.Month.Costs.Select(c => c.Currency).ShouldBe(["USD", "EUR"], ignoreOrder: true);
    }

    [Fact]
    public void A_syncing_problem_shows_alongside_whatever_totals_there_are()
    {
        _link.Status = InHousehold(problem: "Couldn't reach the server. Will try again.");
        _link.Connect(true);
        var model = Model();

        model.Show();

        model.HasProblem.ShouldBeTrue();
        model.Problem.ShouldBe("Couldn't reach the server. Will try again.");
        model.Message.ShouldBeNull();   // the problem does not stop the totals from showing
    }

    [Fact]
    public void No_problem_is_the_normal_case()
    {
        _link.Status = InHousehold();
        _link.Connect(true);
        var model = Model();

        model.Show();

        model.HasProblem.ShouldBeFalse();
        model.Problem.ShouldBeNull();
    }

    /// <summary>Review finding A6, task 0.8: the account's recovery code no longer working can matter with or without a
    /// household, so it follows the status either way.</summary>
    [Fact]
    public void Recovery_missing_follows_the_services_status_with_or_without_a_household()
    {
        _link.Status = InHousehold(recoveryMissing: true);
        _link.Connect(true);
        var model = Model();

        model.Show();

        model.RecoveryMissing.ShouldBeTrue();

        _link.Status = Statuses.Running() with
        {
            Household = new HouseholdStatus(null, "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null, RecoveryMissing: true),
        };
        model.Show();

        model.HasHousehold.ShouldBeFalse();
        model.RecoveryMissing.ShouldBeTrue();
    }

    [Fact]
    public void Make_a_new_recovery_code_asks_the_service_and_shows_a_failure()
    {
        _link.Status = InHousehold(recoveryMissing: true);
        _link.Connect(true);
        _link.HouseholdAnswer = new HouseholdOutcome(false, "Couldn't reach the service.");
        var model = Model();
        model.Show();

        model.MakeRecoveryCode.Execute(null);

        _link.HouseholdRequests.Single().ShouldBe("newRecoveryCode");
        model.RecoveryMessage.ShouldBe("Couldn't reach the service.");
    }

    /// <summary>Plan 0.9: this PC's join request ended unanswered or was refused; the page offers Ask again.</summary>
    [Fact]
    public void Can_ask_again_follows_the_services_status()
    {
        _link.Status = Statuses.Running() with
        {
            Household = new HouseholdStatus(null, "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null, CanAskAgain: true),
        };
        _link.Connect(true);
        var model = Model();

        model.Show();

        model.HasHousehold.ShouldBeFalse();
        model.CanAskAgain.ShouldBeTrue();
    }

    [Fact]
    public void Asking_again_sends_it_and_shows_a_failure()
    {
        _link.Status = Statuses.Running() with
        {
            Household = new HouseholdStatus(null, "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null, CanAskAgain: true),
        };
        _link.Connect(true);
        _link.HouseholdAnswer = new HouseholdOutcome(false, "Couldn't reach the service.");
        var model = Model();
        model.Show();

        model.AskAgain.Execute(null);

        _link.HouseholdRequests.Single().ShouldBe("askAgain");
        model.AskAgainMessage.ShouldBe("Couldn't reach the service.");
    }

    [Fact]
    public void Asking_again_successfully_re_reads_the_status_so_it_can_hide_once_the_service_says_so()
    {
        _link.Status = Statuses.Running() with
        {
            Household = new HouseholdStatus(null, "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null, CanAskAgain: true),
        };
        _link.Connect(true);
        var model = Model();
        model.Show();
        model.CanAskAgain.ShouldBeTrue();

        _link.Status = Statuses.Running() with { Household = new HouseholdStatus(null, "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null) };
        model.AskAgain.Execute(null);

        model.CanAskAgain.ShouldBeFalse();
        model.AskAgainMessage.ShouldBeNull();
    }

    [Fact]
    public void Each_pc_shows_its_name_kind_whether_its_this_pc_and_its_share_of_this_months_energy()
    {
        _link.Status = InHousehold("aaaa");
        _link.Connect(true);
        _history.Answer = _ => SnapshotWith(
            [
                // This PC has no "last synced" of its own to report (households design §2, review finding A9).
                new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now.AddDays(-30), null, null),
                new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now.AddDays(-10), null, Now.AddDays(-3)),
            ],
            [new DeviceEnergy("aaaa", 12.0), new DeviceEnergy("bbbb", 4.0)]);
        var model = Model();

        model.Show();

        model.Members.Count.ShouldBe(2);
        var mine = model.Members.Single(m => m.DeviceId == "aaaa");
        mine.Name.ShouldBe("Desktop-1");
        mine.Kind.ShouldBe("Desktop");
        mine.IsThisPc.ShouldBeTrue();
        mine.Energy.ShouldBe("12.0");
        mine.Share.ShouldBe(12.0 / 16.0, 1e-9); // its share of the month's 16 kWh, as the page labels it, not of the busiest PC's
        mine.Status.ShouldBe("");

        var theirs = model.Members.Single(m => m.DeviceId == "bbbb");
        theirs.IsThisPc.ShouldBeFalse();
        theirs.Energy.ShouldBe("4.00");
        theirs.Share.ShouldBe(4.0 / 16.0, 1e-9);
        model.Members.Sum(m => m.Share).ShouldBe(1.0, 1e-9, "the bars add up to the month");
        theirs.Status.ShouldBe("last seen 3 days ago");
    }

    /// <summary>Midnight's sidebar badges the Household item with the PCs waiting for approval, from the service's status.</summary>
    [Fact]
    public void The_pcs_waiting_for_approval_come_from_the_status_and_follow_it()
    {
        _link.Status = Statuses.Running() with
        {
            Household = new HouseholdStatus("hh1", "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null, PendingApprovals: 2),
        };
        _link.Connect(true);
        var model = Model();
        var raised = new List<string?>();
        model.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        model.PendingApprovals.ShouldBe(0);

        model.Show();

        model.PendingApprovals.ShouldBe(2);
        raised.ShouldContain(nameof(HouseholdViewModel.PendingApprovals));

        _link.Status = InHousehold();
        model.Refresh();
        model.PendingApprovals.ShouldBe(0);

        _link.Status = Statuses.Running() with { Household = null };
        model.Refresh();
        model.PendingApprovals.ShouldBe(0);
    }

    [Fact]
    public void A_pc_that_has_left_is_shown_as_left_however_long_ago_it_last_synced()
    {
        _link.Status = InHousehold();
        _link.Connect(true);
        _history.Answer = _ => SnapshotWith([new HouseholdMemberRow("cccc", "Old-PC", ChassisKind.Desktop, Now.AddDays(-90), Now.AddMinutes(-1), Now.AddMinutes(-30))]);
        var model = Model();

        model.Show();

        model.Members.Single().Status.ShouldBe("left");
    }

    [Fact]
    public void A_pc_that_has_never_synced_says_so()
    {
        _link.Status = InHousehold();
        _link.Connect(true);
        _history.Answer = _ => SnapshotWith([new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now, null, null)]);
        var model = Model();

        model.Show();

        model.Members.Single().Status.ShouldBe("not synced yet");
    }

    /// <summary>Plan AG: Aero's "Your PCs" gives another PC's watts as the mockup does, from what it drew awake in its
    /// newest hour; once that hour ended over two hours ago (rows come once an hour, up to half an hour late through the
    /// server) it has none, and the sidebar says it is offline.</summary>
    [Fact]
    public void Another_pcs_recent_watts_are_its_newest_hours_while_that_hour_is_recent()
    {
        _link.Status = InHousehold("aaaa");
        _link.Connect(true);
        var hour = new DateTimeOffset(2026, 9, 8, 13, 0, 0, TimeSpan.Zero);   // ended 32 minutes before now
        _history.Answer = _ => SnapshotWith(
            [
                new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now.AddDays(-30), null, null),
                new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now.AddDays(-10), null, Now.AddMinutes(-20)),
                new HouseholdMemberRow("cccc", "Study-PC", ChassisKind.Desktop, Now.AddDays(-10), null, Now.AddHours(-3)),
                new HouseholdMemberRow("dddd", "New-PC", ChassisKind.Desktop, Now.AddDays(-1), null, Now.AddMinutes(-5)),
            ]) with
            {
                Latest =
                [
                    new DeviceLatestHour("aaaa", hour, 150, 3600),
                    new DeviceLatestHour("bbbb", hour, 30.5, 1800),
                    new DeviceLatestHour("cccc", hour.AddHours(-2).AddMinutes(-1), 61, 3600),
                ],
            };
        var model = Model();

        model.Show();

        model.Members.Single(m => m.DeviceId == "bbbb").RecentWatts.ShouldBe(61);
        model.Members.Single(m => m.DeviceId == "cccc").RecentWatts.ShouldBeNull("its newest hour ended over two hours ago");
        model.Members.Single(m => m.DeviceId == "dddd").RecentWatts.ShouldBeNull("no hour of it yet");
        model.Members.Single(m => m.DeviceId == "aaaa").RecentWatts.ShouldBe(150, "this PC's too, though the sidebar shows its live watts");
    }

    [Fact]
    public void A_sync_just_under_a_day_old_still_reads_as_synced_not_last_seen()
    {
        _link.Status = InHousehold();
        _link.Connect(true);
        _history.Answer = _ => SnapshotWith([new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now, null, Now.AddHours(-23))]);
        var model = Model();

        model.Show();

        model.Members.Single().Status.ShouldBe("synced 23 hours ago");
    }

    [Fact]
    public void When_the_service_cannot_be_read_the_page_says_so_instead_of_showing_stale_totals()
    {
        _link.Status = InHousehold();
        _link.Connect(true);
        _history.Answer = _ => null;
        var model = Model();

        model.Show();

        model.HasHousehold.ShouldBeTrue();
        model.Message.ShouldBe("History can't be read right now. It comes back when the service is running.");
    }

    [Fact]
    public void Add_a_pc_asks_the_shell_to_open_the_window()
    {
        var model = Model();
        var raised = 0;
        model.AddPcRequested += () => raised++;

        model.AddPc.Execute(null);

        raised.ShouldBe(1);
    }

    [Fact]
    public void It_refreshes_every_minute_while_shown_and_stops_once_hidden()
    {
        _link.Status = InHousehold();
        _link.Connect(true);
        var model = Model();

        model.Show();
        _history.Reads.Count.ShouldBe(1);

        _clock.Advance(HouseholdViewModel.RefreshEvery);
        _history.Reads.Count.ShouldBe(2);

        model.Hide();
        _clock.Advance(HouseholdViewModel.RefreshEvery * 3);
        _history.Reads.Count.ShouldBe(2);
    }

    [Fact]
    public void The_name_box_follows_this_pcs_name_until_the_user_types_something_else()
    {
        _link.Status = InHousehold();
        _link.Connect(true);
        var model = Model();

        model.Show();
        model.NameInput.ShouldBe("Desktop-1");

        model.NameInput = "My desktop";                    // an unsaved edit
        _clock.Advance(HouseholdViewModel.RefreshEvery);    // a routine refresh must not clobber it
        model.NameInput.ShouldBe("My desktop");
    }

    [Fact]
    public void A_rename_from_elsewhere_still_updates_an_untouched_box()
    {
        _link.Status = InHousehold();
        _link.Connect(true);
        var model = Model();
        model.Show();

        _link.Status = InHousehold(name: "Renamed-elsewhere");
        _clock.Advance(HouseholdViewModel.RefreshEvery);

        model.NameInput.ShouldBe("Renamed-elsewhere");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Save_name_is_disabled_for_an_empty_name(string input)
    {
        var model = Model();
        model.NameInput = input;
        model.SaveName.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public void Save_name_is_disabled_past_forty_characters()
    {
        var model = Model();
        model.NameInput = new string('x', 41);
        model.SaveName.CanExecute(null).ShouldBeFalse();

        model.NameInput = new string('x', 40);
        model.SaveName.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public void Saving_a_name_sends_it_trimmed_and_reports_the_result()
    {
        _link.Connect(true);
        var model = Model();
        model.NameInput = "  Study PC  ";

        model.SaveName.Execute(null);

        _link.HouseholdRequests.Single().ShouldBe(("rename", "Study PC"));
        model.NameMessage.ShouldBeNull();
    }

    [Fact]
    public void A_refused_rename_shows_why()
    {
        _link.Connect(true);
        _link.HouseholdAnswer = new HouseholdOutcome(false, "Names are 1 to 40 characters.");
        var model = Model();
        model.NameInput = "Study PC";

        model.SaveName.Execute(null);

        model.NameMessage.ShouldBe("Names are 1 to 40 characters.");
    }

    [Fact]
    public void Removing_a_pc_asks_first_and_names_it()
    {
        _link.Status = InHousehold("aaaa");
        _link.Connect(true);
        _history.Answer = _ => SnapshotWith([
            new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now.AddDays(-30), null, Now),
            new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now.AddDays(-10), null, Now),
        ]);
        var model = Model();
        model.Show();
        var other = model.Members.Single(m => m.DeviceId == "bbbb");

        model.AskRemove.Execute(other);

        model.IsConfirming.ShouldBeTrue();
        model.ConfirmText.ShouldNotBeNull().ShouldContain("Laptop-2");
        _link.HouseholdRequests.ShouldBeEmpty();            // asked, not yet sent
    }

    [Fact]
    public void This_pc_cannot_be_asked_to_remove_itself()
    {
        _link.Status = InHousehold("aaaa");
        _link.Connect(true);
        _history.Answer = _ => SnapshotWith([new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now.AddDays(-30), null, Now)]);
        var model = Model();
        model.Show();
        var self = model.Members.Single();

        model.AskRemove.Execute(self);

        model.IsConfirming.ShouldBeFalse();
    }

    [Fact]
    public void Confirming_a_removal_sends_it_and_reads_the_list_again()
    {
        _link.Status = InHousehold("aaaa");
        _link.Connect(true);
        _history.Answer = _ => SnapshotWith([
            new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now.AddDays(-30), null, Now),
            new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now.AddDays(-10), null, Now),
        ]);
        var model = Model();
        model.Show();
        var readsBefore = _history.Reads.Count;
        model.AskRemove.Execute(model.Members.Single(m => m.DeviceId == "bbbb"));

        model.ConfirmPending.Execute(null);

        _link.HouseholdRequests.Single().ShouldBe(("remove", "bbbb"));
        model.IsConfirming.ShouldBeFalse();
        _history.Reads.Count.ShouldBeGreaterThan(readsBefore);
    }

    [Fact]
    public void Cancelling_a_removal_sends_nothing()
    {
        _link.Status = InHousehold("aaaa");
        _link.Connect(true);
        _history.Answer = _ => SnapshotWith([
            new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now.AddDays(-30), null, Now),
            new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now.AddDays(-10), null, Now),
        ]);
        var model = Model();
        model.Show();
        model.AskRemove.Execute(model.Members.Single(m => m.DeviceId == "bbbb"));

        model.CancelPending.Execute(null);

        model.IsConfirming.ShouldBeFalse();
        _link.HouseholdRequests.ShouldBeEmpty();
    }

    /// <summary>Task 0.8's removeOldRows: a left row offers Remove its rows instead of Remove, which is for a current
    /// member only.</summary>
    [Fact]
    public void A_left_member_offers_remove_its_rows_instead_of_remove()
    {
        _link.Status = InHousehold("aaaa");
        _link.Connect(true);
        _history.Answer = _ => SnapshotWith([
            new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now.AddDays(-30), null, Now),
            new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now.AddDays(-10), Now.AddDays(-2), Now.AddDays(-2)),
        ]);
        var model = Model();
        model.Show();

        var left = model.Members.Single(m => m.DeviceId == "bbbb");
        left.CanRemoveRows.ShouldBeTrue();
        left.CanRemove.ShouldBeFalse();
        var current = model.Members.Single(m => m.DeviceId == "aaaa");
        current.CanRemoveRows.ShouldBeFalse();
        current.CanRemove.ShouldBeFalse();   // this PC's own row: neither
    }

    [Fact]
    public void Asking_to_remove_a_left_members_rows_names_it_and_sends_removeoldrows_once_confirmed()
    {
        _link.Status = InHousehold("aaaa");
        _link.Connect(true);
        _history.Answer = _ => SnapshotWith([
            new HouseholdMemberRow("aaaa", "Desktop-1", ChassisKind.Desktop, Now.AddDays(-30), null, Now),
            new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now.AddDays(-10), Now.AddDays(-2), Now.AddDays(-2)),
        ]);
        var model = Model();
        model.Show();
        var left = model.Members.Single(m => m.DeviceId == "bbbb");

        model.AskRemove.Execute(left);

        model.IsConfirming.ShouldBeTrue();
        model.ConfirmText.ShouldNotBeNull().ShouldContain("Laptop-2");
        _link.HouseholdRequests.ShouldBeEmpty();               // asked, not yet sent

        model.ConfirmPending.Execute(null);

        _link.HouseholdRequests.Single().ShouldBe(("removeOldRows", "bbbb"));
        model.IsConfirming.ShouldBeFalse();
    }

    /// <summary>Task 0.8's removeOldRows with no device named: with no household but old rows on file, this deletes
    /// every left PC's rows.</summary>
    [Fact]
    public void With_no_household_removing_the_old_households_rows_names_no_device()
    {
        _link.Status = Statuses.Running() with { Household = new HouseholdStatus(null, "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null) };
        _link.Connect(true);
        _history.Answer = _ => FakeHouseholdHistory.Empty with
        {
            Members = [new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now.AddDays(-10), Now.AddDays(-2), Now.AddDays(-2))],
        };
        var model = Model();
        model.Show();
        model.HasOldRows.ShouldBeTrue();

        model.AskRemoveAllOldRows.Execute(null);

        model.IsConfirming.ShouldBeTrue();
        _link.HouseholdRequests.ShouldBeEmpty();               // asked, not yet sent

        model.ConfirmPending.Execute(null);

        _link.HouseholdRequests.Single().ShouldBe(("removeOldRows", (string?)null));
        model.IsConfirming.ShouldBeFalse();
    }

    [Fact]
    public void A_failed_rows_removal_shows_the_message()
    {
        _link.Status = Statuses.Running() with { Household = new HouseholdStatus(null, "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null) };
        _link.Connect(true);
        _history.Answer = _ => FakeHouseholdHistory.Empty with
        {
            Members = [new HouseholdMemberRow("bbbb", "Laptop-2", ChassisKind.Laptop, Now.AddDays(-10), Now.AddDays(-2), Now.AddDays(-2))],
        };
        _link.HouseholdAnswer = new HouseholdOutcome(false, "Couldn't reach the service.");
        var model = Model();
        model.Show();

        model.AskRemoveAllOldRows.Execute(null);
        model.ConfirmPending.Execute(null);

        model.ActionMessage.ShouldBe("Couldn't reach the service.");
    }

    [Fact]
    public void Leaving_asks_first_then_sends_it_once_confirmed()
    {
        _link.Status = InHousehold();
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.AskLeave.Execute(null);
        model.IsConfirming.ShouldBeTrue();
        model.ConfirmText.ShouldNotBeNull().ShouldContain("Leave");
        _link.HouseholdRequests.ShouldBeEmpty();

        model.ConfirmPending.Execute(null);

        _link.HouseholdRequests.Single().ShouldBe("leave");
        model.IsConfirming.ShouldBeFalse();
    }

    [Fact]
    public void A_refused_leave_shows_why_and_stops_confirming()
    {
        _link.Status = InHousehold();
        _link.Connect(true);
        _link.HouseholdAnswer = new HouseholdOutcome(false, "The service didn't answer, so the change may not have been made.");
        var model = Model();
        model.Show();

        model.AskLeave.Execute(null);
        model.ConfirmPending.Execute(null);

        model.IsConfirming.ShouldBeFalse();
        model.ActionMessage.ShouldBe("The service didn't answer, so the change may not have been made.");
    }

    private static ServiceStatus OnNetwork(NetworkCategory? network) => Statuses.Running() with
    {
        Household = new HouseholdStatus(null, "aaaa", "Desktop-1", ChassisKind.Desktop, true, [], null, Network: network),
    };

    /// <summary>Households design §3: Windows sets home Wi-Fi to Public by default, and there this PC is found only while
    /// the page is open, so the page says to keep it open on both PCs, and opens Windows' network settings, never changing
    /// the network's category itself.</summary>
    [Fact]
    public void On_a_public_network_the_page_says_so_and_opens_windows_network_settings()
    {
        _link.Status = OnNetwork(NetworkCategory.Public);
        _link.Connect(true);
        var opened = new List<Uri>();
        var model = new HouseholdViewModel(
            _link, _history, UiThreads.Inline, _clock, TimeZoneInfo.Utc, English, FakeAccount.Model(_link), opened.Add);

        model.Show();

        model.IsPublicNetwork.ShouldBeTrue();
        HouseholdViewModel.PublicNetworkNote.ShouldBe(
            "This Wi-Fi is set to Public in Windows. Keep this page open on both PCs while you add one.");
        model.OpenNetworkSettings.Execute(null);
        opened.ShouldHaveSingleItem().OriginalString.ShouldBe("ms-settings:network-status");
    }

    [Theory]
    [InlineData(NetworkCategory.Private)]
    [InlineData(NetworkCategory.None)]
    [InlineData(null)]
    public void On_any_other_network_or_with_an_older_service_the_page_says_nothing_about_it(NetworkCategory? network)
    {
        _link.Status = OnNetwork(network);
        _link.Connect(true);
        var model = Model();

        model.Show();

        model.IsPublicNetwork.ShouldBeFalse();
    }

    /// <summary>Households design §3: the pairing window stays open while the page shows and for 15 minutes after, so the
    /// App tells the service as the page shows, every minute while it shows, and once more as it hides.</summary>
    [Fact]
    public void While_the_page_shows_it_keeps_the_pairing_window_open_and_says_so_once_more_as_it_hides()
    {
        _link.Status = OnNetwork(NetworkCategory.Public);
        _link.Connect(true);
        var model = Model();

        model.Show();
        _link.PairingWindowCalls.ShouldBe(1);

        _clock.Advance(HouseholdViewModel.RefreshEvery);
        _link.PairingWindowCalls.ShouldBe(2);

        model.Hide();
        _link.PairingWindowCalls.ShouldBe(3);

        model.Hide();                                                       // every other page hides it again: nothing more
        _clock.Advance(HouseholdViewModel.RefreshEvery);
        _link.PairingWindowCalls.ShouldBe(3);
        _link.HouseholdRequests.ShouldBeEmpty();
    }

    [Fact]
    public void An_older_service_that_says_nothing_of_the_network_is_never_sent_the_pairing_window()
    {
        _link.Status = OnNetwork(null);
        _link.Connect(true);
        var model = Model();

        model.Show();
        _clock.Advance(HouseholdViewModel.RefreshEvery);
        model.Hide();

        _link.PairingWindowCalls.ShouldBe(0);
    }
}
