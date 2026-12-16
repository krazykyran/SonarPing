# SonarPing Stage 1 Plan

<p align="center">
  <img src="assets/sonarping-icon.jpg" alt="SonarPing icon — navy disc with teal sonar rings and a lime ping pulse" width="160" />
</p>

## Status

**Implemented on `main`** (stage-1 code landed; smoke-verify tray / toasts / export on your machine). Builds on stage 0 (`PLAN-stage0.md`). Scope is three product features that turn SonarPing into something you can leave running in the background and share incident data from:

1. **System tray + minimize / close to tray**
2. **Windows toast notifications** (outage start + recovery)
3. **Export** samples (and events) as CSV or JSON

Brand mark for stage 1 (window, tray, and toast attribution): [`assets/sonarping-icon.jpg`](assets/sonarping-icon.jpg) — navy disc, teal radar rings, lime ping pulse. Convert to `.ico` / toast PNG sizes during implementation.

## Product summary (stage 1 delta)

Stage 0 already monitors one host, charts RTT, and logs diagnostics. Stage 1 adds:

- Keep monitoring with the main window hidden (tray icon; restore on click)
- Alert when connectivity drops and when it returns, even if the window is not focused
- Export the **current chart viewport** (or an explicit time range) for samples and events

## Locked stage-1 decisions

| Area | Choice |
|------|--------|
| Brand icon | Use **`assets/sonarping-icon.jpg`** as the stage-1 mark; produce `Assets/AppIcon.ico` + tray/toast PNG sizes from it (same motif: navy / teal rings / lime ping) |
| Tray | **Win32 `Shell_NotifyIcon`** (not H.NotifyIcon — that fail-fast crashed unpackaged WinUI via CoreMessagingXP). Double-click / balloon click restores; context menu: Open, Start/Stop, Exit. Alerts use tray balloons (AppNotificationManager.Register skipped for the same crash class) |
| Close / minimize | **Minimize to tray** (optional setting, default **on**). **Close to tray** (optional setting, default **on**) — X hides the window; **Exit** only from tray menu or an explicit File/Exit (or Settings) path. First-run tooltip: “SonarPing is still running in the tray” |
| Single instance | **Stay single-process** — tray owns the same `PingService` instance; no second EXE |
| Notifications | **Windows App SDK app notifications** (toast). Unpackaged: register a stable **AUMID** + icon so toasts attribute correctly |
| Notify when | **Outage start** (first failed sample after a success / idle — same moment `EventDetector` emits `Outage`). **Recovery** (first successful sample that clears an active outage). High-latency toasts are **out of scope** for stage 1 (still logged + chart markers) |
| Notify prefs | Settings keys: `NotifyOnOutage` (default **true**), `NotifyOnRecovery` (default **true**). Mute while Start/Stop is Stopped (no spam from intentional pause) |
| Toast actions | Tap / “Open” activates and focuses the main window and **centers the chart** on the event timestamp (reuse `JumpToDiagnostic` / `Chart.CenterOn`) |
| Export formats | **CSV** and **JSON** (user picks via save dialog filter) |
| Export scope | Default: **current chart viewport** (`ViewportStart` → `ViewportEnd`). Optional dialog toggle: “Custom range” with from/to local datetimes (still one contiguous range) |
| Export contents | **Samples** always. **Events** included in the same export (CSV: second file `…-events.csv` or a sheet-like paired file; JSON: one document with `samples` + `events` arrays). Prefer **one JSON file** / **two CSV files** with a shared basename — simpler than multi-sheet XLSX |
| Export UI | Chart header (or overflow) **Export…** button → `FileSavePicker`. No background/scheduled export in stage 1 |
| Settings surface | Small **Settings** flyout or page: tray behaviors + notification toggles. Host/interval stay on the main bar |

## Architecture

```mermaid
flowchart LR
  UI[MainWindow_MainPage] --> MainVM[MainViewModel]
  MainVM --> PingSvc[PingService]
  MainVM --> ChartVM[ChartViewModel]
  MainVM --> DiagVM[DiagnosticsViewModel]
  MainVM --> Tray[TrayService]
  MainVM --> Notify[NotificationService]
  MainVM --> Export[ExportService]
  PingSvc --> Detector[EventDetector]
  PingSvc --> Db[(SQLite)]
  Detector --> Db
  ChartVM --> Db
  Export --> Db
  Notify --> Toast[Windows_Toast]
  Tray --> Shell[System_Tray]
```

### New / extended types (proposed)

```
Services/
  TrayService.cs            # icon, menu, show/hide window, Exit
  NotificationService.cs    # AUMID registration, show outage/recovery toasts
  ExportService.cs          # query range → CSV / JSON writers
Models/
  AppSettings               # + MinimizeToTray, CloseToTray, NotifyOnOutage, NotifyOnRecovery
Data/
  SampleRepository          # ensure range query exists (viewport already used by chart)
  EventRepository           # range query by timestamp
assets/
  sonarping-icon.jpg        # stage-1 brand / source art for .ico + toast
```

Composition stays in `AppServices` (no DI container).

## Settings (SQLite `settings` keys)

| Key | Default | Notes |
|-----|---------|--------|
| `MinimizeToTray` | `true` | Minimize button / snap → hide to tray |
| `CloseToTray` | `true` | Window close → hide; process keeps running |
| `NotifyOnOutage` | `true` | Toast on outage start |
| `NotifyOnRecovery` | `true` | Toast when outage clears |

Existing keys unchanged (`Host`, `IntervalSeconds`, `TimeoutMs`, `WarningMultiplier`, `RollingWindow`).

## Core behaviors

### 1. Tray

1. On launch, create tray icon (app icon) while the main window shows as today.
2. If `MinimizeToTray`: intercept minimize → `AppWindow` / HWND hide; ping loop continues.
3. If `CloseToTray`: intercept close → hide instead of `Application.Exit`; show a one-shot info tip the first time.
4. Tray **Open** / left-click → show + activate window.
5. Tray **Exit** → stop `PingService`, dispose tray, exit process.
6. Tray **Start/Stop** mirrors main toolbar (same commands).

### 2. Notifications

1. Register unpackaged notification identity once at startup (`NotificationService`).
2. Subscribe to detector / sample path already marshalled on `DispatcherQueue`:
   - On `EventKind.Outage` → if `NotifyOnOutage` and monitoring running → toast title “Outage”, body host + status text + local time.
   - On transition `_inOutage` → false via successful sample → if `NotifyOnRecovery` → toast “Restored”, body host + RTT.
3. Recovery may need a small hook: either emit a new `EventKind.Recovery` from `EventDetector` (preferred for persistence + diagnostics consistency) or detect the edge in `MainViewModel`. **Prefer detector emits Recovery** (optional DB row, severity Info or Warning) so export/history can include it later; if that feels heavy, toast-only edge detection in stage 1 is acceptable — **decision: emit Recovery event** (stored, severity Info) so diagnostics and export stay coherent.
4. Deduplicate: at most one outage toast per contiguous outage; one recovery toast when it ends.
5. Failures to show toasts must not break the ping loop (log to diagnostics as warning if useful).

### 3. Export

1. User clicks **Export…** → confirm scope (viewport default) → `FileSavePicker` (`.csv` / `.json`).
2. `ExportService` loads samples and events in `[from, to]` UTC from repositories.
3. **JSON** shape:

```json
{
  "exportedAtUtc": "...",
  "hostFilter": null,
  "range": { "startUtc": "...", "endUtc": "..." },
  "samples": [ { "timestampUtc": "...", "host": "...", "success": true, "rttMs": 12, "statusText": "..." } ],
  "events": [ { "timestampUtc": "...", "severity": "Critical", "kind": "Outage", "message": "...", "sampleId": 1 } ]
}
```

4. **CSV**: `basename-samples.csv` and `basename-events.csv` (header row, ISO-8601 UTC timestamps).
5. Busy/error: disable button while writing; surface failures in a ContentDialog or status text.

## UI sketch (deltas)

- Main window: existing layout + **Export…** near zoom/Live; optional gear for **Settings** (tray + notify toggles)
- Tray: icon + context menu (Open, Start/Stop, Exit)
- No new dashboard cards; keep one monitor composition

## Implementation checklist

| # | Item | Status |
|---|------|--------|
| 0 | Convert `assets/sonarping-icon.jpg` → app `.ico` + tray/toast PNGs; wire window + tray | Done |
| 1 | Settings keys + load/save for tray & notify prefs | Done |
| 2 | `TrayService` + minimize/close interception + Exit path | Done |
| 3 | `EventDetector` Recovery event (or documented toast-only edge) | Done |
| 4 | `NotificationService` + outage/recovery toasts + Open→center chart | Done |
| 5 | Repository range APIs if missing | Done (already present) |
| 6 | `ExportService` CSV + JSON + Export UI / picker | Done |
| 7 | Settings flyout wired | Done |
| 8 | Manual test: hide to tray, outage toast, recovery toast, export viewport | Pending (user) |
| 9 | Smoke publish single EXE still works with tray + toasts | Optional / pending |

## Out of scope for stage 1

- Multi-host
- High-latency toasts
- Start with Windows / login items
- Balloon-only legacy notifications without toast
- Excel / multi-sheet XLSX
- Scheduled or continuous export
- Custom alert rules UI (thresholds stay stage-0 detector defaults)
- Remote sync / cloud
- 7d zoom, viewport stats strip, DB retention (candidate stage 2+)

## Decision log

- Stage 1 deliberately picks the three items deferred in stage 0’s “out of scope” list that most improve **always-on** use: tray, notifications, export.
- Recovery is a first-class detector event (not toast-only) so the diagnostics pane and exports stay aligned with what the user was notified about.
- High-latency stays chart/diagnostics-only to avoid toast fatigue during flaky latency.
