# SonarPing Stage 0 Plan

## Status

**Stage 0 implemented** on `main` (latest chart work: `02017f1`). This doc is the living record of locked decisions and what shipped.

## Product summary

**SonarPing** is a WinUI 3 desktop monitor that:

- Pings one configurable host every **5 seconds** (starts automatically on launch)
- Persists round-trip times and severity events in a **local SQLite** database
- Shows a **diagnostics log** (info / warning / error) with filters, search, pause, and clear
- Shows a **Fluent-styled ScottPlot chart** with selectable time windows (**10m / 1h / 4h**), Live follow, horizontal pan across history, outage and no-data shading

## Locked stage-0 decisions

| Area | Choice |
|------|--------|
| Hosts | **Single host** (hostname/IP editable in UI; persisted) |
| Stack | **.NET 11** (`net11.0-windows10.0.26100.0`), WinUI 3, Windows App SDK, C# |
| Packaging | **Unpackaged**, self-contained, **`PublishSingleFile=true`** → one EXE |
| Architecture | MVVM (`CommunityToolkit.Mvvm`); simple composition root in `AppServices` (no DI container) |
| Ping | `System.Net.NetworkInformation.Ping` on a background `PeriodicTimer` |
| Startup | **Auto-start** monitoring on launch with the saved host; Stop to change host, then Start again |
| Storage | `Microsoft.Data.Sqlite` + `SQLitePCLRaw.bundle_e_sqlite3`; DB under `%LocalAppData%\SonarPing\` |
| Chart | **ScottPlot.WinUI 5.1.59** (replaced LiveCharts) |
| Outage (critical) | Ping failure or timeout → contiguous failed samples shaded as a light red band |
| Warning | Successful RTT **> 2×** rolling mean of last **20** successful samples (min sample count 5 before warnings fire); dashed amber vertical markers |
| No-data | Gaps **> ~12s** between samples (app stop/start / monitoring paused) → light gray band; series does not bridge the hole |
| Timeout | 3000 ms default (stored in settings) |

## Architecture

```mermaid
flowchart LR
  UI[MainWindow_MainPage] --> MainVM[MainViewModel]
  MainVM --> PingSvc[PingService]
  MainVM --> ChartVM[ChartViewModel]
  MainVM --> DiagVM[DiagnosticsViewModel]
  PingSvc --> Detector[EventDetector]
  PingSvc --> Db[(SQLite)]
  Detector --> Db
  ChartVM --> Db
  DiagVM --> MainVM
```

### Projects / layout (single project for stage 0)

```
SonarPing/
  PLAN-stage0.md
  src/SonarPing/
    SonarPing.csproj
    App.xaml / AppServices.cs
    MainWindow.xaml / MainPage.xaml
    Models/          PingSample, PingEvent, AppSettings, DiagnosticEntry
    Data/            SqliteDb, Settings/Sample/Event repositories
    Services/        PingService, EventDetector, IDiagnosticsSink
    ViewModels/      MainViewModel, ChartViewModel, DiagnosticsViewModel
    Assets/          app icons
  publish/           (gitignored) single-file output
```

## Data model (SQLite)

**`settings`** — key/value (`Host`, `IntervalSeconds=5`, `TimeoutMs=3000`, `WarningMultiplier=2.0`, `RollingWindow=20`).

**`ping_samples`**

- `id`, `timestamp_utc`, `host`, `success` (0/1), `rtt_ms` (nullable), `status_text`

**`ping_events`**

- `id`, `timestamp_utc`, `severity` (`Critical` | `Warning`), `kind` (`Outage` | `HighLatency`), `message`, `sample_id` (FK nullable)

Indexes on `ping_samples(timestamp_utc)` and `ping_events(timestamp_utc, severity)`.

## Core behaviors

1. **Ping loop** — `PeriodicTimer` (5s) on a background task; marshals results to UI via `DispatcherQueue`. Starts in `MainViewModel` construction.
2. **Persist** — every sample written immediately; events inserted when detector fires (debounce: one Outage event per contiguous failure streak start; one Warning per sample that crosses threshold). Cross-thread SQLite access serialized via `SqliteDb.Run`.
3. **Diagnostics pane** — virtualized `ListView` of `DiagnosticEntry` rows (severity stripe + message). Severity filter chips, search, pause/resume, clear, jump-to-chart on warning/error click. Auto-scroll via `ItemsUpdatingScrollMode.KeepLastItemInView` unless paused or user scrolled up.
4. **Chart (ScottPlot)**
   - X = time (OADate), Y = RTT ms; failures as **NaN gaps**
   - Green line (`#107C10`, 1.0 width) with soft fill down to y = 0
   - Contiguous failures → light **red outage region**; long sample gaps → gray **no-data** region
   - High-latency warnings → dashed amber vertical lines
   - Default viewport = **last 10 minutes**; **10m / 1h / 4h** zoom buttons (right edge anchored); **Live** snaps to the live edge
   - Mouse drag pans **horizontally only** (Y locked / auto-fitted); ScottPlot right-click context menu **disabled** (WinUI Save Image crashes unpackaged desktop)
   - Fluent card chrome (light/dark aware)
5. **Dev helpers** — Simulate loss / Simulate latency inject samples into DB + diagnostics
6. **Host change** — Stop → edit host → Save / Start; same DB (samples tagged with `host`); no multi-target UI in stage 0

## UI sketch (single main window)

- Top: host `TextBox`, Save, Simulate loss, Simulate latency, Start/Stop (shows Stop while running)
- Center: viewport label + **10m / 1h / 4h / Live** + ScottPlot chart card
- Bottom: diagnostics pane (filters, search, pause, clear, list)
- WinUI Fluent theme; one composition (monitor surface), not a dashboard of cards

## Single-EXE publish

In `src/SonarPing/SonarPing.csproj`:

```xml
<WindowsPackageType>None</WindowsPackageType>
<WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>
<SelfContained>true</SelfContained>
<EnableMsixTooling>true</EnableMsixTooling>
<IncludeAllContentForSelfExtract>true</IncludeAllContentForSelfExtract>
<PublishSingleFile>true</PublishSingleFile>
<PublishTrimmed>False</PublishTrimmed>
```

Publish: `dotnet publish -c Release -r win-x64 -o ./publish`

Note: first launch extracts deps to a temp folder (Windows App SDK single-file behavior). SQLite path must use `LocalApplicationData`, not the extract directory. Trimming stays off (WinUI / chart reflection).

## Implementation stages

| # | Item | Status |
|---|------|--------|
| 1 | Scaffold unpackaged WinUI 3 project + single-file props | Done |
| 2 | SQLite schema + repositories | Done |
| 3 | PingService + EventDetector + settings | Done |
| 4 | Diagnostics UI wired to live samples / events | Done |
| 5 | ScottPlot chart + zoom + Live + outage/no-data shading | Done |
| 6 | Auto-start on launch | Done |
| 7 | Smoke-test publish single EXE | Optional / pending |

## Decision log (deltas from original draft)

- Chart library: **LiveCharts → ScottPlot.WinUI** (Fluent styling, fill-to-axis, outage regions).
- Log surface: classic ping lines → **diagnostics severity pane** with filters / pause / clear.
- Navigation: Events / Warp / Go-to datetime chrome **removed**; time scrubbing via horizontal pan + zoom presets + Live; jump-from-diagnostic still centers the chart.
- Monitoring: manual Start → **auto-start** on app launch.
- Target framework: plan said .NET 8; project is **.NET 11** WinUI.

## Out of scope for stage 0

Multi-host, tray icon, notifications, export/CSV, remote sync, custom alert rules UI beyond the fixed detector defaults above, working ScottPlot “Save Image” dialog (menu disabled instead).
