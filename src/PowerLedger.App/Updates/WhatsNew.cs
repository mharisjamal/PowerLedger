namespace PowerLedger.App;

/// <summary>The update card's "What's new" (owner's round): a small bundled table of each release's own plain points,
/// read by <see cref="WhatsNewWindow"/> instead of sending the user to the browser for them. Updated by hand alongside
/// each release.</summary>
internal static class WhatsNew
{
    /// <summary>Newest first: <see cref="Since"/> relies on this order.</summary>
    public static IReadOnlyList<(string Version, IReadOnlyList<string> Points)> Releases { get; } =
    [
        ("0.13.0",
        [
            "PowerLedger reads a Shelly, a Kasa energy plug or a Home Assistant power sensor on your network as your PC's wall meter; set it up in Settings under Smart plug.",
            "Desktops learn from a smart plug, UPS or power meter, so readings stay calibrated after it's gone.",
            "See which apps kept your PC busy while you were away, with how long and how much.",
            "New setting: get told when an app uses power in the background. Off until you turn it on.",
            "The overlay names the app using the most power right now.",
            "Open an app on the Apps page to see Windows' own estimate of its energy; Settings says how closely Windows and PowerLedger agree.",
            "Processor load counts clock speed, like Task Manager; NVIDIA cards use their own power limit; AMD readings are checked against AMD's driver.",
            "Aero's top bar matches the design: minimise, maximise and close slide out when you point at it; Your PCs shows every PC's watts; dialogs and menus bend the panes beneath them like real glass.",
            "PowerLedger uses far less memory: the background service is lighter, and the app frees its glass after a minute in the tray.",
        ]),
        ("0.12.1",
        [
            "The Apps page now gives a busy app the power it adds, so the busiest app no longer reads about 15% low and apps quietly running in the background no longer take a share of it.",
        ]),
        ("0.12.0",
        [
            "New Apps page: see what each program on your PC used and cost today, this week or this month, sorted from most to least and kept only on your PC.",
            "The Dashboard shows today's top app; select it to see every app.",
            "Aero's text and icons now turn dark over bright windows and wallpapers and stay white over dark ones, even within one pane, so every word stays readable.",
        ]),
        ("0.11.0",
        [
            "Plugged in laptops read truer, usually 10 to 20% higher: PowerLedger now learns how the rest of your laptop rises with the processor.",
            "Sleep counts: what your PC uses asleep is learned from your laptop's battery and shown as Asleep (estimated). Hibernating, or shutting down with Fast Startup, counts as nothing.",
            "Energy your laptop takes from its battery counts at the wall it was charged from, about 22% more, shown as wall equivalent.",
            "Idle now means nobody is using the PC and it is doing nothing; time it spends working on its own, or playing a video, counts as in use.",
            "The bill forecast counts days the PC was off and prices the days left at today's tariff; CO2 starts from your region's grid or the world's 481 g per kWh.",
            "Snapdragon laptops read their whole PC power, a docked laptop with its lid shut stops counting its screen, and video no longer counts as graphics load.",
            "PowerLedger itself uses far less power: it reads every 5 seconds while no window is open, runs in Windows' efficiency mode, and does almost nothing in the tray.",
            "Aero's glass rests while your screen is still, goes lighter under Energy Saver (or on battery with Lighter glass on battery), and shows your desktop at once after minimise all, even on a busy PC.",
        ]),
        ("0.10.10",
        [
            "Aero's glass keeps up with the window: drag or resize it and the glass moves in the same frame, at your display's refresh rate.",
            "The glass shows your desktop right away when you bring PowerLedger back after minimising everything.",
        ]),
        ("0.10.9",
        [
            "Aero is real liquid glass: the background ripples and bends through every panel, with a soft glowing edge.",
            "Aero's Dashboard and Settings are laid out as the new design: fourteen glass bars by day, week or month, a ring for where the power goes, and a glass card for each style.",
            "The window's buttons sit on the top bar, and Replay intro and Play tour are in Settings.",
        ]),
        ("0.10.8",
        [
            "Aero has a side scrollbar that lights up when your pointer comes near.",
            "Aero's glass edges are softer by default (Edge light 10%).",
        ]),
        ("0.10.7",
        [
            "Aero is now by request: press Request Aero in Settings, Look, and send your request ID to the PowerLedger owner. Earlier invite codes no longer work.",
        ]),
        ("0.10.6",
        [
            "Aero's pills, buttons and panels have the demo's thin glass edges.",
            "Every glass style now shows what is really behind PowerLedger.",
            "Aero opens with its reveal every time, as in the video.",
        ]),
        ("0.10.5",
        [
            "More is measured on workstations and servers: Windows power meters, a UPS on another computer (Network UPS Tools), Intel Arc card power and server power readings.",
            "Aero Settings has the network UPS section too.",
        ]),
        ("0.10.4",
        [
            "Aero has no frame around it any more, and its glass has thin, clean edges.",
            "Clear shows whatever is behind PowerLedger, live: your desktop and your other windows.",
            "More is measured: Snapdragon PCs, NVIDIA cards' own energy counter, and better battery readings.",
        ]),
        ("0.10.3",
        [
            "Aero is now invite only. Enter your invite code in Settings, Look, to turn it on; everyone else uses Midnight.",
            "Aero looks like its film: the glass glows with the Windows 11 bloom. Settings, Glass, Behind the glass has Aero bloom, My desktop or Plain.",
            "The opening counts your figures up, and Replay intro and Play tour sit beside the window's buttons.",
            "Aero's panels, charts and spacing follow the approved design more closely.",
        ]),
        ("0.10.2",
        [
            "Aero's sidebar and panels stay clear glass over dark parts of your wallpaper too.",
        ]),
        ("0.10.1",
        [
            "Aero floats on your desktop: only the glass is the window, and your desktop shows clearly between the panels.",
            "Brighter glass, closer to the demo. Increase contrast in Settings keeps the darker, easier to read glass.",
            "Aero uses far less of your PC while it is open, and its opening is smoother.",
        ]),
        ("0.10.0",
        [
            "Aero, a new Liquid Glass look, is now the default, with a short tour the first time it opens. Switch look brings back Midnight or Classic.",
            "Settings has a Glass section: Clear, Tinted, Dark or your own colour, plus Reduce transparency and Increase contrast.",
            "Insights: your likely bill this month, hours of unusual use, when your PC idles most, and its carbon.",
            "A small glass overlay can show your watts over other windows.",
            "PCs on the same Wi-Fi find each other even when Windows calls the network Public: keep the Household page open on both.",
        ]),
        ("0.9.4",
        [
            "Where the power went names each part: your processor, graphics card, monitors, and memory and drives.",
        ]),
        ("0.9.3",
        [
            "Check now downloads a new version again and offers Restart to update, and the Midnight sidebar shows the version you have.",
        ]),
        ("0.9.2",
        [
            "Check now installs a new version straight away, and PowerLedger looks for new versions every 15 minutes.",
        ]),
        ("0.9.1",
        [
            "The Energy used card starts on Since start, and its button switches it to Today, This week or This month.",
        ]),
        ("0.9.0",
        [
            "PowerLedger now keeps itself up to date: new versions install on their own, and it reopens afterwards.",
            "If you share data, today's figures go every hour instead of once a day.",
            "Approving a PC into your household always shows the right list straight away.",
        ]),
        ("0.8.1",
        [
            "Every graphics card counts now, older NVIDIA cards such as the Quadro 6000 included, and a PC with several cards adds them all up.",
            "The new look is closer to its design: one bordered row of figures, indigo charts, and a Start service button when the service is off.",
            "What's new opens here in the app, and storage warnings show in the new look too.",
        ]),
        ("0.8.0",
        [
            "A new look: a dashboard with your power, today's energy and idle waste at a glance. Prefer the classic look? Switch back any time in Settings → Preferences.",
            "The chart shows the last hour to all your history, with a tooltip for any moment.",
        ]),
        ("0.7.1",
        [
            "Sign in with Google to add a PC to your household from anywhere: your other PC approves it after both show the same code.",
            "A recovery code gets your household back if you ever lose every PC.",
        ]),
        ("0.7.0",
        [
            "See all your PCs together: add a PC on your network or with a code, and the Household page shows their total.",
            "Your data is encrypted end to end; the server can't read it.",
            "The installer works again on Windows 11 PCs that showed \"does not support the version of Windows\".",
            "32-bit Windows is supported.",
            "Send feedback from the bug button at the foot of the window.",
            "The data-sharing question is now one screen: Allow all or Decline; change any choice later in Settings → Privacy.",
        ]),
        ("0.6.0",
        [
            "Optional data sharing: help improve the estimates by sharing anonymous readings; ask in Settings → Privacy.",
        ]),
    ];

    /// <summary>The points of every bundled release after <paramref name="lastVersion"/> up to <paramref name="current"/>,
    /// newest first; each release's points are headed by its own version number when more than one release is included.
    /// Falls back to <paramref name="current"/>'s own points alone when <paramref name="lastVersion"/> is unknown (null),
    /// not older than <paramref name="current"/> (nothing is "since" a version that isn't older), or when nothing bundled
    /// falls in between — so the window always has something to show rather than an empty list.</summary>
    public static IReadOnlyList<string> Since(string? lastVersion, string current)
    {
        if (lastVersion is null || !Version.TryParse(lastVersion, out var last) || !Version.TryParse(current, out var upTo) || last >= upTo)
            return PointsOf(current);

        var included = Releases.Where(release => Version.TryParse(release.Version, out var version) && version > last && version <= upTo).ToList();
        if (included.Count == 0) return PointsOf(current);
        if (included.Count == 1) return included[0].Points;

        var points = new List<string>();
        foreach (var release in included)
        {
            points.Add(release.Version);
            points.AddRange(release.Points);
        }
        return points;
    }

    private static IReadOnlyList<string> PointsOf(string version)
        => Releases.FirstOrDefault(release => release.Version == version).Points ?? [];
}
