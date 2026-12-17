# SonarPing Stage 2 Plan — Multi-Host Workbench

<p align="center">
  <img src="assets/sonarping-icon.jpg" alt="SonarPing icon — navy disc with teal sonar rings and a lime ping pulse" width="128" />
</p>

## Status

**Draft for review** — not yet implemented. Do not start building until open decisions are confirmed.
Builds on Stage 0 (`PLAN-stage0.md`) and Stage 1 (`PLAN-stage1.md`), and takes UI shell and code-pattern inspiration from `WinUI3-WorkflowStudio`.

---

## Product summary (Stage 2 shift)

Stage 0/1 monitored a single host via ICMP inside a simple single-chart page. Stage 2 upgrades SonarPing into a **multi-host, multi-protocol network monitoring workbench**:

- Monitor **multiple hosts** concurrently with **pluggable probe types** (ICMP, TCP port, DNS lookup, NTP query, SNMPv2c, HTTP/HTTPS, gRPC with Starlink Dishy defaults)
- **Workbench shell** inspired by *WinUI 3 Workflow Studio*: Menu Bar, Toolbar, resizable/collapsible **Hosts** explorer pane, synchronized **Multi-Chart** center stack, collapsible **Diagnostics** bottom pane, and **Status Bar**
- **Clean storage separation**:
  - **JSON** (`%LocalAppData%\SonarPing\settings.json`) for app settings, layout state, and host workspace config (plus `File → Open / Save / Save As` for portable host-list profiles)
  - **SQLite** (`%LocalAppData%\SonarPing\sonarping.db`) strictly for **ping records** and **diagnostic records** (no `settings` table)
- **Synchronized multi-chart stack** where panning, zooming, and Live follow stay time-locked across all visible host charts, with chart selection feeding **Export…**
- **Signal-only Diagnostics** with a `Hostname` column between `Time` and `Message` — no per-ping reply spam

---

## Workbench layout (inspired by WinUI 3 Workflow Studio)

```text
+------------------------------------------------------------------------------+
| Title Bar (SonarPing — Mica backdrop, AppIcon.ico)                           |
+------------------------------------------------------------------------------+
| Menu Bar:  File | View | Help                                                |
+------------------------------------------------------------------------------+
| Toolbar:   Open Save | + Host | ▶ Start All  ■ Stop All | Export |   ◧  ⬓   |
+------------------------+-+---------------------------------------------------+
| HOSTS     [4]   [+] [<]|  Start time [10m|1h|4h|24h|7d] [<|>|Live] [Exp] End  |
|------------------------|  +-----------------------------------------------+  |
| [Filter hosts...]      |  | [✓] ● 8.8.8.8 (ICMP)   min 11 · avg 14 · max  |  |
|                        |  |     [ ScottPlot RTT chart — ~220px height ]   |  |
| [🌐] 8.8.8.8      ● 📊 |  +-----------------------------------------------+  |
|      8.8.8.8 · ICMP    |  | [✓] ● router.local (TCP:443)  min 1 · avg 2   |  |
|      11 / 14 / 29 ms   |  |     [ ScottPlot RTT chart — ~220px height ]   |  |
|                        |  +-----------------------------------------------+  |
| [🔌] router.local ● 📊 |  | [ ] ● time.windows.com (NTP)  min 24 · avg 31 |  |
|      192.168.1.1 :443  |  |     [ ScottPlot RTT chart — ~220px height ]   |  |
|      1 / 2 / 8 ms      |  +-----------------------------------------------+  |
|                        |  =================================================  |
| [🔎] cloudflare   ▲ 📊 |  | DIAGNOSTICS [Err][Warn][Info] [Search] [⏸][🗑]|  |
|      1.1.1.1 · DNS     |  | 10:12:04  router.local  Host connected (2 ms) |  |
|      18 / 45 / 240 ms  |  | 10:12:19  cloudflare    High latency 240 ms   |  |
|                        |  | 10:14:00  8.8.8.8       Outage detected       |  |
+------------------------+-+---------------------------------------------------+
| ● Monitoring 3/4 hosts               | ⊗ 1  ⚠ 2 | 4 hosts · 3 charted | 48MB|
+------------------------------------------------------------------------------+
```

---

## Core feature specifications

### 1. Probe / Ping types (`IProbe` + `ProbeType`)

All probes implement a unified async contract (`Task<ProbeResult> ExecuteAsync(HostTarget target, CancellationToken ct)`) returning:
- `TimestampUtc` (`DateTimeOffset`)
- `Success` (`bool`)
- `RttMs` (`long?`)
- `ResolvedIp` (`string?`) — updated live so the Hosts list displays current resolved IP
- `StatusText` (`string`) — human-readable detail / error reason

| ProbeType | Glyph (Segoe Fluent) | What it measures | Target parameters |
|---|---|---|---|
| **ICMP** | `&#xE968;` / `&#xE701;` (Signal / Ping) | Classic ICMP Echo Request → Reply (`System.Net.NetworkInformation.Ping`) | Hostname or IP |
| **TCP** | `&#xE839;` / `&#xE969;` (Ethernet / Plug) | `TcpClient.ConnectAsync` handshake RTT to `host:port`, immediately closed | Hostname/IP + `Port` (default `443`) |
| **DNS** | `&#xE774;` / `&#xE721;` (Globe / Search) | UDP DNS A/AAAA query RTT to a DNS server (or system resolver) for a configured query name (default e.g. `example.com` or target itself) | Server IP/host + `QueryName` + record type (`A`/`AAAA`) |
| **NTP** | `&#xE823;` / `&#xE916;` (Clock) | SNTP UDP port `123` 48-byte request → reply RTT (and optional clock offset in `StatusText`) | NTP host + `Port` (default `123`) |
| **SNMPv2c** | `&#xE977;` / `&#xE9D9;` (Network / Telemetry) | UDP port `161` SNMPv2c `GET` request → `GetResponse` RTT for a target OID (default `sysUpTime.0` `1.3.6.1.2.1.1.3.0`) | Hostname/IP + `Port` (default `161`) + `Community` (default `public`) + `Oid` (default `1.3.6.1.2.1.1.3.0`) |
| **HTTP/S** | `&#xE774;` / `&#xEB41;` (Web / Link) | `HttpClient` `HEAD` or `GET` request → response headers TTFB RTT + HTTP status code validation (fresh connection / no cache) | URL (`https://...` or `http://...`), method (`HEAD`/`GET`, default `HEAD`), expected status range (default `200–399`), optional `IgnoreTlsErrors` |
| **gRPC** | `&#xE958;` (Satellite / RPC) | Zero-dependency HTTP/2 gRPC probe. Defaults to **Starlink Dishy** (`192.168.100.1:9200` plaintext h2c, `/SpaceX.API.Device.Device/Handle` `get_status`) decoding `pop_ping_latency_ms`, `pop_ping_drop_rate`, and throughput; also supports standard `grpc.health.v1.Health/Check` | Host/IP (default `192.168.100.1`), `Port` (default `9200`), `GrpcMode` (`StarlinkDishy` / `HealthCheck`), `GrpcMethod`, optional `GrpcServiceName`, `GrpcUseTls`, `GrpcIgnoreTlsErrors` |

> **Note on UDP probes:** Generic raw UDP port pings are intentionally omitted because UDP servers silently drop invalid packets (making healthy open ports look like timeouts). Protocol-specific UDP probes (**DNS**, **NTP**, **SNMPv2c**) send valid protocol requests that always elicit a deterministic reply. Minimal raw UDP packets also avoid OS DNS cache hits and extra NuGet dependencies. *(SNMPv3 with USM auth/privacy stays deferred to a later stage.)*

---

### 2. Multi-host engine (`HostConfig` + `MonitorCoordinator`)

- Each host has a stable `Guid Id` (so renaming a host or changing display labels doesn't orphan its SQLite history), plus:
  - `DisplayName` (defaults to hostname)
  - `Address` (hostname or IP)
  - `ProbeType` (`Icmp`, `Tcp`, `Dns`, `Ntp`, `SnmpV2c`, `Http`, `Grpc`)
  - `Port` (`int?`, used by TCP / NTP / DNS / SNMPv2c / gRPC)
  - `QueryName` (`string?`, used by DNS)
  - `SnmpCommunity` (`string?`, default `"public"`, used by SNMPv2c)
  - `SnmpOid` (`string?`, default `"1.3.6.1.2.1.1.3.0"`, used by SNMPv2c)
  - `HttpMethod` (`string?`, `"HEAD"` / `"GET"`, default `"HEAD"`, used by HTTP/S; `Address` holds the full URL or host)
  - `HttpExpectedStatusMin` / `HttpExpectedStatusMax` (`int?`, default `200`–`399`)
  - `HttpIgnoreTlsErrors` (`bool`, default `false` — useful for internal routers/switches with self-signed certs)
  - `GrpcMode` (`string?`, `"StarlinkDishy"` / `"HealthCheck"`, default `"StarlinkDishy"`), `GrpcMethod` (default `"/SpaceX.API.Device.Device/Handle"`), `GrpcServiceName`, `GrpcUseTls` (default `false` for Dishy h2c), `GrpcIgnoreTlsErrors`
  - `IntervalSeconds` (default `5`)
  - `TimeoutMs` (default `3000`)
  - `WarningThresholdMs` (default `200`, falls back to app default)
  - `IsEnabled` (`bool`, default `true` — allows pausing a single host)
  - `IsCharted` (`bool`, default `true` — whether it appears in the center chart stack)
- **Independent loops:** `MonitorCoordinator` runs one lightweight `PeriodicTimer` loop + `EventDetector` instance **per enabled host** so a 3 s timeout on Host A never stalls or skews pings for Host B.
- **Rolling stats in memory (for Hosts list):** Each `HostViewModel` tracks live `Min`, `Avg`, `Max` RTT (and current status: `Good` / `Warning` / `Offline` / `Paused`) computed over either the current chart viewport or a recent window (e.g. last 10 minutes — open decision below).
- **Host lifecycle events:**
  - First successful probe after start/resume → `Host connected` (`Info`)
  - Failure streak start → `Outage detected` (`Error` + optional tray alert)
  - First success after outage → `Host restored` (`Info` + optional tray alert)
  - Success with `rtt > WarningThresholdMs` → `High latency` (`Warning`)

---

### 3. Collapsible Left Pane — Hosts Explorer

Inspired by Workflow Studio's Components pane (resizable via `PaneSplitter`, collapsible via header button, toolbar toggle, or `Ctrl+B`):

- **Top header bar:**
  - Title `"Hosts"` (`PaneHeaderTextStyle`) + optional count pill
  - **`+` glyph button** (`&#xE710;`) — opens an **Add Host** `ContentDialog` (Probe type, Host/IP, Port/Query, Display name, Interval, Timeout, Warning threshold)
  - **Collapse button** (`&#xE76B;`) — collapses the left pane (`IsLeftPaneVisible = false`)
- **Optional search/filter box** directly beneath the header (same pattern as Workflow Studio)
- **Custom `ListView` item template** (per host):
  - **Left:** 28×28 rounded badge containing the **ping-type glyph** (ICMP / TCP / DNS / NTP / SNMPv2c / HTTP/S / gRPC)
  - **Middle (stacked):**
    - Row 1: **Hostname / Display name** (large/prominent font, e.g. `14px` SemiBold)
    - Row 2: **IP address** (small secondary font, e.g. `11px`, monospace — shows resolved IP, plus `:port` / probe tag when helpful)
    - Row 3: **Stats line** (`min / avg / max` in `11px` muted monospace, e.g. `11 / 14 / 29 ms`, or `--` when offline)
  - **Right:**
    - **Online status indicator** (`Ellipse` 8×8 or semantic icon): Green (`Online / Good`), Amber (`Warning — last RTT > threshold`), Red (`Offline / Outage`), Grey (`Stopped / Idle`)
    - **Chart toggle glyph button** (`ToggleButton` with chart icon, e.g. `&#xE9D2;`): toggles whether this host is displayed in the center multi-chart stack
- **Context menu** (right-click host row): Properties / Edit, Toggle Chart, Start/Pause Host, Simulate Loss (+5), Simulate Latency (+5), Remove Host.
- **Double-click** (or `View → Properties`): opens the Host Properties dialog/inspector for the selected host.

---

### 4. Menu Bar (Draft proposal)

Starting from your list, filled out with Workflow Studio conventions:

- **File**
  - `New Workspace` (`Ctrl+N`) *(optional — clears host list to blank/default)*
  - `Open…` (`Ctrl+O`) — load a saved host-list profile (`.json`)
  - `Save` (`Ctrl+S`) — save active workspace/host profile
  - `Save As…` (`Ctrl+Shift+S`) — save host profile to a chosen `.json` file
  - *(separator)*
  - `Export Selected Charts…` (`Ctrl+E`) — same action as Export button
  - *(separator)*
  - `Exit` — stops monitoring, removes tray icon, exits process (bypasses close-to-tray)
- **View**
  - `Hosts Pane` (`Ctrl+B`, `ToggleMenuFlyoutItem`)
  - `Diagnostics Pane` (`Ctrl+J`, `ToggleMenuFlyoutItem`)
  - `Toolbar` (`ToggleMenuFlyoutItem`)
  - `Status Bar` (`ToggleMenuFlyoutItem`)
  - *(separator)*
  - `Properties…` (`Alt+Enter` or `F4`) — opens Properties dialog for the selected host (or App Settings if no host selected)
  - `App Settings…` (`Ctrl+,`) — tray, notifications, default thresholds, chart height
  - *(separator)*
  - `App Theme` (`System` / `Light` / `Dark` radio items — borrowed from Workflow Studio)
  - `Reset Layout` — restores default pane widths/heights
- **Help**
  - `Keyboard Shortcuts` *(optional dialog, borrowed from Workflow Studio)*
  - `About SonarPing` — version, icon, license, SQLite & JSON storage folder path (with "Open Data Folder" link)

---

### 5. Toolbar (Draft proposal)

Compact Fluent strip (`ToolbarButtonStyle`, 30px height) right below the Menu Bar:

- **Left group (Workspace):** `Open`, `Save`
- **Divider**
- **Hosts group:** `+ Add Host`, `Properties` (edits selected host)
- **Divider**
- **Monitor group:** Accent **`Start All` / `Stop All`** toggle (`F5` / `Shift+F5`) + optional subtle **`Simulate ▾`** dropdown (Simulate Loss / Simulate Latency on selected host — keeps dev test helpers handy without cluttering the bar!)
- **Divider**
- **Chart / Data group:** `Export Selected…`
- **Right-aligned pane toggles:** `◧` Hosts Pane (`Ctrl+B`), `⬓` Diagnostics Pane (`Ctrl+J`)

---

### 6. Status Bar (Draft proposal)

28 px bottom strip matching Workflow Studio:

- **Left:**
  - Live state dot (Green = monitoring, Amber = degraded/outage on ≥1 host, Grey = stopped)
  - Concise status message (e.g., `Monitoring 4 hosts` / `Exported 2 hosts (local time)` / `Stopped`)
- **Right (separated by thin vertical dividers):**
  - Clickable **Errors / Warnings** badge (`⊗ N  ⚠ M`) — clicking expands/focuses Diagnostics
  - **Host summary:** e.g. `3/4 online · 2 charted`
  - **Workspace file + dirty marker:** e.g. `default.json` / `office-wan.json *` *(if workspace profiles are used)*
  - **DB size or Memory usage** (e.g. `DB: 4.2 MB` or `Mem: 92 MB`, refreshed periodically on a low-frequency timer)

---

### 7. Center Pane — Synchronized Multi-Chart Stack

- **Shared timeline header** pinned above the chart stack (never scrolls away):
  - Left: `ViewportStartLabel` (`12px`, local time)
  - Center: `10m | 1h | 4h | 24h | 7d` zoom segments, `< | > | Live` nav segments, **`Select All / None`** (or chart selection count badge), **`Export…`** button
  - Right: `ViewportEndLabel` (`12px`, local time)
- **Chart stack (`ScrollViewer` + `ItemsControl`):**
  - Renders **only** hosts where `IsCharted == true` (in list order). Empty state when no host is toggled for charting ("Toggle the chart icon on any host in the left pane").
  - **Default chart height:** propose **`220 px`** (plot + compact card header ≈ 256 px total, so 2–3 charts fit comfortably on a 1080p screen without scrolling; configurable in `settings.json`).
  - **Each chart card contains:**
    - Compact header bar:
      - **Selection checkbox** (or clickable card border highlight) — marks this chart as selected for Export
      - Status dot + Hostname + probe type pill (`ICMP`, `TCP:443`, `DNS`, `NTP`, `SNMPv2c`, `HTTP/S`, `gRPC:9200`) + resolved IP + live `min / avg / max` for the visible window
      - Unpin/hide chart button (`×`)
    - ScottPlot `WinUIPlot` using the existing Stage 0/1 visual language:
      - UTC OADate coordinates + `LocalTimeFromUtcTickGenerator` local-time bottom ticks
      - Green line + soft fill, red outage bands, grey no-data bands, dashed amber high-latency markers
      - Nearest-point hover marker + callout
      - Horizontal-only drag & wheel zoom (Y auto-fitted per host so a 2 ms LAN host and a 150 ms WAN host both read cleanly!)
- **Synchronized time axis (`ChartTimelineCoordinator`):**
  - Single source of truth for `ViewportStart`, `ViewportWidth`, `FollowLive`, `SelectedZoom`.
  - Drag-panning or wheel-zooming **any** chart updates `ChartTimelineCoordinator`, which immediately pushes the new X limits to **all** sibling charts (with a re-entrancy guard to prevent feedback loops) and reloads their visible samples from SQLite.
  - Clicking `10m / 1h / 4h / 24h / 7d`, `< / >`, `Live`, or clicking a Diagnostics row updates the coordinator once → all charts snap together in exact vertical time alignment.
  - **Long-window performance (`24h` / `7d`):** A 7-day range at 5 s interval holds up to ~121k samples per host. When a viewport exceeds ~2,000 raw points, decimate/bucket samples for plotting (preserving latency spikes and outages/gaps) while Export always reads full raw samples from SQLite.
- **Multi-chart Export:**
  - Clicking **Export…** checks which charted hosts are currently **selected** (if none are checked, prompt or default to all visible charted hosts — open question below).
  - Shows the existing **Local time / UTC / Cancel** dialog, then `FileSavePicker` (JSON or CSV), writing `yyyy-MM-dd HH:mm:ss` timestamps.
  - **CSV** for multiple hosts: single CSV file with all selected hosts' samples sorted by timestamp (`timestampLocal`/`timestampUtc`, `host`, `probeType`, `resolvedIp`, `success`, `rttMs`, `statusText`) — easy to filter/pivot by `host` in Excel.
  - **JSON** for multiple hosts: single JSON document with `timeZone`, `exportedAt`, `range`, and `hosts` / `samples`.

---

### 8. Diagnostics Pane (Signal-Only + Hostname Column)

- **What gets logged (and persisted in SQLite `diagnostics`):**
  - **`Info`**: non-critical, non-warning events only — e.g. `Host connected`, `Host restored`, `Monitoring started`, `Monitoring stopped`, `Host added`, `Host removed`, `Export completed`. **Routine ping replies are NOT logged here.**
  - **`Warning`**: high-latency threshold exceeded (`High latency 240ms (threshold 200ms)`), non-fatal warnings.
  - **`Error`**: outage detected (`Outage detected: Request timed out.`), probe setup errors, persistence errors.
- **Single unified list for all hosts**, with 4 columns modeled on Workflow Studio:
  - Col 0: Severity glyph (`&#xEA39;` / `&#xE7BA;` / `&#xE946;`)
  - Col 1: **Datetime** (local time, monospace)
  - Col 2: **Hostname** (`140px` fixed or resizable, SemiBold, ellipsized — blank or `"App"` for app-level events)
  - Col 3: **Message** (`*`)
- Existing filter chips (`Errors`, `Warnings`, `Info`), search box (searches both hostname and message), Pause, Clear, and click-to-jump-chart are preserved.
- Clicking a diagnostic row centers the synchronized chart timeline on that timestamp (and if the host isn't currently charted, optionally charts it or selects it in the left pane).

---

### 9. Storage Split — JSON Settings vs. SQLite Telemetry

#### A. JSON Settings (`%LocalAppData%\SonarPing\settings.json`)
- Stored in the **same directory** as `sonarping.db` (`%LocalAppData%\SonarPing\`).
- Serialized with compile-time `System.Text.Json` source generation (`JsonSerializerContext`, reflection-free like Workflow Studio).
- Contains:
  - `AppTheme` (`System` | `Light` | `Dark`)
  - Tray & Notifications: `MinimizeToTray`, `CloseToTray`, `ShownCloseToTrayTip`, `NotifyOnOutage`, `NotifyOnRecovery`
  - Probe defaults: `DefaultIntervalSeconds` (`5`), `DefaultTimeoutMs` (`3000`), `DefaultWarningThresholdMs` (`200`)
  - Layout: `IsLeftPaneVisible`, `LeftPaneWidth` (`280`), `IsDiagnosticsPaneVisible`, `DiagnosticsPaneHeight` (`210`), `IsToolbarVisible`, `IsStatusBarVisible`, `DefaultChartHeight` (`220`)
  - `ActiveWorkspacePath` (optional path if user opened/saved a custom host profile)
  - `Hosts` (`List<HostConfig>`) — default host list persisted right in `settings.json` so the app auto-restores on launch; `File → Open / Save / Save As` loads/saves standalone host-list JSON files.
- **One-time migration from Stage 1:** On first launch when `settings.json` does not exist yet, read legacy `settings` table from `sonarping.db` (if present), seed `settings.json` + one initial ICMP `HostConfig` for the saved `Host`, and drop the `settings` table.

#### B. SQLite (`%LocalAppData%\SonarPing\sonarping.db`) — Telemetry Only
Strictly **two tables** — no `settings` table:

1. **`ping_samples`**
   - `id` (`INTEGER PK AUTOINCREMENT`)
   - `timestamp_utc` (`TEXT NOT NULL`)
   - `host_id` (`TEXT NOT NULL`) — GUID string linking to `HostConfig.Id`
   - `host` (`TEXT NOT NULL`) — hostname snapshot at sample time
   - `probe_type` (`TEXT NOT NULL`) — `Icmp` | `Tcp` | `Dns` | `Ntp` | `SnmpV2c` | `Http` | `Grpc`
   - `resolved_ip` (`TEXT NULL`)
   - `success` (`INTEGER NOT NULL`)
   - `rtt_ms` (`INTEGER NULL`)
   - `status_text` (`TEXT NOT NULL`)
   - Index: `ix_ping_samples_host_ts ON ping_samples(host_id, timestamp_utc)` and `ix_ping_samples_ts ON ping_samples(timestamp_utc)`

2. **`diagnostics`** *(replaces `ping_events`)*
   - `id` (`INTEGER PK AUTOINCREMENT`)
   - `timestamp_utc` (`TEXT NOT NULL`)
   - `severity` (`TEXT NOT NULL`) — `Info` | `Warning` | `Error`
   - `kind` (`TEXT NOT NULL`) — `Connected` | `Outage` | `Recovery` | `HighLatency` | `System`
   - `host_id` (`TEXT NULL`)
   - `hostname` (`TEXT NOT NULL`)
   - `message` (`TEXT NOT NULL`)
   - `sample_id` (`INTEGER NULL`)
   - Index: `ix_diagnostics_ts_sev ON diagnostics(timestamp_utc, severity)` and `ix_diagnostics_host_ts ON diagnostics(host_id, timestamp_utc)`

> **Schema migration:** Safe idempotent `ALTER TABLE` / table creation on startup so existing Stage 0/1 `ping_samples` rows remain readable (backfilled with `probe_type = 'Icmp'` and matched to the migrated initial host's `host_id`), and legacy `ping_events` rows can be copied into `diagnostics` before retiring `ping_events` and `settings`.

---

## Architecture & WinUI 3 patterns borrowed from Workflow Studio

```mermaid
flowchart LR
  Shell[MainWindow Shell] --> MainVM[MainViewModel]
  MainVM --> SettingsSvc[JsonSettingsService]
  MainVM --> Coord[MonitorCoordinator]
  MainVM --> Timeline[ChartTimelineCoordinator]
  MainVM --> DiagVM[DiagnosticsViewModel]
  MainVM --> Tray[TrayService]
  MainVM --> Export[ExportService]

  Coord --> Probes[Icmp / Tcp / Dns / Ntp / SnmpV2c / Http / Grpc Probes]
  Coord --> Detectors[Per-Host EventDetector]
  Coord --> Db[(SQLite: ping_samples + diagnostics)]
  DiagVM --> Db
  Timeline --> Charts[HostChartViewModel Stack]
  Charts --> Db
  Export --> Db
  SettingsSvc --> Json[(settings.json)]
```

Patterns to adopt from `WinUI3-WorkflowStudio`:
- **`PaneSplitter` control** (`Controls/PaneSplitter.cs`) for zero-dependency vertical (left pane) and horizontal (diagnostics pane) resizing
- **Partial `[ObservableProperty]` properties** (C# 13 / MVVM Toolkit 8.4) to clear the existing `MVVMTK0045` AOT/WinRT warnings
- **Source-generated `System.Text.Json`** (`AppJsonContext`) for `settings.json`, workspace profiles, and JSON export
- **Shell chrome** (`MenuBar` + `KeyboardAccelerator`, `ToolbarButtonStyle`, `PaneHeaderTextStyle`, 28 px status bar, Light/Dark/System theme radio menu)

---

## Implementation phases (proposed order once approved)

| # | Phase | Deliverables |
|---|-------|--------------|
| 1 | **Storage & Models** | `HostConfig`, `ProbeType`, `AppSettings` JSON model + `JsonSettingsService` (with Stage-1 SQLite migration); SQLite v2 schema (`ping_samples` + `diagnostics`, drop `settings`) |
| 2 | **Probe Engine** | `IProbe` + `IcmpProbe`, `TcpProbe`, `DnsProbe`, `NtpProbe`, `SnmpV2cProbe`, `HttpProbe`, `GrpcProbe`; per-host `MonitorCoordinator` & `EventDetector` emitting `Connected` / `Outage` / `Recovery` / `HighLatency` |
| 3 | **Workbench Shell** | `PaneSplitter`, Menu Bar (`File`/`View`/`Help`), Toolbar, Status Bar, Theme switching, Layout persistence |
| 4 | **Collapsible Hosts Pane** | Custom `ListView` template (glyph, hostname, IP, min/avg/max, status dot, chart toggle), `+` Add Host dialog, Host Properties dialog, context menu |
| 5 | **Synchronized Multi-Chart Stack** | `ChartTimelineCoordinator`, `HostChartViewModel` stack (default height, synced pan/zoom/Live, per-chart Y auto-fit, card selection) |
| 6 | **Multi-Host Export & Signal Diagnostics** | Export selected charted hosts (CSV & JSON, Local/UTC/Cancel, `yyyy-MM-dd HH:mm:ss`); 4-column Diagnostics (`Icon | Time | Hostname | Message`) backed by SQLite `diagnostics` |
| 7 | **Tray, Alerts & Verification** | Multi-host tray status/balloons, full build & smoke test, single-EXE publish check |

---

## Open decisions for your review

Before starting implementation, let me know your preferences on these items:

1. **Default chart height:** Is **`220 px`** plot height (≈ 256 px per card with header) a good default, or would you prefer taller (e.g. `280 px`) or more compact (`180 px`)?
2. **Host list stats window (`min / avg / max`):** Should the stats shown on each host row in the left pane reflect the **current chart viewport** (changes when you pan/zoom) or always a **live rolling window** (e.g. last 10 minutes / last 100 samples)?
3. **Workspace files (`File → Open / Save / Save As`):** Should `Open/Save/Save As` manage **host-list profiles** (separate from `settings.json`), while `settings.json` automatically remembers the last active host list on restart?
4. **Export when no chart is explicitly selected:** If the user clicks **Export…** with zero charts checked/selected, should it disable the button, prompt them, or default to exporting **all currently charted hosts**?
5. **Dev simulate helpers (`Simulate loss` / `Simulate latency`):** Keep them tucked into a toolbar `Simulate ▾` dropdown / host right-click menu (targeting the selected host), or remove them for Stage 2?
6. **Existing Stage 1 SQLite DB:** Migrate existing `ping_samples` into the new schema automatically (preserving history), or start with a clean DB?
