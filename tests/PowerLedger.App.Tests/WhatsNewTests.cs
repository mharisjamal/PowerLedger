using Shouldly;

namespace PowerLedger.App.Tests;

public class WhatsNewTests
{
    private static IReadOnlyList<string> PointsOf(string version) => WhatsNew.Releases.Single(r => r.Version == version).Points;

    [Fact]
    public void With_no_last_version_only_the_currents_own_points_come_back()
        => WhatsNew.Since(null, "0.7.0").ShouldBe(PointsOf("0.7.0"));

    [Fact]
    public void A_last_version_newer_than_current_falls_back_to_the_currents_own_points()
        => WhatsNew.Since("0.8.0", "0.7.0").ShouldBe(PointsOf("0.7.0"));

    [Fact]
    public void A_last_version_equal_to_current_falls_back_to_the_currents_own_points()
        => WhatsNew.Since("0.7.0", "0.7.0").ShouldBe(PointsOf("0.7.0"));

    [Fact]
    public void An_unparsable_last_version_falls_back_to_the_currents_own_points()
        => WhatsNew.Since("not-a-version", "0.7.0").ShouldBe(PointsOf("0.7.0"));

    [Fact]
    public void A_version_nothing_is_bundled_for_falls_back_to_an_empty_list()
        => WhatsNew.Since(null, "0.1.0").ShouldBeEmpty();

    /// <summary>Exactly one release qualifies: its points come back on their own, with no version heading.</summary>
    [Fact]
    public void One_release_between_last_and_current_has_no_heading()
        => WhatsNew.Since("0.6.0", "0.7.0").ShouldBe(PointsOf("0.7.0"));

    /// <summary>More than one release qualifies: newest first, each headed by its own version number.</summary>
    [Fact]
    public void Several_releases_between_last_and_current_are_headed_by_their_own_version_newest_first()
    {
        var points = WhatsNew.Since("0.5.0", "0.7.0");

        var expected = new List<string> { "0.7.0" };
        expected.AddRange(PointsOf("0.7.0"));
        expected.Add("0.6.0");
        expected.AddRange(PointsOf("0.6.0"));
        points.ShouldBe(expected);
    }

    [Fact]
    public void The_0_7_1_points_match_exactly()
        => PointsOf("0.7.1").ShouldBe(
        [
            "Sign in with Google to add a PC to your household from anywhere: your other PC approves it after both show the same code.",
            "A recovery code gets your household back if you ever lose every PC.",
        ]);

    [Fact]
    public void Updating_from_0_7_0_shows_only_what_0_7_1_added()
        => WhatsNew.Since("0.7.0", "0.7.1").ShouldBe(PointsOf("0.7.1"));

    [Fact]
    public void The_0_7_0_points_match_exactly()
        => PointsOf("0.7.0").ShouldBe(
        [
            "See all your PCs together: add a PC on your network or with a code, and the Household page shows their total.",
            "Your data is encrypted end to end; the server can't read it.",
            "The installer works again on Windows 11 PCs that showed \"does not support the version of Windows\".",
            "32-bit Windows is supported.",
            "Send feedback from the bug button at the foot of the window.",
            "The data-sharing question is now one screen: Allow all or Decline; change any choice later in Settings → Privacy.",
        ]);

    [Fact]
    public void The_0_6_0_points_match_exactly()
        => PointsOf("0.6.0").ShouldBe(
        [
            "Optional data sharing: help improve the estimates by sharing anonymous readings; ask in Settings → Privacy.",
        ]);

    /// <summary>0.13.0: smart plugs, the away card, Windows' estimates and a lighter PowerLedger.</summary>
    [Fact]
    public void The_0_13_0_points_match_exactly_and_come_first()
    {
        WhatsNew.Releases[0].Version.ShouldBe("0.13.0", "newest first");
        PointsOf("0.13.0").ShouldBe([
            "PowerLedger reads a Shelly, a Kasa energy plug or a Home Assistant power sensor on your network as your PC's wall meter; set it up in Settings under Smart plug.",
            "Desktops learn from a smart plug, UPS or power meter, so readings stay calibrated after it's gone.",
            "See which apps kept your PC busy while you were away, with how long and how much.",
            "New setting: get told when an app uses power in the background. Off until you turn it on.",
            "The overlay names the app using the most power right now.",
            "Open an app on the Apps page to see Windows' own estimate of its energy; Settings says how closely Windows and PowerLedger agree.",
            "Processor load counts clock speed, like Task Manager; NVIDIA cards use their own power limit; AMD readings are checked against AMD's driver.",
            "Aero's top bar matches the design: minimise, maximise and close slide out when you point at it; Your PCs shows every PC's watts; dialogs and menus bend the panes beneath them like real glass.",
            "PowerLedger uses far less memory: the background service is lighter, and the app frees its glass after a minute in the tray.",
        ]);
        WhatsNew.Since("0.12.1", "0.13.0").ShouldBe(PointsOf("0.13.0"));
    }

    /// <summary>0.12.1: the Apps page gives a busy app the power it adds.</summary>
    [Fact]
    public void The_0_12_1_points_match_exactly()
    {
        WhatsNew.Releases[1].Version.ShouldBe("0.12.1");
        PointsOf("0.12.1").ShouldBe([
            "The Apps page now gives a busy app the power it adds, so the busiest app no longer reads about 15% low and apps quietly running in the background no longer take a share of it.",
        ]);
        WhatsNew.Since("0.12.0", "0.12.1").ShouldBe(PointsOf("0.12.1"));
    }

    /// <summary>0.12.0: the Apps page and text that stays readable on any background.</summary>
    [Fact]
    public void The_0_12_0_points_match_exactly()
    {
        WhatsNew.Releases[2].Version.ShouldBe("0.12.0");
        PointsOf("0.12.0").ShouldBe([
            "New Apps page: see what each program on your PC used and cost today, this week or this month, sorted from most to least and kept only on your PC.",
            "The Dashboard shows today's top app; select it to see every app.",
            "Aero's text and icons now turn dark over bright windows and wallpapers and stay white over dark ones, even within one pane, so every word stays readable.",
        ]);
        WhatsNew.Since("0.11.0", "0.12.0").ShouldBe(PointsOf("0.12.0"));
    }

    /// <summary>0.11.0: Plan AC, truer readings and a lighter PowerLedger.</summary>
    [Fact]
    public void The_0_11_0_points_match_exactly()
    {
        WhatsNew.Releases[3].Version.ShouldBe("0.11.0");
        PointsOf("0.11.0").ShouldBe([
            "Plugged in laptops read truer, usually 10 to 20% higher: PowerLedger now learns how the rest of your laptop rises with the processor.",
            "Sleep counts: what your PC uses asleep is learned from your laptop's battery and shown as Asleep (estimated). Hibernating, or shutting down with Fast Startup, counts as nothing.",
            "Energy your laptop takes from its battery counts at the wall it was charged from, about 22% more, shown as wall equivalent.",
            "Idle now means nobody is using the PC and it is doing nothing; time it spends working on its own, or playing a video, counts as in use.",
            "The bill forecast counts days the PC was off and prices the days left at today's tariff; CO2 starts from your region's grid or the world's 481 g per kWh.",
            "Snapdragon laptops read their whole PC power, a docked laptop with its lid shut stops counting its screen, and video no longer counts as graphics load.",
            "PowerLedger itself uses far less power: it reads every 5 seconds while no window is open, runs in Windows' efficiency mode, and does almost nothing in the tray.",
            "Aero's glass rests while your screen is still, goes lighter under Energy Saver (or on battery with Lighter glass on battery), and shows your desktop at once after minimise all, even on a busy PC.",
        ]);
        WhatsNew.Since("0.10.10", "0.11.0").ShouldBe(PointsOf("0.11.0"));
    }

    /// <summary>0.10.10: the glass keeps up with its window, and shows the desktop after minimise all.</summary>
    [Fact]
    public void The_0_10_10_points_match_exactly()
    {
        WhatsNew.Releases[4].Version.ShouldBe("0.10.10");
        PointsOf("0.10.10").ShouldBe([
            "Aero's glass keeps up with the window: drag or resize it and the glass moves in the same frame, at your display's refresh rate.",
            "The glass shows your desktop right away when you bring PowerLedger back after minimising everything.",
        ]);
        WhatsNew.Since("0.10.9", "0.10.10").ShouldBe(PointsOf("0.10.10"));
    }

    /// <summary>0.10.9: Aero's liquid glass, the owner's recipe.</summary>
    [Fact]
    public void The_0_10_9_points_match_exactly()
    {
        WhatsNew.Releases[5].Version.ShouldBe("0.10.9");
        PointsOf("0.10.9").ShouldBe([
            "Aero is real liquid glass: the background ripples and bends through every panel, with a soft glowing edge.",
            "Aero's Dashboard and Settings are laid out as the new design: fourteen glass bars by day, week or month, a ring for where the power goes, and a glass card for each style.",
            "The window's buttons sit on the top bar, and Replay intro and Play tour are in Settings.",
        ]);
        WhatsNew.Since("0.10.8", "0.10.9").ShouldBe(PointsOf("0.10.9"));
    }

    /// <summary>0.10.8: Aero's side scroll bar, lit as the pointer comes near, and the softer 10 % Edge light.</summary>
    [Fact]
    public void The_0_10_8_points_match_exactly()
    {
        WhatsNew.Releases[6].Version.ShouldBe("0.10.8");
        PointsOf("0.10.8").ShouldBe([
            "Aero has a side scrollbar that lights up when your pointer comes near.",
            "Aero's glass edges are softer by default (Edge light 10%).",
        ]);
        WhatsNew.Since("0.10.7", "0.10.8").ShouldBe(PointsOf("0.10.8"));
    }

    /// <summary>0.10.7: Aero is by request, approved by the owner, and the old invite codes stop working.</summary>
    [Fact]
    public void The_0_10_7_points_match_exactly()
    {
        WhatsNew.Releases[7].Version.ShouldBe("0.10.7");
        PointsOf("0.10.7").ShouldBe([
            "Aero is now by request: press Request Aero in Settings, Look, and send your request ID to the PowerLedger owner. Earlier invite codes no longer work.",
        ]);
        WhatsNew.Since("0.10.6", "0.10.7").ShouldBe(PointsOf("0.10.7"));
    }

    /// <summary>0.10.6 is Aero's thin glass edges, every style over what is really behind the window, and the reveal
    /// each time it opens.</summary>
    [Fact]
    public void The_0_10_6_points_match_exactly()
    {
        WhatsNew.Releases[8].Version.ShouldBe("0.10.6");
        PointsOf("0.10.6").ShouldBe([
            "Aero's pills, buttons and panels have the demo's thin glass edges.",
            "Every glass style now shows what is really behind PowerLedger.",
            "Aero opens with its reveal every time, as in the video.",
        ]);
        WhatsNew.Since("0.10.5", "0.10.6").ShouldBe(PointsOf("0.10.6"));
    }

    /// <summary>0.10.5 measures workstations and servers, and Aero Settings has the network UPS section.</summary>
    [Fact]
    public void The_0_10_5_points_match_exactly()
    {
        WhatsNew.Releases[9].Version.ShouldBe("0.10.5");
        PointsOf("0.10.5").ShouldBe([
            "More is measured on workstations and servers: Windows power meters, a UPS on another computer (Network UPS Tools), Intel Arc card power and server power readings.",
            "Aero Settings has the network UPS section too.",
        ]);
        WhatsNew.Since("0.10.4", "0.10.5").ShouldBe(PointsOf("0.10.5"));
    }

    /// <summary>0.10.4 is Aero without its frame, live Clear, and more measured sources.</summary>
    [Fact]
    public void The_0_10_4_points_match_exactly()
    {
        WhatsNew.Releases[10].Version.ShouldBe("0.10.4");
        PointsOf("0.10.4").ShouldBe([
            "Aero has no frame around it any more, and its glass has thin, clean edges.",
            "Clear shows whatever is behind PowerLedger, live: your desktop and your other windows.",
            "More is measured: Snapdragon PCs, NVIDIA cards' own energy counter, and better battery readings.",
        ]);
        WhatsNew.Since("0.10.3", "0.10.4").ShouldBe(PointsOf("0.10.4"));
    }

    /// <summary>0.10.3 is Aero as its film: Aero bloom, the count-ups, Replay intro and Play tour, the panels closer to the design.</summary>
    [Fact]
    public void The_0_10_3_points_match_exactly()
    {
        WhatsNew.Releases[11].Version.ShouldBe("0.10.3");
        PointsOf("0.10.3").ShouldBe([
            "Aero is now invite only. Enter your invite code in Settings, Look, to turn it on; everyone else uses Midnight.",
            "Aero looks like its film: the glass glows with the Windows 11 bloom. Settings, Glass, Behind the glass has Aero bloom, My desktop or Plain.",
            "The opening counts your figures up, and Replay intro and Play tour sit beside the window's buttons.",
            "Aero's panels, charts and spacing follow the approved design more closely.",
        ]);
        WhatsNew.Since("0.10.2", "0.10.3").ShouldBe(PointsOf("0.10.3"));
    }

    /// <summary>0.10.2 lifts the dark-theme frost over dark wallpaper.</summary>
    [Fact]
    public void The_0_10_2_points_match_exactly()
    {
        WhatsNew.Releases[12].Version.ShouldBe("0.10.2");
        PointsOf("0.10.2").ShouldBe([
            "Aero's sidebar and panels stay clear glass over dark parts of your wallpaper too.",
        ]);
        WhatsNew.Since("0.10.1", "0.10.2").ShouldBe(PointsOf("0.10.2"));
    }

    /// <summary>0.10.1 is Aero free-form over the desktop, brighter glass, and its CPU and intro fixes.</summary>
    [Fact]
    public void The_0_10_1_points_match_exactly()
    {
        WhatsNew.Releases[13].Version.ShouldBe("0.10.1");
        PointsOf("0.10.1").ShouldBe([
            "Aero floats on your desktop: only the glass is the window, and your desktop shows clearly between the panels.",
            "Brighter glass, closer to the demo. Increase contrast in Settings keeps the darker, easier to read glass.",
            "Aero uses far less of your PC while it is open, and its opening is smoother.",
        ]);
        WhatsNew.Since("0.10.0", "0.10.1").ShouldBe(PointsOf("0.10.1"));
    }

    /// <summary>0.10.0 is Plan S: Aero, its glass settings, Insights, the overlay, and pairing on Public Wi-Fi.</summary>
    [Fact]
    public void The_0_10_0_points_match_exactly()
    {
        WhatsNew.Releases[14].Version.ShouldBe("0.10.0");
        PointsOf("0.10.0").ShouldBe([
            "Aero, a new Liquid Glass look, is now the default, with a short tour the first time it opens. Switch look brings back Midnight or Classic.",
            "Settings has a Glass section: Clear, Tinted, Dark or your own colour, plus Reduce transparency and Increase contrast.",
            "Insights: your likely bill this month, hours of unusual use, when your PC idles most, and its carbon.",
            "A small glass overlay can show your watts over other windows.",
            "PCs on the same Wi-Fi find each other even when Windows calls the network Public: keep the Household page open on both.",
        ]);
        WhatsNew.Since("0.9.4", "0.10.0").ShouldBe(PointsOf("0.10.0"));
    }

    /// <summary>0.9.4 names the parts.</summary>
    [Fact]
    public void The_0_9_4_points_match_exactly()
    {
        WhatsNew.Releases[15].Version.ShouldBe("0.9.4");
        PointsOf("0.9.4").ShouldBe(["Where the power went names each part: your processor, graphics card, monitors, and memory and drives."]);
        WhatsNew.Since("0.9.3", "0.9.4").ShouldBe(PointsOf("0.9.4"));
    }

    /// <summary>0.9.3 brings back Restart to update and shows the version.</summary>
    [Fact]
    public void The_0_9_3_points_match_exactly()
    {
        WhatsNew.Releases[16].Version.ShouldBe("0.9.3");
        PointsOf("0.9.3").ShouldBe(["Check now downloads a new version again and offers Restart to update, and the Midnight sidebar shows the version you have."]);
        WhatsNew.Since("0.9.2", "0.9.3").ShouldBe(PointsOf("0.9.3"));
    }

    /// <summary>0.9.2 is updates that install at once.</summary>
    [Fact]
    public void The_0_9_2_points_match_exactly()
    {
        WhatsNew.Releases[17].Version.ShouldBe("0.9.2");
        PointsOf("0.9.2").ShouldBe(["Check now installs a new version straight away, and PowerLedger looks for new versions every 15 minutes."]);
        WhatsNew.Since("0.9.1", "0.9.2").ShouldBe(PointsOf("0.9.2"));
    }

    /// <summary>0.9.1 is the Energy used period button.</summary>
    [Fact]
    public void The_0_9_1_points_match_exactly()
    {
        WhatsNew.Releases[18].Version.ShouldBe("0.9.1");
        PointsOf("0.9.1").ShouldBe(["The Energy used card starts on Since start, and its button switches it to Today, This week or This month."]);
        WhatsNew.Since("0.9.0", "0.9.1").ShouldBe(PointsOf("0.9.1"));
    }

    /// <summary>0.9.0 is Plan Q: updates that install themselves, hourly sharing, and the household approval fix.</summary>
    [Fact]
    public void The_0_9_0_points_match_exactly()
    {
        WhatsNew.Releases[19].Version.ShouldBe("0.9.0");
        PointsOf("0.9.0").ShouldBe(
        [
            "PowerLedger now keeps itself up to date: new versions install on their own, and it reopens afterwards.",
            "If you share data, today's figures go every hour instead of once a day.",
            "Approving a PC into your household always shows the right list straight away.",
        ]);
        WhatsNew.Since("0.8.1", "0.9.0").ShouldBe(PointsOf("0.9.0"));
    }

    [Fact]
    public void The_0_8_1_points_match_exactly()
    {
        WhatsNew.Releases[20].Version.ShouldBe("0.8.1");
        PointsOf("0.8.1").ShouldBe(
        [
            "Every graphics card counts now, older NVIDIA cards such as the Quadro 6000 included, and a PC with several cards adds them all up.",
            "The new look is closer to its design: one bordered row of figures, indigo charts, and a Start service button when the service is off.",
            "What's new opens here in the app, and storage warnings show in the new look too.",
        ]);
        WhatsNew.Since("0.8.0", "0.8.1").ShouldBe(PointsOf("0.8.1"));
    }

    /// <summary>0.8.0 is the Midnight look, and says the classic one is a switch away (Midnight look design §1).</summary>
    [Fact]
    public void The_0_8_0_points_match_exactly()
    {
        WhatsNew.Releases[21].Version.ShouldBe("0.8.0");
        PointsOf("0.8.0").ShouldBe(
        [
            "A new look: a dashboard with your power, today's energy and idle waste at a glance. Prefer the classic look? Switch back any time in Settings → Preferences.",
            "The chart shows the last hour to all your history, with a tooltip for any moment.",
        ]);
    }

    [Fact]
    public void From_0_7_1_to_0_8_0_the_new_looks_points_come_alone()
        => WhatsNew.Since("0.7.1", "0.8.0").ShouldBe(PointsOf("0.8.0"));

    [Fact]
    public void From_0_7_0_to_0_8_0_both_releases_come_headed_newest_first()
    {
        var expected = new List<string> { "0.8.0" };
        expected.AddRange(PointsOf("0.8.0"));
        expected.Add("0.7.1");
        expected.AddRange(PointsOf("0.7.1"));
        WhatsNew.Since("0.7.0", "0.8.0").ShouldBe(expected);
    }
}
