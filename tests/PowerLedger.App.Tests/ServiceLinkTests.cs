using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;
using PowerLedger.Contracts;
using Shouldly;

namespace PowerLedger.App.Tests;

public sealed class ServiceLinkTests : IAsyncLifetime
{
    private readonly string _name = $"PowerLedger.app-test.{Guid.NewGuid():N}";
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UnixEpoch);
    private readonly ConcurrentQueue<ReadingFrame> _frames = new();
    private readonly ConcurrentQueue<bool> _changes = new();
    private readonly FakeService _service;
    private readonly PipeServiceLink _link;

    /// <summary>The first message through the pipe protocol in a process builds the generated JSON metadata for every
    /// message type and compiles it: 0.6 to 2.3 s in a fresh process, and 1.4 to 3.4 s of the first test's connection
    /// inside a full run under load (measured 2026-09-24), which once outlasted <see cref="WaitFor"/>'s window. It is paid
    /// here, once, before any test's clock starts; a warm connection takes 15 to 50 ms.</summary>
    static ServiceLinkTests()
    {
        var line = PipeProtocol.Serialize(new SubscribeRequest(0));
        PipeProtocol.Deserialize(line.AsSpan(0, line.Length - 1));
    }

    public ServiceLinkTests()
    {
        _service = new FakeService(_name);
        _link = new PipeServiceLink(_name, new FixedIdle(42, foreground: 4242), _clock, new TrustAnyServer());
        _link.FrameReceived += _frames.Enqueue;
        _link.ConnectionChanged += _changes.Enqueue;
    }

    public async Task InitializeAsync()
    {
        _service.Start();
        _link.Start();
        await WaitFor.True(() => _link.IsConnected);
    }

    public async Task DisposeAsync()
    {
        await _link.DisposeAsync();
        await _service.DisposeAsync();
    }

    [Fact]
    public async Task Once_connected_the_link_has_subscribed_and_passes_frames_on()
    {
        _service.Requests.OfType<SubscribeRequest>().Count().ShouldBe(1);
        await _service.PushAsync(Frames.At(DateTimeOffset.UnixEpoch, totalW: 12));
        await WaitFor.True(() => !_frames.IsEmpty);
        _frames.Single().TotalW.ShouldBe(12);
        _changes.ToArray().ShouldBe(new[] { true });
    }

    [Fact]
    public async Task Browsing_and_household_requests_reach_the_service_and_come_back()
    {
        _service.FoundPcs = [new FoundPc("inst-1", "Laptop-2", InThisHousehold: false)];
        _service.HouseholdCode = "K7QM-2XHD-9PW4-R8TA";

        (await _link.BrowsePcsAsync()).Pcs.ShouldBe(_service.FoundPcs);

        var added = await _link.AddPcAsync("inst-1");
        added.ShouldBe(new HouseholdOutcome(true, "Done."));
        _service.Requests.OfType<AddPcRequest>().Single().InstanceId.ShouldBe("inst-1");

        var code = await _link.StartCodePairingAsync();
        code.ShouldBe(new HouseholdOutcome(true, "Here's your code.", "K7QM-2XHD-9PW4-R8TA"));

        var joined = await _link.JoinByCodeAsync("K7QM-2XHD-9PW4-R8TA");
        joined.ShouldBe(new HouseholdOutcome(true, "Done."));
        _service.Requests.OfType<JoinByCodeRequest>().Single().Code.ShouldBe("K7QM-2XHD-9PW4-R8TA");
    }

    [Fact]
    public async Task A_household_refusal_comes_back_in_the_services_words()
    {
        _service.Refuse = "This household already has 16 PCs.";
        (await _link.AddPcAsync("inst-1")).ShouldBe(new HouseholdOutcome(false, "This household already has 16 PCs."));
    }

    /// <summary>Service gap: a browse the service refuses, such as on Windows too old for network discovery, used to
    /// come back as an ErrorReply the link turned into a bare null, dropping the reason.</summary>
    [Fact]
    public async Task A_browse_refusal_comes_back_in_the_services_words_too()
    {
        _service.Refuse = "Finding PCs on the network needs Windows 10 version 1903 or later.";
        var result = await _link.BrowsePcsAsync();
        result.Pcs.ShouldBeNull();
        result.Error.ShouldBe("Finding PCs on the network needs Windows 10 version 1903 or later.");
    }

    /// <summary>Plan AG: finding smart plugs and reading one go over the real pipe and come back as what the service said.</summary>
    [Fact]
    public async Task Smart_plugs_are_found_and_read_over_the_pipe()
    {
        _service.FoundPlugs = [new FoundPlug(PlugKind.Shelly, "192.168.1.40", "PC plug", "Shelly Plus Plug S", 63.2)];
        var plug = new PlugSettings { Kind = PlugKind.Shelly, Address = "192.168.1.40" };

        (await _link.FindPlugsAsync(null)).ShouldBe(new FoundPlugsOutcome(_service.FoundPlugs, null), new FoundPlugsComparer());
        (await _link.ReadPlugAsync(plug)).ShouldBe(new PlugOutcome(true, "", 63.2, "PC plug"));
        _service.Requests.OfType<ReadPlugRequest>().Single().Plug.ShouldBe(plug);
        _service.FoundPlugs = [];
        (await _link.FindPlugsAsync("192.168.1.41")).Message.ShouldBe("No plug answered.");
        _service.Requests.OfType<FindPlugsRequest>().Last().Address.ShouldBe("192.168.1.41");
    }

    private sealed class FoundPlugsComparer : IEqualityComparer<FoundPlugsOutcome>
    {
        public bool Equals(FoundPlugsOutcome? x, FoundPlugsOutcome? y)
            => x is not null && y is not null && x.Message == y.Message && x.Plugs.SequenceEqual(y.Plugs);

        public int GetHashCode(FoundPlugsOutcome obj) => obj.Plugs.Count;
    }

    /// <summary>Plan 0.9: AskAgainRequest answers as an ordinary HouseholdReply, over the real pipe, the same as every
    /// other household request — including a refusal such as not being signed in.</summary>
    [Fact]
    public async Task Ask_again_answers_as_a_household_reply_with_the_services_words()
    {
        _service.Refuse = "Sign in first to ask to join your household.";
        (await _link.AskAgainAsync()).ShouldBe(new HouseholdOutcome(false, "Sign in first to ask to join your household."));
    }

    /// <summary>Households design §3: the Household page's pairing window signal answers as an ordinary HouseholdReply
    /// over the real pipe, and a refusal, such as from another user's session, in the service's words.</summary>
    [Fact]
    public async Task The_pairing_window_answers_as_a_household_reply()
    {
        (await _link.OpenPairingWindowAsync()).Ok.ShouldBeTrue();
        _service.Requests.OfType<PairingWindowRequest>().ShouldHaveSingleItem();

        _service.Refuse = "Only the PC's own screen can change its household.";
        (await _link.OpenPairingWindowAsync()).ShouldBe(new HouseholdOutcome(false, "Only the PC's own screen can change its household."));
    }

    /// <summary>Service round, review: any request can now come back with an oversized-reply ErrorReply — shown as a
    /// message, never a crash.</summary>
    [Fact]
    public async Task An_answer_too_large_to_send_comes_back_as_a_message_not_a_crash()
    {
        _service.Refuse = "The answer was too large to send.";
        (await _link.AddPcAsync("inst-1")).ShouldBe(new HouseholdOutcome(false, "The answer was too large to send."));
    }

    [Fact]
    public async Task A_pushed_household_notice_reaches_the_app_without_closing_the_connection()
    {
        var notices = new ConcurrentQueue<HouseholdNotice>();
        _link.HouseholdNoticeReceived += notices.Enqueue;

        var notice = new HouseholdNotice(NoticeKind.JoinPrompt, "p1", "Join Desktop-7's household?", "Desktop-7", "482 913", DateTimeOffset.UnixEpoch.AddMinutes(2));
        await _service.PushAsync(notice);

        await WaitFor.True(() => !notices.IsEmpty);
        notices.Single().ShouldBe(notice);
        // The pipe reader kept running rather than treating the notice as an unknown message and closing: a normal
        // request still gets an answer, and no spurious disconnect was recorded.
        (await _link.GetStatusAsync()).ShouldNotBeNull();
        _changes.ToArray().ShouldBe(new[] { true });
    }

    /// <summary>A server that failed the installed-service check is never trusted with a household notice either
    /// (Plan N review finding A8), the same as it is never sent a household request.</summary>
    [Fact]
    public async Task A_pushed_household_notice_from_a_server_that_failed_the_check_is_ignored()
    {
        var name = $"PowerLedger.app-test.{Guid.NewGuid():N}";
        await using var service = new FakeService(name);
        await using var checkedLink = new PipeServiceLink(name, new FixedIdle(0), _clock, new RefuseAll());
        var notices = new ConcurrentQueue<HouseholdNotice>();
        checkedLink.HouseholdNoticeReceived += notices.Enqueue;
        service.Start();
        checkedLink.Start();
        await WaitFor.True(() => checkedLink.IsConnected);

        await service.PushAsync(new HouseholdNotice(NoticeKind.Info, null, "A PC was removed.", null, null, null));

        await Task.Delay(50);   // give a wrongly-delivered notice a chance to arrive
        notices.ShouldBeEmpty();
    }

    [Fact]
    public async Task Status_and_settings_come_back_for_the_request_that_asked()
    {
        (await _link.GetStatusAsync()).ShouldNotBeNull().Version.ShouldBe("0.1.0+b688a18");
        (await _link.GetSettingsAsync()).ShouldBe(ServiceSettings.Default);
    }

    [Fact]
    public async Task Idle_time_is_reported_on_connecting_and_every_fifteen_seconds_while_no_window_shows()
    {
        // Perf review P13: the service keeps a report for 30 s, so a hidden App reports a third as often.
        int Reports() => _service.Requests.OfType<ReportActivityRequest>().Count();
        await WaitFor.True(() => Reports() == 1);
        _service.Requests.OfType<ReportActivityRequest>().Single().IdleSeconds.ShouldBe(42);

        _clock.Advance(PipeServiceLink.ActivityEvery);
        await Task.Delay(100);   // a report wrongly sent has the time to arrive
        Reports().ShouldBe(1);

        _clock.Advance(PipeServiceLink.HiddenActivityEvery - PipeServiceLink.ActivityEvery);
        await WaitFor.True(() => Reports() == 2);
    }

    [Fact]
    public async Task A_window_showing_reports_idle_time_at_once_and_then_every_five_seconds()
    {
        int Reports() => _service.Requests.OfType<ReportActivityRequest>().Count();
        await WaitFor.True(() => Reports() == 1);

        _link.ReportWindow(true, onScreen: true);
        await WaitFor.True(() => Reports() == 2);

        _clock.Advance(PipeServiceLink.ActivityEvery);
        await WaitFor.True(() => Reports() == 3);
    }

    [Fact]
    public async Task When_the_service_goes_away_the_link_says_so_and_comes_back_by_itself()
    {
        await _service.StopAsync();
        await WaitFor.True(() => !_link.IsConnected);
        (await _link.GetStatusAsync()).ShouldBeNull();

        _service.Start();
        await WaitFor.True(() =>
        {
            _clock.Advance(TimeSpan.FromSeconds(1));   // lets the backoff run out, however far it has got
            return _link.IsConnected;
        });
        _changes.ToArray().ShouldBe(new[] { true, false, true });
        _service.Requests.OfType<SubscribeRequest>().Count().ShouldBe(2);
    }

    [Fact]
    public async Task The_activity_report_names_the_process_whose_window_is_in_front()
    {
        await WaitFor.True(() => _service.Requests.OfType<ReportActivityRequest>().Any());
        _service.Requests.OfType<ReportActivityRequest>().First().ForegroundPid.ShouldBe(4242u);
    }

    private sealed class FixedIdle(double seconds, uint? foreground = null) : IIdleSource
    {
        public double IdleSeconds() => seconds;

        public uint? ForegroundProcessId() => foreground;
    }

    [Fact]
    public async Task Settings_a_tariff_and_a_reset_reach_the_service()
    {
        var settings = ServiceSettings.Default with { IdleThresholdSeconds = 600 };
        (await _link.SetSettingsAsync(settings)).ShouldBe(WriteResult.Done);
        (await _link.SetTariffAsync(0.17m, "USD", null)).ShouldBe(WriteResult.Done);
        (await _link.ResetCalibrationAsync()).ShouldBe(WriteResult.Done);

        _service.Requests.OfType<SetSettingsRequest>().Single().Settings.ShouldBe(settings);
        var tariff = _service.Requests.OfType<SetTariffRequest>().Single();
        (tariff.PricePerKwh, tariff.Currency, tariff.EffectiveFrom).ShouldBe((0.17m, "USD", (DateTimeOffset?)null));
        _service.Requests.OfType<ResetCalibrationRequest>().Count().ShouldBe(1);
    }

    [Fact]
    public async Task Brightness_power_states_and_display_settings_reach_the_service()
    {
        MonitorBrightness[] monitors = [new() { Instance = Statuses.Dell.Instance, Brightness = 0.6 }, new() { Instance = Statuses.Aoc.Instance, Brightness = 0.35 }];
        MonitorPowerReading[] power = [new() { Instance = Statuses.Dell.Instance, State = MonitorPowerState.On }, new() { Instance = Statuses.Aoc.Instance, State = MonitorPowerState.Off }];
        MonitorDisplayReading[] displays = [new() { Instance = Statuses.Dell.Instance, RefreshHz = 143.998, Hdr = true }, new() { Instance = Statuses.Aoc.Instance, RefreshHz = 60 }];

        (await _link.ReportBrightnessAsync(monitors, power, displays)).ShouldBe(WriteResult.Done);

        var report = _service.Requests.OfType<ReportBrightnessRequest>().Single();
        report.Monitors.ShouldBe(monitors);
        report.Power.ShouldNotBeNull().ShouldBe(power);
        report.Displays.ShouldNotBeNull().ShouldBe(displays);
    }

    [Fact]
    public async Task A_refusal_comes_back_in_the_services_words()
    {
        _service.Refuse = "The idle threshold must be between 60 and 1800 seconds.";
        var result = await _link.SetSettingsAsync(ServiceSettings.Default);
        result.Succeeded.ShouldBeFalse();
        result.Problem.ShouldBe("The idle threshold must be between 60 and 1800 seconds.");
    }

    [Fact]
    public async Task A_server_that_fails_the_check_is_sent_nothing()
    {
        var name = $"PowerLedger.app-test.{Guid.NewGuid():N}";
        await using var service = new FakeService(name);
        await using var checkedLink = new PipeServiceLink(name, new FixedIdle(0), _clock, new RefuseAll());
        service.Start();
        checkedLink.Start();
        await WaitFor.True(() => checkedLink.IsConnected);

        (await checkedLink.SetTariffAsync(0.2m, "EUR", null)).Problem.ShouldBe(RefuseAll.Reason);
        (await checkedLink.ReportBrightnessAsync([new MonitorBrightness { Instance = Statuses.Dell.Instance, Brightness = 0.6 }], [], [])).Problem.ShouldBe(RefuseAll.Reason);
        (await checkedLink.AddPcAsync("inst-1")).Message.ShouldBe(RefuseAll.Reason);
        (await checkedLink.BrowsePcsAsync()).Error.ShouldBe(RefuseAll.Reason);
        service.Requests.OfType<SetTariffRequest>().ShouldBeEmpty();
        service.Requests.OfType<ReportBrightnessRequest>().ShouldBeEmpty();
        service.Requests.OfType<AddPcRequest>().ShouldBeEmpty();
        service.Requests.OfType<BrowsePcsRequest>().ShouldBeEmpty();
    }

    [Fact]
    public async Task Nothing_is_changed_while_the_service_is_away()
    {
        await using var alone = new PipeServiceLink($"PowerLedger.nobody.{Guid.NewGuid():N}", new FixedIdle(0), _clock, new TrustAnyServer());
        (await alone.ResetCalibrationAsync()).ShouldBe(WriteResult.NotConnected);
        (await alone.SetConsentAsync(Consent.Unanswered)).ShouldBe(SharingOutcome.NotConnected);
        (await alone.AddPcAsync("inst-1")).ShouldBe(HouseholdOutcome.NotConnected);
        (await alone.BrowsePcsAsync()).Pcs.ShouldBeNull();
    }

    [Fact]
    public async Task Consent_usage_and_crash_reports_reach_the_service()
    {
        var consent = new Consent(ConsentText.Version, true, true, true, true);
        var counts = new UsageCounts("2026-09-24", 1, new Dictionary<string, int> { ["now"] = 2 }, new Dictionary<string, int>(), 0, 0, 3, "dark", "en-US");
        var crash = new CrashReport(DateTimeOffset.UnixEpoch, "app", "0.6.0", ["System.Exception"], "boom", "at X").Trimmed();
        _service.Status = Statuses.Running() with { Updates = ServiceUpdates };   // a service as new as the App

        (await _link.SetConsentAsync(consent)).ShouldBe(new SharingOutcome(true, "Saved."));
        (await _link.ReportUsageAsync(counts)).ShouldBe(WriteResult.Done);
        (await _link.ReportCrashAsync(crash)).ShouldBe(WriteResult.Done);

        _service.Requests.OfType<SetConsentRequest>().Single().Consent.ShouldBe(consent);
        var sent = _service.Requests.OfType<ReportUsageRequest>().Single().Counts;
        (sent.Day, sent.AppOpens, sent.DaysSinceFirstRun, sent.Theme, sent.Language).ShouldBe((counts.Day, counts.AppOpens, counts.DaysSinceFirstRun, counts.Theme, counts.Language));
        sent.Pages.ShouldBe(counts.Pages);
        var gotCrash = _service.Requests.OfType<ReportCrashRequest>().Single().Crash;
        (gotCrash.At, gotCrash.Component, gotCrash.Version, gotCrash.Message, gotCrash.Stack).ShouldBe((crash.At, crash.Component, crash.Version, crash.Message, crash.Stack));
        gotCrash.Types.ShouldBe(crash.Types);
    }

    /// <summary>A 0.8 service knows consent versions up to 1 and refuses a 2, so the App answers it under version 1, which
    /// is what that service does anyway: a day at a time, and no history.</summary>
    [Fact]
    public async Task An_older_service_is_sent_the_choices_under_consent_version_1()
    {
        var (service, link) = await Connect(updates: null);
        await using (service)
        await using (link)
        {
            (await link.SetConsentAsync(new Consent(ConsentText.Version, true, false, true, true))).ShouldBe(new SharingOutcome(true, "Saved."));
            service.Requests.OfType<SetConsentRequest>().Single().Consent.ShouldBe(new Consent(1, true, false, true, true));
        }
    }

    [Fact]
    public async Task Preview_send_now_and_delete_reach_the_service_and_answer_in_words()
    {
        _service.PreviewPath = @"C:\ProgramData\PowerLedger\Sent\preview.json";

        (await _link.PreviewUploadAsync()).ShouldBe(new SharingOutcome(true, "Written.", _service.PreviewPath));
        (await _link.SendNowAsync()).ShouldBe(new SharingOutcome(true, "Sent."));
        (await _link.DeleteMyDataAsync()).ShouldBe(new SharingOutcome(true, "Your data has been deleted from the server."));

        _service.Requests.OfType<PreviewUploadRequest>().Count().ShouldBe(1);
        _service.Requests.OfType<SendNowRequest>().Count().ShouldBe(1);
        _service.Requests.OfType<DeleteMyDataRequest>().Count().ShouldBe(1);
    }

    /// <summary>The service serves one request at a time per pipe connection, and its own reply timeout starts when it
    /// queues a request; a second slow sharing request written while the first is still outstanding could be carried out
    /// after the App has already given up on it (finding 6). The App must wait for one to answer before writing the
    /// next.</summary>
    /// <summary>A sharing request still waiting when the App exits is let go by the link's shutdown and finishes after it;
    /// letting its turn go then must not throw, or a crash report would be written for an ordinary exit.</summary>
    [Fact]
    public async Task A_sharing_request_still_waiting_when_the_link_shuts_down_finishes_without_throwing()
    {
        _service.HoldReplyTo = request => request is SendNowRequest;
        var waiting = _link.SendNowAsync();
        var queued = _link.DeleteMyDataAsync();                          // waiting its turn behind the first
        await WaitFor.True(() => _service.Requests.OfType<SendNowRequest>().Any());

        await _link.DisposeAsync();

        await Should.NotThrowAsync(async () => await waiting);
        await Should.NotThrowAsync(async () => await queued);
    }

    [Fact]
    public async Task A_second_sharing_request_is_not_written_until_the_first_has_answered()
    {
        _service.HoldReplyTo = request => request is SendNowRequest;

        var first = _link.SendNowAsync();
        await WaitFor.True(() => _service.Requests.OfType<SendNowRequest>().Any());   // the first reached the service

        var second = _link.DeleteMyDataAsync();
        await Task.Delay(300);   // give the App every chance to write the second, if it does not wait for the first
        _service.Requests.OfType<DeleteMyDataRequest>().ShouldBeEmpty();   // still waiting behind the unanswered first
        second.IsCompleted.ShouldBeFalse();

        _service.ReleaseHeldReplies();

        (await first).ShouldBe(new SharingOutcome(true, "Sent."));
        (await second).ShouldBe(new SharingOutcome(true, "Your data has been deleted from the server."));
        _service.Requests.OfType<DeleteMyDataRequest>().Count().ShouldBe(1);
    }

    [Fact]
    public async Task A_sharing_refusal_comes_back_in_the_services_words()
    {
        _service.Refuse = "Sharing detailed data needs Hardware and power turned on.";
        (await _link.SetConsentAsync(new Consent(ConsentText.Version, false, false, false, true)))
            .ShouldBe(new SharingOutcome(false, "Sharing detailed data needs Hardware and power turned on."));
    }

    private static readonly UpdateStatus ServiceUpdates = new(ServiceInstalls: true, Stage: null, MinVersion: null, UpdateRequired: false);

    /// <summary>A link to a service of its own, which reports <paramref name="updates"/> in its status.</summary>
    private async Task<(FakeService Service, PipeServiceLink Link)> Connect(UpdateStatus? updates, IServerCheck? check = null)
    {
        var name = $"PowerLedger.app-test.{Guid.NewGuid():N}";
        var service = new FakeService(name) { Status = Statuses.Running() with { Updates = updates } };
        var link = new PipeServiceLink(name, new FixedIdle(0), _clock, check ?? new TrustAnyServer());
        service.Start();
        link.Start();
        await WaitFor.True(() => link.IsConnected);
        return (service, link);
    }

    [Fact]
    public async Task A_service_that_handles_updates_hears_the_window_state_on_connect_and_on_each_change()
    {
        var (service, link) = await Connect(ServiceUpdates);
        await using (service)
        await using (link)
        {
            await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Any());
            service.Requests.OfType<UiStateRequest>().Single().WindowVisible.ShouldBeFalse();

            link.ReportWindow(true, onScreen: true);
            await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Count() == 2);
            service.Requests.OfType<UiStateRequest>().Last().WindowVisible.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task A_minimised_window_holds_an_update_but_the_service_hears_nobody_watches_unless_the_overlay_shows()
    {
        var (service, link) = await Connect(ServiceUpdates);
        await using (service)
        await using (link)
        {
            await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Any());
            service.Requests.OfType<UiStateRequest>().Single().Watching.ShouldBe(false);

            link.ReportWindow(true, onScreen: false);   // minimised
            await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Count() == 2);
            var last = service.Requests.OfType<UiStateRequest>().Last();
            (last.WindowVisible, last.Watching).ShouldBe((true, false));

            link.ReportOverlay(true);
            await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Count() == 3);
            service.Requests.OfType<UiStateRequest>().Last().Watching.ShouldBe(true);
            link.ReportOverlay(false);
            await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Count() == 4);
            service.Requests.OfType<UiStateRequest>().Last().Watching.ShouldBe(false);
            link.ReportWindow(true, onScreen: true);
            await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Count() == 5);
            last = service.Requests.OfType<UiStateRequest>().Last();
            (last.WindowVisible, last.Watching).ShouldBe((true, true));
        }
    }

    [Fact]
    public async Task The_overlays_state_goes_with_the_windows_and_only_a_change_is_sent()
    {
        var (service, link) = await Connect(ServiceUpdates);
        await using (service)
        await using (link)
        {
            await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Any());
            service.Requests.OfType<UiStateRequest>().Single().OverlayVisible.ShouldBeFalse();

            link.ReportOverlay(true);
            await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Count() == 2);
            var last = service.Requests.OfType<UiStateRequest>().Last();
            (last.WindowVisible, last.OverlayVisible).ShouldBe((false, true));
            link.ReportOverlay(true);
            link.ReportWindow(true, onScreen: true);
            await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Count() == 3);
            last = service.Requests.OfType<UiStateRequest>().Last();
            (last.WindowVisible, last.OverlayVisible).ShouldBe((true, true));
        }
    }

    [Fact]
    public async Task The_window_state_set_before_connecting_is_the_one_sent()
    {
        var name = $"PowerLedger.app-test.{Guid.NewGuid():N}";
        await using var service = new FakeService(name) { Status = Statuses.Running() with { Updates = ServiceUpdates } };
        await using var link = new PipeServiceLink(name, new FixedIdle(0), _clock, new TrustAnyServer());
        link.ReportWindow(true, onScreen: true);
        service.Start();
        link.Start();
        await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Any());
        service.Requests.OfType<UiStateRequest>().Single().WindowVisible.ShouldBeTrue();
    }

    [Fact]
    public async Task A_service_still_starting_is_asked_again_until_it_says_it_handles_updates_and_then_hears_the_window_state()
    {
        var name = $"PowerLedger.app-test.{Guid.NewGuid():N}";
        await using var service = new FakeService(name) { StatusError = "The service is still starting." };
        await using var link = new PipeServiceLink(name, new FixedIdle(0), _clock, new TrustAnyServer());
        link.ReportWindow(true, onScreen: true);
        service.Start();
        link.Start();
        await WaitFor.True(() => service.Requests.OfType<GetStatusRequest>().Any());

        service.Status = Statuses.Running() with { Updates = null };   // running, but its updater hasn't said yet
        service.StatusError = null;
        await WaitFor.True(() =>
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            return service.Requests.OfType<GetStatusRequest>().Count() >= 2;
        });
        service.Requests.OfType<UiStateRequest>().ShouldBeEmpty();

        service.Status = Statuses.Running() with { Updates = ServiceUpdates };
        await WaitFor.True(() =>
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            return service.Requests.OfType<UiStateRequest>().Any();
        }, timeoutMs: 10_000);
        service.Requests.OfType<UiStateRequest>().Single().WindowVisible.ShouldBeTrue();
        (await link.UpdateNowAsync()).ShouldBe(WriteResult.Done);
    }

    /// <summary>Plan AC review: a service counts a subscriber that has said nothing of its windows as watching for 15 seconds
    /// (its SilentGrace), so the first asks all come inside them, and a service from before Plan Q, which never says it
    /// handles updates, is not asked every minute for ever: the asks end once a service still starting would long have said.</summary>
    [Fact]
    public async Task A_service_is_asked_soon_within_its_grace_and_not_for_ever()
    {
        PipeServiceLink.LearnUpdatesBackoff.Take(4).Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait).ShouldBeLessThan(TimeSpan.FromSeconds(15));
        PipeServiceLink.LearnUpdatesBackoff.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait).ShouldBeGreaterThan(TimeSpan.FromMinutes(2));

        var (service, link) = await Connect(updates: null);
        await using (service)
        await using (link)
        {
            int Asked() => service.Requests.OfType<GetStatusRequest>().Count();
            await WaitFor.True(() => Asked() == 1);
            for (var advance = 0; advance < PipeServiceLink.LearnUpdatesBackoff.Length + 5; advance++)
            {
                var before = Asked();
                _clock.Advance(TimeSpan.FromMinutes(1));
                for (var waited = 0; waited < 50 && Asked() == before; waited++) await Task.Delay(10);
            }
            Asked().ShouldBe(PipeServiceLink.LearnUpdatesBackoff.Length + 1);
        }
    }

    [Fact]
    public async Task An_older_service_is_never_sent_the_window_state_or_update_now()
    {
        var (service, link) = await Connect(updates: null);
        await using (service)
        await using (link)
        {
            link.ReportWindow(true, onScreen: true);
            (await link.UpdateNowAsync()).Succeeded.ShouldBeFalse();
            await Task.Delay(100);   // give a wrongly-sent request a chance to arrive
            service.Requests.OfType<UiStateRequest>().ShouldBeEmpty();
            service.Requests.OfType<UpdateNowRequest>().ShouldBeEmpty();
            link.IsConnected.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task A_server_that_failed_the_check_is_never_sent_the_window_state()
    {
        var (service, link) = await Connect(ServiceUpdates, new RefuseAll());
        await using (service)
        await using (link)
        {
            link.ReportWindow(true, onScreen: true);
            await Task.Delay(100);
            service.Requests.OfType<UiStateRequest>().ShouldBeEmpty();
            (await link.UpdateNowAsync()).ShouldBe(new WriteResult(RefuseAll.Reason));
        }
    }

    [Fact]
    public async Task Update_now_reaches_a_service_that_handles_updates()
    {
        var (service, link) = await Connect(ServiceUpdates);
        await using (service)
        await using (link)
        {
            await WaitFor.True(() => service.Requests.OfType<UiStateRequest>().Any());   // it knows the service takes it
            (await link.UpdateNowAsync()).ShouldBe(WriteResult.Done);
            service.Requests.OfType<UpdateNowRequest>().Count().ShouldBe(1);
            service.Refuse = "The service has no update ready to install.";
            (await link.UpdateNowAsync()).ShouldBe(new WriteResult("The service has no update ready to install."));
        }
    }

    private sealed class RefuseAll : IServerCheck
    {
        public const string Reason = "Not the installed service.";

        public string? Refusal(Microsoft.Win32.SafeHandles.SafePipeHandle pipe) => Reason;
    }
}
