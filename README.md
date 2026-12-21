# LiveNite

LiveNite is a Windows desktop launcher for exploring past Fortnite live events and hosting private matches. Organize local builds, browse events by version, and find multiplayer sessions on your network.

[Releases](https://github.com/Bin2hellnbak/LiveNite/releases) · [Launcher](src/LiveNite) · [Backend checks](tests/LiveNite.Backend.Checks)

## Source overview

| Project | What it does |
| --- | --- |
| [LiveNite](src/LiveNite) | WinUI 3 desktop interface, library, event pages and updater |
| [LiveNite.Core](src/LiveNite.Core) | Build discovery, file verification, version information and local data |
| [LiveNite.Backend](src/LiveNite.Backend) | Session management, match controls and diagnostics |
| [LiveNite.Backend.Checks](tests/LiveNite.Backend.Checks) | Automated checks using local test fixtures |
| [Headless server](tools/HeadlessServer) | C++ game server, client integration, match rules and event handling |
| [Login server](tools/LoginServer) | JavaScript services for profiles, parties, matchmaking and the locker |

## Scope and dependencies

This snapshot includes the four .NET projects and both servers' source code. The .NET build below compiles independently. Hosting and joining require separate runtime components. The repository omits Fortnite files, artwork for events and seasons, private configuration, key material and runtime binaries. Event support varies by build.

- **Headless server** uses Project Reboot 3.0 with LiveNite changes. See its [BSD 3-Clause license](tools/HeadlessServer/Source/LICENSE). The Windows C++ toolchain, vendor headers and libraries are separate. Dependencies include MinHook, fmt, spdlog, Memcury and nlohmann/json.
- **Login server** is derived from LawinServer. See the [GPLv3 license](tools/LoginServer/LICENSE.txt). This source snapshot includes LiveNite changes as of 21 December 2026. Installed Node modules, the packaged loader, profile templates, service responses and the keychain are omitted. The static matchmaking key is redacted.
- Both server build scripts refer to local build inputs and packaging directories outside this snapshot. They cannot reproduce the shipped binaries from this checkout alone.

## Compile and test

Use Windows x64 and the .NET 10 SDK specified in [global.json](global.json). Run these commands in PowerShell from the repository root. The first restore needs a NuGet package source or a populated local cache.

```powershell
dotnet build LiveNite.slnx -c Release -m:1 -p:UseAppHost=false -p:SelfContained=false -p:WindowsAppSDKSelfContained=false
$scratch = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
dotnet run --project tests/LiveNite.Backend.Checks -c Release -- $scratch
```

The first command checks compilation without packaging a launcher. The second builds its own test executable and runs the backend checks without starting Fortnite.

## Security

LiveNite loads native components into game processes. A Microsoft Defender alert affecting the 1.0.94 launcher is under investigation. Keep antivirus protection enabled. Passing the automated checks does not establish that a release is safe.
