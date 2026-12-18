# SonarPing

WinUI 3 multi-host network monitoring workbench for Windows. Probe many targets concurrently (ICMP, TCP, DNS, NTP, SNMPv2c, HTTP/S, gRPC), chart RTT on a synchronized timeline, and keep a signal-only diagnostics log — all backed by a local SQLite profile.

**Version 1.0.0** · Kyran McGlasson · McGlasson Gowling Pty Ltd

## Features

- **Multi-host workbench** — Hosts pane, synced multi-chart stack, diagnostics pane, toolbar, status bar (`File | Edit | View | Tools | Help`)
- **Probes** — ICMP, TCP port, DNS, NTP, SNMPv2c, HTTP/S, gRPC
  - **Starlink Dishy PoP** — `get_status` PoP latency (aligned with [starlink-grpc-tools](https://github.com/sparky8512/starlink-grpc-tools) outage semantics); default poll every 5 s
  - **gRPC Health Check** — standard `grpc.health.v1` for other servers
- **Charts** — Shared 10m / 1h / 4h / 24h / 7d windows, Live follow, outage & no-data bands, high-latency markers, hover tooltips
- **Export** — Sample CSV/JSON (local or UTC); chart image PNG/JPEG; copy chart image to clipboard; import/export host lists as JSON
- **Diagnostics** — Connected / outage / recovery / high-latency only; **Latest** jump; click a row to center the timeline and scroll to that host’s chart
- **Desktop** — System tray (minimize/close to tray), outage/recovery toasts (quiet when the window is visible), window placement restore, single-instance activate-existing

## Requirements

- Windows 10 version 1809+ (build 17763) or later
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (pinned via `global.json` to 10.0.405)
- Windows App SDK (pulled by the project)

## Build & run

```powershell
cd src/SonarPing
dotnet build -c Release
dotnet run -c Release
```

## Publish (single EXE)

Unpackaged, self-contained, single-file:

```powershell
cd src/SonarPing
dotnet publish -c Release -r win-x64 --self-contained true
```

Output under `bin/Release/.../publish/`.

## Data

One SQLite database under `%LocalAppData%\SonarPing\sonarping.db`:

- **`settings`** — key/value app preferences (theme, tray, layout, window, defaults)
- **`hosts`** — one row per monitored host
- **`ping_samples`** / **`diagnostics`** — telemetry

JSON is used only for **Import / Export Hosts** (portable host lists), not as the live settings store.

## Project layout

```
SonarPing/
  PLAN-stage0.md / PLAN-stage1.md / PLAN-stage2.md
  LICENSE
  src/SonarPing/                 # WinUI 3 app (MVVM)
    Controls/                    # Chart cards, pane splitters
    Data/                        # SQLite + repositories
    Dialogs/                     # Host editor, app settings
    Services/                    # Coordinator, probes, tray, export, settings
    ViewModels/
```

## Docs

- [PLAN-stage2.md](PLAN-stage2.md) — Stage 2 as-built scope and decisions
- [PLAN-stage1.md](PLAN-stage1.md) / [PLAN-stage0.md](PLAN-stage0.md) — earlier stages

## License

MIT — see [LICENSE](LICENSE).
