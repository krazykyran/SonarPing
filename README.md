# SonarPing

WinUI 3 desktop app that pings a single host every 5 seconds, stores results in local SQLite, and shows a live RTT chart plus a diagnostics log.

## Features

- Auto-starts monitoring on launch (saved host from settings)
- Fluent ScottPlot chart with **10m / 1h / 4h** windows, Live follow, and horizontal pan
- Outage bands (failed/timed-out pings) and grey no-data gaps (monitoring stopped)
- High-latency warnings when RTT exceeds the configured threshold (default **200 ms**)
- Diagnostics pane with severity filters, search, pause, and clear
- Dev helpers: queue simulated packet loss or 2× latency on upcoming real ICMP pings
- System tray (minimize / close to tray), outage & recovery toasts, viewport export (JSON / CSV)

## Requirements

- Windows 10 version 1809+ (build 17763) or later
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (pinned via `global.json` to 10.0.405)
- Windows App SDK (pulled by the project)

## Build & run

```powershell
cd src/SonarPing
dotnet build
dotnet run
```

## Publish (single EXE)

Unpackaged, self-contained, single-file:

```powershell
cd src/SonarPing
dotnet publish -c Release -r win-x64 --self-contained true
```

Output lands under `bin/Release/.../publish/` (also mirrored under the repo `publish/` folder when you publish there).

## Data

SQLite database and settings live under:

`%LocalAppData%\SonarPing\`

## Project layout

```
SonarPing/
  PLAN-stage0.md          # stage-0 decisions and shipped scope
  LICENSE                 # MIT
  src/SonarPing/          # WinUI 3 app (MVVM)
    Data/                 # SQLite + repositories
    Services/             # PingService, EventDetector
    ViewModels/           # Main, Chart, Diagnostics
```

## License

MIT — see [LICENSE](LICENSE).
