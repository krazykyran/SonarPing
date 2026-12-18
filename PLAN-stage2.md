# SonarPing Stage 2 Plan — Multi-Host Workbench

<p align="center">
  <img src="assets/sonarping-icon.jpg" alt="SonarPing icon — navy disc with teal sonar rings and a lime ping pulse" width="128" />
</p>

## Status

**Implemented and merged to `main`** (PRs [#1](https://github.com/krazykyran/SonarPing/pull/1), [#2](https://github.com/krazykyran/SonarPing/pull/2)).

Builds on Stage 0 (`PLAN-stage0.md`) and Stage 1 (`PLAN-stage1.md`), with UI shell patterns inspired by `WinUI3-WorkflowStudio`. App identity: **Version 1.0.0**, Author **Kyran McGlasson**, Company **McGlasson Gowling Pty Ltd** (see `SonarPing.csproj`).

---

## Product summary (Stage 2)

Stage 0/1 monitored a single host via ICMP. Stage 2 is a **multi-host, multi-protocol network monitoring workbench**:

- Concurrent hosts with pluggable probes: ICMP, TCP, DNS, NTP, SNMPv2c, HTTP/S, gRPC (**Starlink Dishy PoP** + generic Health Check)
- Workbench shell: **File | Edit | View | Tools | Help**, toolbar, resizable/collapsible Hosts pane, synchronized multi-chart stack, collapsible Diagnostics, status bar
- **Single SQLite profile** (`%LocalAppData%\SonarPing\sonarping.db`): settings as **key/value** rows, **`hosts` table**, plus telemetry. **JSON only** for host list Import / Export
- Synchronized charts (pan/zoom/Live), CSV/JSON sample export, **PNG/JPEG chart image** save and clipboard copy
- Signal-only Diagnostics (no per-ping spam); click jumps timeline and scrolls the chart stack to the host
- Tray notifications (silenced while the main window is visible), window placement restore, **single-instance** activate-existing

---

## Workbench layout

```text
+------------------------------------------------------------------------------+
| Title Bar (SonarPing — Mica backdrop, AppIcon.ico)                           |
+------------------------------------------------------------------------------+
| Menu: File | Edit | View | Tools | Help                                      |
+------------------------------------------------------------------------------+
| Toolbar: Open/Save-style actions | + Host | Start/Stop | Export | pane toggles|
+------------------------+-+---------------------------------------------------+
| HOSTS            [+] [<]|  Start [10m|1h|4h|24h|7d] [<||>|Live] [Export] End |
|------------------------|  +-----------------------------------------------+  |
| [Filter hosts...]      |  | [✓] host charts (synced timeline)             |  |
| host rows + glyphs     |  | ...                                           |  |
| status · chart toggle  |  +-----------------------------------------------+  |
+------------------------+-+---------------------------------------------------+
| DIAGNOSTICS [Err][Warn][Info] [Search] [Latest] [Copy] [Clear]               |
| Icon | Time | Hostname | Message                                             |
+------------------------------------------------------------------------------+
| Status: monitoring · errors/warnings · hosts · memory                          |
+------------------------------------------------------------------------------+
```

---

## Core feature specifications (as built)

### 1. Probe types (`IProbe` + `ProbeType`)

Unified `Task<ProbeResult> ExecuteAsync(HostConfig target, CancellationToken ct)` → `TimestampUtc`, `Success`, `RttMs`, `ResolvedIp`, `StatusText`.

| ProbeType | What it measures | Notes |
|---|---|---|
| **ICMP** | Echo RTT | |
| **TCP** | Connect handshake RTT | Port (default 443) |
| **DNS** | Query RTT to server | Query name + A/AAAA |
| **NTP** | SNTP RTT | Port 123 |
| **SNMPv2c** | GET OID RTT | Community + OID |
| **HTTP/S** | HEAD/GET TTFB | Status range; shared `HttpClient` cache |
| **gRPC** | See below | Port 9200 default |

#### gRPC — Starlink Dishy PoP vs Health Check

| Mode id | UI label | Behavior |
|---|---|---|
| `StarlinkDishyPop` | **Starlink Dishy PoP** | `get_status` on `/SpaceX.API.Device.Device/Handle` (plaintext h2c). Chart RTT = `pop_ping_latency_ms` (PoP path). **Success** when RPC OK and dish has **no `outage` field** (aligned with sparky8512/starlink-grpc-tools). Drop % / throughput in status text only. Shared HTTP/2 client (`ProbeHttpClientCache`); channel close + one retry on transport failure. Default poll **5 s**. No bulk history. |
| `HealthCheck` | **gRPC Health Check (grpc.health.v1)** | Standard Health/Check — for generic gRPC servers, **not** Dishy. |

Legacy settings value `StarlinkDishy` normalizes to `StarlinkDishyPop` on load/save.

HTTP and gRPC handlers must not set `MaxAutomaticRedirections = 0` (.NET 10 throws); use `AllowAutoRedirect = false` with a positive max.

---

### 2. Multi-host engine

- `HostConfig` with stable `Guid Id`, probe-specific fields, `IntervalSeconds` (default 5), `TimeoutMs`, `WarningThresholdMs`, `IsEnabled`, `IsCharted`
- `MonitorCoordinator`: one `PeriodicTimer` + `EventDetector` per enabled host
- Events: Connected / Outage / Recovery / HighLatency → Diagnostics + optional tray (when window not visible)

---

### 3. Hosts explorer (left pane)

- Glyph, display name, address/IP, min/avg/max, status, chart toggle
- Add / Properties dialogs; context menu (edit, chart, pause host, simulate, remove)
- Click charted host → scroll chart stack to that card

---

### 4. Menu bar (as built)

- **File** — Import Hosts…, Export Hosts…, Export Data (CSV/JSON)…, Save Chart Image (PNG/JPG)…, Exit  
- **Edit** — Select All Charts, Copy Chart Image, Host Properties…  
- **View** — Hosts / Diagnostics / Toolbar / Status Bar toggles, App Theme, App Settings… (`Ctrl+,`), Reset Layout  
- **Tools** — Simulate Loss / Latency, Test Tray Notification, Open Data Folder  
- **Help** — About SonarPing (title **SonarPing**; version / author / company; Open Data Folder)

---

### 5. Toolbar & status bar

- Add host, Start/Stop monitoring, export / pane toggles (Fluent toolbar styles)
- Status: live monitoring state, error/warning badges (focus Diagnostics), host summary, memory

---

### 6. Synchronized multi-chart stack

- Shared timeline: zoom segments, Live, select-all, export
- `ChartTimelineCoordinator` time-locks all `HostChartViewModel` cards
- Spike-preserving downsample for long windows; hover tooltip clamped inside plot
- **Export samples:** CSV/JSON Local/UTC; if no chart checked → all currently charted hosts
- **Export / copy chart image:** PNG or JPEG composition (`ChartImageComposer`)

---

### 7. Diagnostics pane

- Signal-only list: Icon | Time | Hostname | Message  
- Filter chips, search, **Latest** (scroll to newest + resume auto-follow), Copy / Copy all / Clear  
- **No Pause control** — scrolling away freezes viewport; events still append (in-memory cap 500; full history in SQLite)  
- Click row → center timeline on timestamp, select host, enable chart if needed, **scroll chart stack to host**

---

### 8. Storage (as built)

#### Single SQLite database — `%LocalAppData%\SonarPing\sonarping.db`

| Store | Contents |
|---|---|
| **`settings` table** | True **key/value** scalars (`AppTheme`, `WindowWidth`, `DefaultIntervalSeconds`, …) plus `ProfileSchema=3` |
| **`hosts` table** | One row per `HostConfig` (probe fields, interval, enabled/charted, `sort_order`) |
| **`ping_samples`** | Per-probe telemetry (`host_id`, probe type, RTT, status text, …) |
| **`diagnostics`** | Signal events |

- Legacy **`AppSettings` JSON blob** (single settings row) migrates once into KV + `hosts`, then the blob key is deleted.
- Stage 1 KV / `settings.json` still migrate into the same profile.
- **JSON files:** host list Import / Export only (`HostsExportDocument`), not the live app profile.

#### Shell / process extras

- `WindowPlacementTracker` — restore size/position/maximized on activate  
- `SingleInstanceGuard` + `Program.Main` — second launch activates existing instance  
- Tray: outage/recovery toasts suppressed when main window is visible  

---

## Architecture (as built)

```mermaid
flowchart LR
  Shell[MainWindow Shell] --> MainVM[MainViewModel]
  MainVM --> SettingsSvc[SettingsService]
  MainVM --> Coord[MonitorCoordinator]
  MainVM --> Timeline[ChartTimelineCoordinator]
  MainVM --> DiagVM[DiagnosticsViewModel]
  MainVM --> Tray[TrayService]
  MainVM --> Export[ExportService]
  MainVM --> ChartImg[ChartImageComposer]

  Coord --> Probes[Icmp Tcp Dns Ntp Snmp Http Grpc]
  Coord --> Detectors[PerHost EventDetector]
  Coord --> Db[(SQLite)]
  SettingsSvc --> Db
  DiagVM --> Db
  Timeline --> Charts[HostChartViewModel Stack]
  Charts --> Db
  Export --> Db
  ChartImg --> Charts
```

---

## Implementation phases (completed)

| # | Phase | Outcome |
|---|-------|---------|
| 1 | Storage & models | SQLite settings blob + hosts + samples + diagnostics; legacy migration |
| 2 | Probe engine | All seven probe types; per-host coordinator; Starlink Dishy PoP hardened |
| 3 | Workbench shell | Menus A, toolbar, status, panes, theme, layout + window metrics |
| 4 | Hosts pane | List template, add/edit, context menu, chart toggle |
| 5 | Multi-chart | Synced timeline, downsample, image export/clipboard |
| 6 | Export & diagnostics | CSV/JSON; Latest; click-to-host chart scroll |
| 7 | Tray & packaging | Notifications policy, single-instance, .NET 10 unpackaged EXE |

---

## Decisions (resolved)

1. **Default chart height:** `220` px (configurable in App Settings / settings blob).  
2. **Host list min/avg/max:** Live rolling recent samples on the host row (not viewport-bound).  
3. **Workspace files:** No full workspace Open/Save; **Import / Export Hosts** JSON + auto-persist hosts in SQLite.  
4. **Export with nothing selected:** Export **all currently charted** hosts.  
5. **Simulate helpers:** Kept under **Tools** and host context menu.  
6. **Stage 1 DB:** Migrated automatically where possible; settings moved into SQLite blob.

---

## Follow-ups (deferred / not Stage 2)

- In-app DB browser / last-N sample popup for a host  
- Additional Starlink Dishy probe modes beyond PoP (mode id namespace ready: `StarlinkDishy*`)  
- Diagnostics “N new” badge / hide Latest when already at end  
- SNMPv3  
- Optional bulk `get_history` for Starlink (not required for PoP path monitoring)
