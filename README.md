# PowerLedger

<p>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/logo-dark.svg">
    <img src="assets/brand/logo.svg" alt="PowerLedger" width="320">
  </picture>
</p>

PowerLedger records how much power a Windows PC uses, hour by hour, and turns it into a ledger: kWh, cost at your
tariff, which parts used it (processor, graphics, display, the rest), CO₂, and the energy spent while nobody was
using the machine. Hardware monitors show watts now; PowerLedger remembers them.

It is two programs:

- **The service** (`PowerLedger.Service`) runs as a Windows service, samples the machine every second through
  interfaces Windows already provides (no kernel driver), and keeps the history in SQLite under
  `C:\ProgramData\PowerLedger`.
- **The App** (`PowerLedger.exe`) lives in the tray and opens a window with five screens: Now, Breakdown, Report,
  Household and Settings. It reads the history, talks to the service over a local named pipe, and writes a PDF report for each
  finished month to `Documents\PowerLedger`.

Readings say how they were known: *measured* on battery from Windows' battery report, *calibrated* when plugged in
from a model with a baseline learned on battery (within about 10%), or *estimated* from load and the machine profile
alone (within about 20%).

Where the hardware allows it, more of a reading is measured than modelled. A discrete AMD Radeon is read through AMD's
own driver library, and an Intel Arc card through the energy counter on the card; where only the chip or the graphics
package is measured, PowerLedger adds 15% for the card's memory, regulators and fans, and the Now screen says so. A UPS
on USB is read through the HID power device interface Windows already uses for it, and its output becomes the whole
figure once you say in Settings what the UPS powers. A Corsair HXi or RMi, NZXT E or Thermaltake DPS G power supply that
reports over USB is read with read commands only. A Corsair reports what it draws from the wall, and that is taken as it
is; the others report what their rails put out, which is divided by the supply's efficiency at the load it is carrying,
read from its 80 PLUS tier and the rating in its model name. A supply idling at a fraction of what it is rated for is
well short of the efficiency its tier certifies, so an idle desktop reads higher than a flat tier figure would say.
PowerLedger gives way to iCUE, CAM or Thermaltake's app while one of them is running,
since such a supply answers one program at a time, and a tick in Settings stops it reading the supply at all. None of
this installs anything: it needs the graphics driver the card already has, or the device on a USB port. Nothing is ever
written to a monitor, a UPS or a power supply.

## Monitors

External monitors are detected: every minute the service asks Windows which are attached, with each one's maker, model,
size and resolution. Each is counted at the figure the ENERGY STAR Certified Displays list gives its model or, for a
model the list doesn't have, at an estimate from its size and resolution. Where a monitor allows it, the App reads its
brightness over the display cable, read-only, and the figure follows it; a monitor it can't read is taken to be at 75%
brightness. The App also asks each monitor once a minute whether it is on: one that says it is switched off, or on
standby, counts at its off or sleep figure, and where a monitor doesn't say, your **Count it** tick decides. An LCD
monitor that Windows drives above 60 Hz counts a little more for its refresh rate, and a monitor with HDR on is marked
as one that may draw much more, since no figure for that is known. The setup wizard lists the monitors it found, and
asks nothing about monitors on a laptop on its own screen. A portable monitor running off a laptop's USB-C port is part
of what the laptop draws, so it always counts and is never counted twice; on a laptop, a monitor of 17.3 inches or less
is taken to be one. If yours has a plug of its own, tick **has its own plug** beside it, in the wizard or in Settings.
Settings saves each change by itself: a tick at once, a typed value when you leave its box or press Enter. There you can
leave out a monitor with its own plug, type a figure of your own, which is used as typed, or untick **Read monitors'
brightness and whether they're on (read-only)** to stop the App sending requests to the monitors; refresh rate and HDR
still come from Windows.

The monitor figures come from the dataset
[ENERGY STAR Certified Displays](https://data.energystar.gov/Active-Specifications/ENERGY-STAR-Certified-Displays/qbg3-d468),
published by the US Environmental Protection Agency. It is a work of the US Government, in the public domain, published
under the [EPA Data License](https://edg.epa.gov/EPA_Data_License.html). PowerLedger is not certified by, endorsed by or
affiliated with ENERGY STAR or the EPA, and doesn't use the ENERGY STAR mark. The table ships inside PowerLedger, so
nothing is fetched.

## Sharing data

PowerLedger sends nothing unless you choose to. From 0.6.0 it asks once, in a dialog with four switches, all off until
you turn them on:
- **Crash and sensor reports**;
- **Usage**;
- **Hardware and power**: each part's model and its watts minute by minute, to make estimates more accurate for
  everyone;
- **Share my detailed data**: lets what Hardware and power sends be given or sold, under a random ID, to researchers,
  hardware makers and energy companies.

**Allow none** is as easy as **Allow all**. Settings → Privacy changes any switch, shows each upload that went, and
deletes everything sent from the PC from the server.

Never sent: names, serial numbers, files, other programs, and your IP address, which the server uses only to find your
country. [PRIVACY.md](PRIVACY.md) has the details.

The service sends one upload a day to PowerLedger's server, a Cloudflare Worker whose code is in `server/`. It comes
from the service rather than from you, so a proxy set only for your Windows account isn't used, and a PC that reaches
the internet only through such a proxy doesn't send.

## Households

Several PCs, one ledger. On the **Household** page, **Add a PC**:
- **On this network:** the PCs found. Pick one; both PCs show the same six-digit code, and you confirm on both.
- **Somewhere else:** a one-time code to type on the other PC.

After that, each PC shows what the whole household used today, this week and this month, with a bar for each PC.

- **How PCs sync:** directly on the network when they're together, and otherwise through PowerLedger's server. What
  they send is encrypted with a key only the household's PCs hold, so the server can't read it.
- **Signing in** with Microsoft or Google is optional. A PC that signs in joins once another PC in the household
  approves it, after both show the same code, and a recovery code brings the household back to one PC if you lose every
  other.

[PRIVACY.md](PRIVACY.md) says what the server keeps. Finding PCs on the network needs a private network; the installer
opens the service's port there only.

## Requirements

Windows 10 1809 or later, or Windows 11, on x64 or Arm64. 32-bit (x86) Windows and Windows in S mode are not
supported. The installer carries everything, the .NET 10 runtime included, and downloads nothing. It is about 96 MB;
installed, PowerLedger takes about 260 MB of disk on x64 and 280 MB on Arm64. On Windows 10, .NET 10 is officially
supported only on the Enterprise LTSC editions, but it runs on the others. Since the runtime is inside the app, .NET's
security fixes arrive with PowerLedger's updates.

## Updates

PowerLedger updates itself from this repository's releases. A minute after the App starts, and every hour after, it
asks GitHub for the latest release; when there is a newer one, it downloads the installer quietly into
`%LOCALAPPDATA%\PowerLedger\Updates` and keeps it only when its size and SHA-256 are the ones GitHub lists. On a metered
connection — a phone hotspot, mobile data — nothing is downloaded: the card says the version is available with its size
and a **Download** button, so you can still take it there and then, and otherwise it waits for a connection that isn't
metered. An update takes the installer built for the PC, about 56 MB, and falls back to the universal one when a release
doesn't carry one. Then a card at the bottom of the window's rail, one notification from the tray and an item in
the tray menu offer **Restart to update**:
Windows asks for permission, setup closes the App, updates the service and opens the new version. The check sends nothing
about you or your PC; GitHub sees the request, with your IP address and `PowerLedger/<version>` as its user agent.
Checks are always on; Settings has **Check now**. Drafts and pre-releases are never offered. Version 0.1.0 has no
updater: install a newer version over it by hand once.

From 0.9.0 the service can install updates itself, once the owner's release key is built in: it downloads the installer
for the PC into `%ProgramData%\PowerLedger\Updates`, a folder only SYSTEM and administrators can use, and installs it only
when its size, its SHA-256 and the owner's signature all check out and it is newer than the version running. It installs
while the window isn't showing, or once you have been idle for five minutes, and at the latest six hours after the
download, with a tray notice a minute before; then it opens the App again. The card says **Installing automatically**.
A version the data server no longer takes is installed at once, and the App shows **PowerLedger needs an update** until it is.

## Build and test

```
dotnet build -c Release
dotnet test -c Release --filter "Category!=Hardware&Category!=UI&Category!=Installed"
```

Tests tagged `Hardware` read this machine's sensors; tests tagged `UI` draw the window to pictures in
`%TEMP%\powerledger-renders`. Run them with `dotnet test -c Release --filter "Category!=Installed"` on a real machine.
Tests tagged `Installed` check the App against the installed service: that it trusts the service, that a settings
change goes through, and that it can read the database under the data folder's ACL. Run them unelevated, after
installing; see Test the installer below.

## Run it from source

In one terminal, the service as a console program with its own data folder and pipe:

```
src\PowerLedger.Service\bin\Release\net10.0-windows\PowerLedger.Service.exe --data %TEMP%\pl-dev --pipe PowerLedger.dev
```

In another, the App against it:

```
src\PowerLedger.App\bin\Release\net10.0-windows\PowerLedger.exe --pipe PowerLedger.dev --data %TEMP%\pl-dev
```

A run started with `--pipe` sends settings to that pipe's server without checking it is the installed service.
Until its first-run wizard is finished, the App turns on starting with Windows for whichever `PowerLedger.exe` was
started, so finish the wizard and untick it in Settings, or delete
`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\PowerLedger`.
`scripts\dev-service.ps1` installs the service for real, from an elevated PowerShell.

## Make the installer

The first time, get Inno Setup; then build:

```
pwsh installer\get-inno-setup.ps1
pwsh installer\build.ps1
```

`get-inno-setup.ps1` installs the pinned Inno Setup 7.1 for this user, so it needs no administrator. It downloads the
release from github.com/jrsoftware/issrc and refuses it unless its SHA-256 matches and it is validly signed by
Pyrsys B.V., Inno Setup's publisher. `build.ps1` publishes both programs self-contained, for win-x64 and win-arm64,
into `artifacts\publish`, and compiles `installer\PowerLedger.iss` into `installer\output`. The one installer holds
both builds and installs the one that matches the PC; it downloads nothing. `-For` picks which to compile: `both`
(default) holds every build; `x64` and `arm64` hold only their own, about 40% smaller, which is what an update
downloads; `-For both,x64,arm64` makes all three, as a release does. Its compression takes a few minutes; `-Fast` is
quicker, for local builds, and makes a bigger installer. The installer is built with Inno Setup 7.1 or later; Inno
Setup 6's 32-bit compiler can't use its 256 MB compression dictionary. `build.ps1` finds Inno Setup 7 in its usual
folders, then on PATH, or takes the compiler's path as `-Iscc`; it refuses an older compiler, even one first on PATH.

The service is compiled to native code ahead of time (NativeAOT): one program file, with no JIT and no runtime files
beside it, for a start with no JIT work and a smaller working set. NativeAOT links with Visual Studio's C++ linker, so the machine
building needs Visual Studio 2022 or later, or its Build Tools, with the "Desktop development with C++" workload, and
"C++ ARM64 build tools" for the Arm64 build ([prerequisites](https://aka.ms/nativeaot-prerequisites)). Without them,
`build.ps1 -ServiceJit` builds the service on the JIT as before. The native symbols go to `artifacts\symbols`, not into
the installer.

## Test the installer

From an elevated PowerShell:

```
pwsh installer\build.ps1 -TestVariants
pwsh installer\test-installer.ps1
```

`-TestVariants` also compiles the upgrade the test needs, the next patch version, into `installer\output\test`, with
fast compression since its size doesn't matter. `test-installer.ps1` installs the real PowerLedger, service and all,
and checks the files, shortcut and uninstall entry; that the build installed is the one for this PC's architecture, the
App with its own .NET runtime and the service as one native program; the service's registration, and its recovery
when its process is killed; the data
folder's owner and ACL; that the pipe answers; that an upgrade, run as the App's Restart to update runs it, opens the
App again; and that an upgrade, an uninstall and a reinstall keep the history. It stops at once if
`C:\ProgramData\PowerLedger` already exists, so it never touches a real history, and it removes what it created. Its
steps are Preflight, Install, Service, Data, Recovery, ServiceStop, Upgrade, UninstallKeep, Reinstall and Cleanup, all
silent. Three more drive setup's windows with UI Automation: InstallWizard installs with the wizard, as somebody new to
PowerLedger would; UninstallDelete uninstalls and deletes the history; and DriveWizard drives the wizard of a setup
started by a normal user. `-Step` picks the steps to run. Results go to `installer\output\test-results`.

Then install PowerLedger from `installer\output` and, from an unelevated terminal, run the tests that need it
installed:

```
dotnet test -c Release --filter Category=Installed
```

## Publish a release

Raise `<Version>` in `Directory.Build.props`, commit and push `main`, write the release notes, then:

```
pwsh scripts\release.ps1 -Notes notes.md
```

It checks that `main` is clean and pushed and that the version isn't released yet, builds the universal installer and
one per architecture, creates the GitHub release `v<version>` at that commit with the notes and all three installers,
and checks that the SHA-256 GitHub lists for each is the local file's: every installed copy checks its download
against it, taking whichever matches the PC. `-Draft` makes a draft, which nobody is offered until it is published on
GitHub; `-SkipBuild` uses the installers already in `installer\output`. `gh` has to be signed in to an account that
can publish to the repository, or `GH_TOKEN` has to hold a token for one.

## Documents

- `docs/superpowers/specs/2026-09-08-powerledger-design.md`: the design.
- `docs/superpowers/plans/`: how it was built, plan by plan.
- `PRIVACY.md`: what PowerLedger sends when you allow it, who receives it, and your rights.
- `server/`: the Worker that receives shared data, with its tests and the owner's export tool.
- `assets/brand/`: the logo, a P on an amber tile whose bowl is a meter's dial and whose stem is a ledger's margin.
  `make-brand.ps1` draws it and writes the Windows icon, the SVGs and PNGs, and the installer's images.
- `assets/monitors/`: the table of certified monitors PowerLedger ships. `make-monitor-table.ps1` rebuilds it from the
  public dataset, and its README says where it comes from and how it is cleaned.
