# SonarPing Stage 3 Plan — Subnet Host Scan

<p align="center">
  <img src="assets/sonarping-icon.jpg" alt="SonarPing icon — navy disc with teal sonar rings and a lime ping pulse" width="128" />
</p>

## Status

**Implemented** for app **v1.1.0** (branch `stage3`, merged to `main`), with follow-up fixes in **v1.1.1** and **v1.2.0**. Builds on Stage 2 (`PLAN-stage2.md`) / **v1.0.0**.

As-built notes beyond the original sketch:

- Scan UI is a code-built secondary `Window` (`Views/SubnetScanWindow.cs`) with a custom title bar, one Segoe command row (Adapter / Subnet / Start Scan), and a status strip. The results grid sits on a card with a sticky header; IPs and RTT use Cascadia Mono.
- Toolbar **Scan for hosts** sits immediately before Start/Stop. In the **Tools** menu, **Scan for hosts…** is the first item, above Start/Stop.
- After Done/Stopped, green cells highlight on hover, keep the standard pointer, and show a tooltip such as `Click to add 192.168.1.1 as ICMP`. Click still adds the host and probe type; the popup stays open.
- Removing a workbench host asks for confirmation, then deletes that host’s `ping_samples` and `diagnostics` rows.

### Post-release fixes

**v1.1.1**

- **Scan for hosts night theme:** the results card, header, and rows used the default (light) brushes, so they stayed whitish in Dark mode. Brushes now resolve from the active Dark/Light theme dictionary and refresh on theme change.
- **Tools menu order:** **Scan for hosts…** moved above Start/Stop.

**v1.2.0**

- **7d zoom hang:** at 7d every chart reloaded its whole week of samples (about 221k rows across 8 hosts) on the UI thread, and Live follow repeated that for every chart on every new sample, so the app stopped responding. Now:
  - Chart data loads and downsamples on a background thread; the UI thread only draws (`HostChartViewModel`).
  - At most one load runs per chart; requests that arrive mid-load collapse into one follow-up pass.
  - Each chart keeps its loaded window and fetches only newer samples as Live follow advances, using a light `timestamp / success / rtt` query (`SampleRepository.GetChartPoints`, `Models/ChartPoint`).
  - Live follow redraws every sample up to 1h, about every 5 s at 4h, and about every 30 s at 24h / 7d (`ChartTimelineCoordinator`). The 10 s status timer picks up held-back samples.

---

## Product summary (Stage 3)

Add a **Scan for hosts** discovery flow in a secondary window: pick a NIC, confirm/edit the subnet, run a **raw ICMP directed-broadcast** collect (warmup + multi-reply discovery), **multi-probe broadcast responders first**, then a fast concurrent sweep of remaining IPs, and review responders in a grid. After the scan finishes, clicking a response cell adds that host into the main workbench with a sensible probe preset; Close returns to monitoring.

Also extend the workbench probe set with first-class **SSH** and **Telnet** ping types (TCP connect to 22 / 23 with clear labels), so scan columns and Host Properties stay aligned.

This is **discovery**, not continuous monitoring. Monitoring stays on the main window’s host list + charts.

---

## Entry points

| Surface | Action |
|---------|--------|
| Toolbar | Button **Scan for hosts** immediately before Start/Stop |
| Menu | **Tools → Scan for hosts…** |

Both open the same popup and give it focus.

---

## UI — Scan popup

**Window type (decided):** secondary **`Window`** (not `ContentDialog`). Owned by / opened from main window, activates on open, resizable for the wide grid; does not create a second tray/instance path. Close / × cancels an in-flight scan.

```text
+----------------------------------------------------------------------+
| Scan for hosts                                                  [×]  |
+----------------------------------------------------------------------+
| Adapter:  [ Ethernet 2 — 192.168.1.42 /24                ▾ ]         |
| Subnet:   [ 192.168.1.0/24                                ]         |
|                                                                  |
| [ Start Scan ]   Progress: 128 / 254 · ICMP · 00:12                  |
|                                                                  |
| IP ★          ICMP   SSH:22  Telnet:23  DNS:53  HTTP  HTTPS  …       |
| 192.168.1.1   ● 12ms ● 3ms   —          ● …     ● …   ● …            |
| 192.168.1.10  ● 1ms  —       —          —       ● …   —              |
| …                                                                    |
+----------------------------------------------------------------------+
| Status: Ready / Scanning / Stopped / Done · N hosts found            |
| ★ = already in workbench                        [ Close ]            |
+----------------------------------------------------------------------+
```

### Controls

1. **Adapter dropdown** — up / connected IPv4 LAN & Wi‑Fi adapters (skip loopback, tunnel-only, down). Display: `Name — address/prefix`.
2. **Subnet field** — auto-filled from selected adapter’s IPv4 + prefix (e.g. `192.168.1.0/24`). **Editable** (CIDR or single host). **Adapter change always overwrites** the subnet field from that NIC. User may then edit to another range or host.
3. **Start Scan / Stop Scan** — same toggle button (label flips). Stop cancels in-flight work promptly.
4. **Progress** — hosts attempted / total, current phase, elapsed time.
5. **Results grid** — only IPs with **at least one** successful response. Sorted numerically by IPv4. Rows that match an existing workbench host (same IP) are **highlighted** (badge/★); user can still add a **different** probe type for that IP.
6. **Close** — explicit button + chrome close; cancel in-progress scan; return focus to main. Does **not** remove hosts already added during the session.

### Interaction rules

- **While scanning:** grid is view-only. Clicks on green cells do **nothing** until the scan reaches **Done** or **Stopped** (complete enough that results are final for this run).
- **After scan complete/stopped:** click a **successful** cell → add host. Empty cells inert.
- Successful cells highlight on hover. The pointer stays the standard arrow. A tooltip names the host and probe type, e.g. `Click to add 192.168.1.1 as SSH:22`.
- Popup **stays open** after add so the user can multi-add.

### Grid columns (v1)

| Column | Scan method | Add-host mapping |
|--------|-------------|------------------|
| ICMP | ICMP echo | `Icmp` |
| SSH:22 | TCP connect | New `Ssh` (or `Tcp` port 22 with SSH label — prefer dedicated **`Ssh`**) |
| Telnet:23 | TCP connect | New **`Telnet`** |
| DNS:53 | UDP DNS query to that IP as server | `Dns` |
| HTTP:80 | TCP connect | `Http` → `http://{ip}/` |
| HTTPS:443 | TCP connect | `Http` → `https://{ip}/` |
| SMB:445 | TCP connect | `Tcp` port 445 |
| RDP:3389 | TCP connect | `Tcp` port 3389 |
| NTP:123 | UDP NTP (reuse `Ntp` probe lightly) | `Ntp` |
| SNMP | UDP SNMPv2c GET, community **`public`** | `SnmpV2c` (community `public`; user can refine in Host Properties) |

Cell success: **green indicator** + **RTT ms** only (v1). Dash when no response. No row if every probe fails.

**SNMP “available” rule:** any parseable SNMP **response** from that IP counts as success — including wrong-community / authorization errors, unsupported PDU, or other agent rejections. That proves an SNMP service is present and is enough to mark the cell green and offer add-host. **Timeout / no UDP reply** = not available. Successful GET with varbinds is also green (same as today for monitoring).

---

## New workbench probe types: SSH & Telnet

Stage 3 adds probe modes so Host Properties / charts / diagnostics match scan columns:

| `ProbeType` | Behaviour | Default port |
|-------------|-----------|--------------|
| `Ssh` | TCP connect (same engine as `Tcp`, distinct label + default port) | 22 |
| `Telnet` | TCP connect | 23 |

Implementation: thin wrappers or shared `TcpConnectProbe` with type discriminator — avoid duplicating socket logic. Host editor: show SSH / Telnet in the probe dropdown; port editable.

---

## Scan behaviour

Goal: **find live hosts and fill probe columns as fast as practical**, while still covering the whole subnet. Prefer early rows for machines that already answered broadcast ICMP (highest chance they are up and interesting).

### On-link vs off-link (adapter vs edited target)

Compare the scan target to the **selected adapter’s IPv4 prefix** (on-link LAN/Wi‑Fi).

| Case | Behaviour |
|------|-----------|
| **On-link** (target network ⊆ adapter prefix, or same subnet) | Full **A → B → C** (broadcast discovery + priority + remainder). |
| **Off-link** (edited subnet/host outside adapter prefix) | **Skip Phase A** (no directed-broadcast). Routers generally do **not** forward directed broadcasts (historical directed-broadcast forwarding disabled by default; RFC 2644 / common practice). Unicast probes still work **via the gateway / normal routing**. |
| **Single host** (`/32` or bare IP) | No broadcast. One-host unicast multi-probe (all columns). Off-link single host = same, through gateway. |

Status line should indicate mode when relevant (e.g. “Off-link — unicast via gateway, broadcast omitted”).

### Phase A — Raw ICMP directed-broadcast listen (**on-link only**)

1. Open a **raw ICMP listener** on the selected adapter (Windows: raw/`SocketType.Raw` + ICMP, or equivalent receive path that yields **every** echo reply with **source IP** + timing). Do **not** rely on `System.Net.NetworkInformation.Ping` for multi-reply broadcast collection.
2. Send one (or a small burst of) ICMP echo(s) to the subnet **directed broadcast** (e.g. `192.168.1.255`).
3. Collect replies for a short window (e.g. **300–800 ms**, cancellable). Filter to sources inside the scan subnet.
4. For each reply source:
   - create/update a results **row**,
   - mark **ICMP** green with RTT,
   - enqueue that IP into the **priority host queue** (Phase B).
5. Side effect: warmup / ARP population for the segment.
6. **Privilege note:** raw ICMP often requires **Administrator** (or an installed capability). If raw open fails on an on-link scan, fall back to unicast-only sweep + status tip (“Run as Administrator for full broadcast discovery”).

No ARP/`SendArp` enrichment beyond what the OS learns from this traffic.

### Phase B — Priority multi-probe on broadcast responders (first)

**Only when Phase A ran and produced responders.** Scan those hosts’ remaining columns first (SSH, Telnet, DNS, HTTP/HTTPS TCP, SMB, RDP, NTP, SNMP). ICMP already filled; optional unicast ICMP refresh if RTT missing.

Off-link / single-host / no broadcast replies → skip B (nothing to prioritize).

### Phase C — Remaining IPs (full probe set) / unicast sweep

- Expand CIDR to host addresses (exclude network & broadcast for normal masks; `/31`/`/32` / bare IP → that host only).
- **On-link queue:** Phase B priority IPs first, then remaining IPs ascending (skip finished).
- **Off-link / no Phase A:** all target IPs ascending; each gets **ICMP + all columns** via unicast through the OS route table (gateway as needed).
- **Self IP:** include if in range; ★ if already a workbench host.

### Large subnets — two-tier confirm (not a hard refuse)

1. **Warning** when host count **&gt; 256**: explain duration/load; confirm to proceed.
2. **Second “are you sure?”** when host count **&gt; 4096**: stronger copy; confirm again.
3. Lower concurrency / show longer ETA for huge ranges (`/16` ≈ 65k). Do not hard-refuse `/16`.

### Fast concurrent engine (chosen scheme)

Use an **async worker pool + shared raw ICMP demux**, not one thread-per-host forever.

| Piece | Design |
|-------|--------|
| **Host workers** | `SemaphoreSlim` (or `Channel` + N consumers) capping **in-flight hosts** — default **64**, scale down on huge subnets (e.g. 32 above 4096 hosts). Each worker pulls next IP from the priority-then-remainder queue. |
| **Per-host probes** | Run **TCP columns in parallel** (cheap connects); run **UDP probes (DNS/NTP/SNMP) in parallel** with short timeouts; avoid saturating one IP with dozens of serial waits. Cap **per-host** parallel probes (e.g. 4–6) so one host cannot hog the pool. |
| **ICMP unicast (Phase C)** | Prefer **one shared raw ICMP socket** (same listener as Phase A): workers send echo with distinct IDs/sequences, demux replies by id → complete a `Task`. Far fewer syscalls than `new Ping()` per host. Fallback: pooled `Ping` if raw unavailable. |
| **TCP** | `Socket.ConnectAsync` with linked timeout CTS (~500–800 ms). No full HTTP. |
| **UDP** | Fire request, await matching reply or timeout; no retry storms in v1 (single attempt). |
| **Results** | Thread-safe merge into row/cell model; UI updates via dispatcher batching (throttle grid churn). |
| **Stop / Close** | One root `CancellationToken`; workers exit; sockets closed; partial results kept, cell-add still only after Done/Stopped. |

**Why this shape:** broadcast+raw listen discovers the live set cheaply; priority multi-probe makes the grid useful early; bounded host concurrency + parallel cheap TCP + shared ICMP demux maximizes throughput without opening tens of thousands of sockets at once.

### Probe semantics (discovery)

| Probe | Notes |
|-------|--------|
| ICMP | Phase A: raw listener on directed-broadcast replies. Phase C: unicast via shared raw demux (or `Ping` fallback) |
| TCP columns (22/23/80/443/445/3389) | **Connect only**; record connect RTT. HTTP/S add-host still creates full `Http` targets |
| UDP:53 | Real DNS-shaped query; **require a usable DNS response** |
| NTP:123 | Minimal NTP exchange / light `Ntp` path |
| SNMP | SNMPv2c GET, community **`public`**. **Any SNMP response** (incl. rejection) = available; timeout only = down |

Orchestration: `SubnetScanService` (phases A→B→C) + `RawIcmpSession` + results → `SubnetScanViewModel`.

---

## Add host from grid

Only when scan is **Done** or **Stopped**, on successful cell click:

1. New `HostConfig` (GUID id).
2. Address = IP; probe/port/URL from column mapping.
3. Display name default = IP.
4. Enabled/charted defaults match **+ Host**.
5. Persist via `hosts` table; insert into hosts pane; start monitoring only if workbench already running (same as + Host).
6. Duplicate key: **same IP + same probe type** (and port/URL where relevant) → select existing / toast; no second row. Different probe type for same IP → **allowed**.
7. Refresh ★ highlight for that IP after add.

---

## Non-goals (Stage 3)

- Continuous / scheduled discovery  
- IPv6 subnet scan  
- Persisting scan history to SQLite  
- Arbitrary custom port lists (fixed column set above)  
- ARP-only discovery  
- Real HTTP(S) requests during scan (TCP connect only)  
- SNMP community field on the scan UI (fixed `public` for discovery)

---

## Implementation sketch

| Area | Notes |
|------|--------|
| `ProbeType` + probes | Add `Ssh`, `Telnet`; wire Host Editor / glyphs |
| `Services/Network/NetworkAdapterInfo.cs` | Enumerate IPv4 adapters |
| `Services/Network/SubnetMath.cs` | CIDR → hosts; size for warning |
| `Services/Network/RawIcmpSession.cs` | Raw send/listen, broadcast collect, unicast demux by icmp id |
| `Services/Network/SubnetScanService.cs` | Phases A→B→C, worker pool, cancel |
| `ViewModels/SubnetScanViewModel.cs` | Adapters, progress, rows, add-host commands |
| `Views/SubnetScanWindow.cs` | Code-built secondary window UI + grid |
| `MainPage` / Tools / toolbar | Entry points; scan button before Start/Stop |
| Host remove | Confirm, then purge that host’s samples and diagnostics |
| Diagnostics | Scan started / stopped / N found; raw-ICMP privilege tip if needed |

---

## Testing checklist

- [x] Adapter change always refreshes subnet; user edit after that can go off-link
- [x] Off-link / single-host: no directed-broadcast; unicast via gateway works; status shows mode
- [x] Empty result set shows Firewall / admin / ICMP tip
- [x] &gt;256 hosts: first warning confirm; &gt;4096: second “are you sure?”; both can still proceed (no hard refuse)
- [x] Raw directed-broadcast: multiple in-subnet reply sources → rows + ICMP green; privilege fallback behaves clearly
- [x] Broadcast responders multi-probed **before** remaining IPs; grid fills early with live hosts
- [x] Worker-pool concurrency respects Stop/Close; no runaway socket growth on `/16`
- [x] SNMP: community rejection / error PDU still marks SNMP cell available; silence/timeout does not
- [x] Only responders listed; IP sort; ★ for existing hosts
- [x] Cell click ignored until scan Done/Stopped; then add works; multi-add; popup stays open
- [x] Green cells highlight on hover, keep the standard pointer, and show host + probe-type tooltip
- [x] SSH/Telnet selectable in Host Properties; scan columns map correctly
- [x] HTTP/HTTPS add creates `Http` hosts despite TCP-only scan
- [x] Duplicate same IP+probe blocked; different probe allowed
- [x] Stop/Close cancel cleanly; single-instance unchanged
- [x] Remove Host confirms, then purges that host’s samples and diagnostics
- [x] Scan for hosts card and grid follow Dark and Light themes (v1.1.1)
- [x] 7d zoom with a week of data across 8 hosts stays responsive; rapid zoom switching and Live follow do not stall the UI (v1.2.0)

---

## Decisions (resolved)

1. **Subnet size:** allow larger than `/24` (not hard cap). **Warn** if &gt;256 hosts; **second “are you sure?”** if &gt;4096.
2. **HTTP/HTTPS scan columns:** **fast TCP connect only**; add-host still uses `Http`.
3. **Cell click:** **disabled until scan complete** (Done or Stopped).
4. **Known hosts:** **highlight** in grid; allow adding **other** probe types for same IP.
5. **Columns:** full set — ICMP, SSH:22, Telnet:23, DNS:53, HTTP:80, HTTPS:443, SMB:445, RDP:3389, NTP:123, SNMP — plus new workbench types **SSH** and **Telnet**.
6. **Broadcast ICMP:** **raw ICMP listener** collects every directed-broadcast reply (source IP + RTT) for warmup **and** discovery. No ARP enrichment.
7. **Scan order:** **Phase B** = full multi-probe on broadcast responders **first**; **Phase C** = remaining IPs (ICMP + all columns). Shared async worker pool + shared ICMP demux for speed.
8. **UI chrome:** secondary **`Window`**.
9. **SNMP scan:** community fixed **`public`**. Any SNMP **response** (including rejection / bad community / error PDU) = cell available; timeout only = down.
10. **After add:** popup **stays open** (multi-add).
11. **Cell stats (v1):** RTT ms only.
12. **UDP:53:** require a usable DNS response (not “any UDP”).
13. **Raw ICMP privilege:** require admin/capability when possible; degrade to unicast-centric sweep with status tip if raw open fails.
14. **Adapter → subnet:** changing adapter **always overwrites** the subnet field from that NIC; user may edit afterward.
15. **Off-link edit:** if target is outside the adapter’s on-link prefix → **omit broadcast** (RFC/common practice: directed broadcast not routed); **unicast host scan via gateway**. Single host (`/32` / bare IP) = no broadcast, one-host multi-probe.
16. **Empty-result tip:** yes — short Firewall / run-as-admin / ICMP blocked hint when zero hosts found.

## Open decisions (remaining)

None.

---

## Follow-ups (not Stage 3)

- Persist last adapter / subnet / column toggles in settings KV  
- Export scan results CSV  
- User-defined extra ports  
- IPv6  
- ARP table enrichment
