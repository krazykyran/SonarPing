# SonarPing Stage 0 Plan

## Deliverable

Save this plan as `PLAN-stage0.md` at the repo root. The repo starts empty; implementation follows in later stages.

## Product summary

**SonarPing** is a WinUI 3 desktop monitor that:

- Pings one configurable host every **5 seconds**
- Persists round-trip times and severity events in a **local SQLite** database
- Shows a **line-by-line** ping log (classic ping-style output)
- Shows a **Fluent-styled chart** with a **10-minute** visible window (autoscale Y), horizontal scroll across history, and jump controls for events and relative times

## Locked stage-0 decisions

| Area | Choice |
|------|--------|
| Hosts | **Single host** (hostname/IP editable in UI; persisted) |
| Stack | **.NET 8**, WinUI 3, Windows App SDK ≥ 1.5, C# |
| Packaging | **Unpackaged**, self-contained, **`PublishSingleFile=true`** → one EXE |
| Architecture | MVVM (`CommunityToolkit.Mvvm`) |
| Ping | `System.Net.NetworkInformation.Ping` on a background timer |
| Storage | `Microsoft.Data.Sqlite`; DB under `%LocalAppData%\SonarPing\` |
| Chart | **LiveChartsCore.SkiaSharpView.WinUI** (Fluent-friendly line series) |
| Outage (critical) | Ping failure or timeout |
| Warning | Successful RTT **> 2×** rolling mean of last **20** successful samples (min sample count 5 before warnings fire) |
| Timeout | 3000 ms default (stored in settings) |

## Architecture

```mermaid
flowchart LR
  UI[MainWindow_ViewModels] --> PingSvc[PingService]
  UI --> ChartVM[ChartViewModel]
  UI --> LogVM[LogViewModel]
  PingSvc --> Detector[EventDetector]
  PingSvc --> Db[(SQLite)]
  Detector --> Db
  ChartVM --> Db
  LogVM --> Db
```

### Projects / layout (single project for stage 0)

```
SonarPing/
  PLAN-stage0.md
  src/SonarPing/
    SonarPing.csproj
    App.xaml / MainWindow.xaml
    Models/          PingSample, PingEvent, AppSettings
    Data/            SqliteDb, repositories
    Services/        PingService, EventDetector
    ViewModels/      MainViewModel, ChartViewModel
    Views/           controls for log + chart chrome
  publish/           (gitignored) single-file output
```

## Data model (SQLite)

**`settings`** — key/value (`Host`, `IntervalSeconds=5`, `TimeoutMs=3000`, `WarningMultiplier=2.0`, `RollingWindow=20`).

**`ping_samples`**

- `id`, `timestamp_utc`, `host`, `success` (0/1), `rtt_ms` (nullable), `status_text`

**`ping_events`**

- `id`, `timestamp_utc`, `severity` (`Critical` | `Warning`), `kind` (`Outage` | `HighLatency`), `message`, `sample_id` (FK nullable)

Indexes on `ping_samples(timestamp_utc)` and `ping_events(timestamp_utc, severity)` for chart/event jumps.

## Core behaviors

1. **Ping loop** — `PeriodicTimer` (5s) on a background task; marshals results to UI via `DispatcherQueue`.
2. **Persist** — every sample written immediately; events inserted when detector fires (debounce: one Outage event per contiguous failure streak start; one Warning per sample that crosses threshold).
3. **Log pane** — virtualized `ListView`/`ItemsRepeater` of recent lines, e.g. `Reply from 1.2.3.4: time=23ms` / `Request timed out.` Auto-scroll to latest unless user scrolled up.
4. **Chart** — X = time, Y = RTT (failures as gap or null). Default viewport = **last 10 minutes**. Y autoscales to visible points. Pan/scroll changes the time window while keeping **10-minute width**.
5. **Navigation chrome**
   - Prev/Next **Critical** and **Warning** (query `ping_events` relative to viewport center/start)
   - Warp **−/+** `10m`, `30m`, `1h`, `24h`
   - `CalendarDatePicker` + time → center (or start) viewport at that instant
6. **Host change** — updating host continues the same DB (samples tagged with `host`); no multi-target UI in stage 0.

## UI sketch (single main window)

- Top: title **SonarPing**, host `TextBox`, Start/Stop
- Center-top: LiveCharts line (10m window) + scroll/warp/event buttons + datetime picker
- Bottom: scrolling ping log
- Use WinUI Fluent controls/theme; keep one composition (monitor surface), not a dashboard of cards

## Single-EXE publish

In `src/SonarPing/SonarPing.csproj`:

```xml
<WindowsPackageType>None</WindowsPackageType>
<WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>
<SelfContained>true</SelfContained>
<EnableMsixTooling>true</EnableMsixTooling>
<IncludeAllContentForSelfExtract>true</IncludeAllContentForSelfExtract>
<PublishSingleFile>true</PublishSingleFile>
```

Publish: `dotnet publish -c Release -r win-x64 -o ./publish`

Note: first launch extracts deps to a temp folder (Windows App SDK single-file behavior). SQLite path must use `LocalApplicationData`, not the extract directory.

## Implementation stages (after this doc)

1. Scaffold unpackaged WinUI 3 project + single-file props
2. SQLite schema + repositories
3. PingService + EventDetector + settings
4. Log UI wired to live samples
5. Chart + 10m viewport + scroll/warp/event/datetime navigation
6. Smoke-test publish single EXE

## Out of scope for stage 0

Multi-host, tray icon, notifications, export/CSV, remote sync, custom alert rules UI beyond the fixed detector defaults above.
