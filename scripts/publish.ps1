<#
.SYNOPSIS
Publishes the App and the service, self-contained, for x64, Arm64 and 32-bit x86 Windows (spec §13), into
artifacts\publish\<runtime>.

.DESCRIPTION
Self-contained, so each program carries the .NET 10 runtime: the installer downloads nothing, the PC needs no .NET
of its own, and Arm64 Windows runs a native Arm64 build instead of emulating x64. A publish for one runtime also ships
only that platform's native libraries, where a platform-neutral build carries eight platforms' worth of QuestPDF and
SQLite. The installer (installer\PowerLedger.iss) packs every folder and installs the build that matches the PC.
artifacts\publish is emptied first, so an installer is never built from two different publishes.

The service is compiled to native code ahead of time (NativeAOT, Plan AG, research §11): one program file with no JIT,
no IL and no runtime files beside it, which starts at once after a boot or a resume and holds less memory. Its native
symbols go to artifacts\symbols\<runtime>\Service, for reading a crash dump, rather than into the installer. NativeAOT
links with Visual Studio's C++ linker, so the machine publishing needs Visual Studio 2022 or later, or its Build Tools,
with the "Desktop development with C++" workload and, for the Arm64 build, "C++ ARM64 build tools"
(https://aka.ms/nativeaot-prerequisites). -ServiceJit publishes the service as it was before, for a machine without them.

The App, which WPF keeps on the JIT, is compiled ahead of time as ReadyToRun (perf review P15): the runtime already
ships that way, and PowerLedger's own assemblies and the libraries it uses do too, so the App's first window at logon runs
native code instead of waiting on the JIT, at the cost of bigger files (the sizes printed at the end).

.PARAMETER Configuration
The configuration to publish; Release by default.

.PARAMETER Runtime
The runtimes to publish for; win-x64, win-arm64 and win-x86 by default. The installer needs all three.

.PARAMETER GoogleClientSecret
Google's Desktop OAuth client secret (households design §7), built into the App's own assembly metadata
(PowerLedgerGoogleClientSecret) so it never sits in source, since the repo is public. Empty by default: Google sign-in
is then unavailable in the build, Microsoft sign-in is not affected. installer\build.ps1 is what reads it from the
machine building; this script never prints it.

.PARAMETER ServiceJit
Publishes the service on the JIT, with ReadyToRun, as before Plan AG, instead of compiling it to native code: for a
machine without Visual Studio's C++ build tools. Its readings are the same; it starts slower and holds more memory.
#>
param(
    [string]$Configuration = 'Release',
    [string[]]$Runtime = @('win-x64', 'win-arm64', 'win-x86'),
    [string]$GoogleClientSecret = '',
    [switch]$ServiceJit
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'artifacts\publish'
$symbols = Join-Path $root 'artifacts\symbols'
foreach ($folder in $out, $symbols) { if (Test-Path $folder) { Remove-Item $folder -Recurse -Force } }

# What NativeAOT says when it finds no C++ linker, and what to do about it.
$noLinker = 'Platform linker not found'
$installTools = 'The service is compiled to native code, which needs Visual Studio''s C++ build tools: install Visual Studio ' +
    '2022 or later, or its Build Tools, with the "Desktop development with C++" workload, and "C++ ARM64 build tools" for ' +
    'the Arm64 build (https://aka.ms/nativeaot-prerequisites). Or publish the service on the JIT as before, with -ServiceJit.'

foreach ($rid in $Runtime) {
    $app = Join-Path $out "$rid\App"
    dotnet publish (Join-Path $root 'src\PowerLedger.App') -c $Configuration -r $rid --self-contained true -p:PublishReadyToRun=true `
        -o $app --nologo "-p:PowerLedgerGoogleClientSecret=$GoogleClientSecret"
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for the App ($rid)." }

    $service = Join-Path $out "$rid\Service"
    $how = if ($ServiceJit) { @('--self-contained', 'true', '-p:PublishAot=false', '-p:PublishReadyToRun=true') } else { @() }
    dotnet publish (Join-Path $root 'src\PowerLedger.Service') -c $Configuration -r $rid @how -o $service --nologo |
        Tee-Object -Variable lines | Out-Host
    if ($LASTEXITCODE -ne 0) {
        if (($lines | Out-String) -match $noLinker) { throw "The service ($rid) wasn't published. $installTools" }
        throw "dotnet publish failed for the service ($rid)."
    }

    # NativeAOT's symbols are a hundred megabytes and more; they are kept with the build, never installed.
    $pdbs = @(Get-ChildItem $service -Filter *.pdb -File)
    if (-not $ServiceJit -and $pdbs.Count -gt 0) {
        $kept = New-Item (Join-Path $symbols "$rid\Service") -ItemType Directory -Force
        $pdbs | Move-Item -Destination $kept
    }
}

foreach ($rid in $Runtime) {
    foreach ($folder in 'App', 'Service') {
        $bytes = (Get-ChildItem (Join-Path $out "$rid\$folder") -Recurse -File | Measure-Object Length -Sum).Sum
        '{0}\{1}: {2:N1} MB' -f $rid, $folder, ($bytes / 1MB)
    }
}
