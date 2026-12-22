# SonarPing Stage 4 Plan — iperf3 client/server and internet speed test

<p align="center">
  <img src="assets/sonarping-icon.jpg" alt="SonarPing icon — navy disc with teal sonar rings and a lime ping pulse" width="128" />
</p>

## Status

**Planned** for app **v1.3.0** (branch `stage4`). Builds on Stage 3 (`PLAN-stage3.md`) / **v1.2.0**.

---

## Product summary (Stage 4)

Add two **Tools** flows:

1. **iperf3** — one secondary window with **Client** and **Server** tabs.
   - **Client:** SonarPing talks to a remote `iperf3 -s` (or another SonarPing Server tab). Protocols: **TCP** and **UDP**. Directions: upload (default), download (`-R`), optional bidirectional.
   - **Server:** listen like `iperf3 -s` so another host can run `iperf3 -c` (or SonarPing Client) against this PC. One remote client at a time. TCP and UDP.
2. **Internet speed test** — a separate window that runs a **Cloudflare** HTTPS download/upload + idle latency test. No remote iperf3 server required.

Client tests and internet speed tests are one-shot diagnostics, not continuous monitoring. The iperf3 Server tab is a listener that stays up until Stop or Close. Results stay in that tool’s window for the session.

SCTP is out of Stage 4. Windows has no kernel SCTP stack, and iperf3 `--sctp` is not usable here.

---

## Decisions (resolved)

1. **Engine:** native C# iperf3 **client and server** in-process (Windows sockets). No bundled `iperf3.exe`.
2. **Public test:** consumer **internet speed test** (Cloudflare), not a public iperf3 picker.
3. **SCTP:** omitted from Stage 4.
4. **UI:** two separate Tools options and two secondary modeless windows, same pattern as Scan for hosts. iperf3 and internet speed are not combined in one window.
5. **iperf3 roles:** Client and Server are tabs in the same iperf3 window, not a third Tools item.

---

## Why this shape

Scan for hosts already proved the secondary-window pattern: [`Views/SubnetScanWindow.cs`](src/SonarPing/Views/SubnetScanWindow.cs), [`MainPage.OnScanForHostsClick`](src/SonarPing/MainPage.xaml.cs), cancel on Close, theme refresh, owner HWND.

A native client and server keep the unpackaged single-file EXE, avoid Cygwin/`iperf3.exe`, and can push live interval samples into the UI. The iperf3 control channel is TCP + cookie + JSON; that is implementable in C# on both ends, and interoperates with a normal Linux/FreeBSD/macOS/Windows `iperf3`.

Putting Client and Server in one window matches iperf3 itself (`-c` vs `-s`) and keeps the Tools menu to two Stage 4 items. The Server tab is a long-running listener; switching to Client does not stop it. Close stops the listener.

Cloudflare is the public path because it is HTTPS, anycast (nearest PoP, including Australia), and does not need a user-run server. Unauthenticated `GET https://speed.cloudflare.com/__down?bytes=N` currently works; Cloudflare’s newer Network Quality docs also describe token auth, so the client must fail clearly on 401/403.

---

## Entry points

Tools menu, immediately under **Scan for hosts…**, in this order:

1. **Scan for hosts…**
2. **iperf3…**
3. **Internet speed test…**

Toolbar, immediately after **Scan for hosts**, before Start/Stop:

1. Scan for hosts
2. iperf3
3. Internet speed test

Each tool has its own singleton window. A second click activates the existing window for that tool. The two windows may both be open. Starting a test while the other tool is already running a test asks for confirm, because both load the same path.

---

## UI — iperf3 window

Code-built `Window` matching scan chrome (Mica, custom title bar, Dark/Light brushes, owner attach, center on owner). Tabs: **Client** | **Server**. Switching tabs does not stop a listening server. Close stops a running client test and the server listener.

### Client tab

```text
+------------------------------------------------------------------+
| iperf3                                                      [×]  |
+------------------------------------------------------------------+
| [ Client ]  [ Server ]                                           |
| Host [ 192.168.1.10          ]  Port [ 5201 ]                    |
| Protocol [ TCP ▾ ]  Direction [ Upload ▾ ]  Duration [ 10 ] s    |
| Streams [ 1 ]   UDP bitrate [ 0 = unlimited ]                    |
| Adapter [ Ethernet 2 — 192.168.1.42 ▾ ]  (optional bind)         |
|                                                                  |
| [ Start test ]   00:04 / 00:10 · TCP upload · 842 Mbps           |
|                                                                  |
| Interval   Transfer     Bitrate                                  |
| 0–1 s      105 MBytes   881 Mbps                                 |
| 1–2 s      101 MBytes   847 Mbps                                 |
| …                                                                |
| Summary: 838 Mbps sender · 831 Mbps receiver                     |
+------------------------------------------------------------------+
| Status: Ready / Connecting / Running / Done / Stopped / Failed   |
| Tests can saturate the link and disturb live ping charts. [Close]|
+------------------------------------------------------------------+
```

Confirm before start if workbench monitoring is running: the test will load the path and charts may show loss/latency.

### Server tab

```text
+------------------------------------------------------------------+
| iperf3                                                      [×]  |
+------------------------------------------------------------------+
| [ Client ]  [ Server ]                                           |
| Listen [ 0.0.0.0 / adapter ▾ ]  Port [ 5201 ]                    |
|                                                                  |
| [ Start server ]   Listening on 192.168.1.42:5201                |
| Allow inbound TCP and UDP 5201 if Windows Firewall prompts.      |
|                                                                  |
| Client 192.168.1.10 · TCP upload · 00:04                         |
| Interval   Transfer     Bitrate                                  |
| 0–1 s      105 MBytes   881 Mbps                                 |
| …                                                                |
| Last result: 838 Mbps                                            |
+------------------------------------------------------------------+
| Status: Idle / Listening / Running test / Stopped         [Close]|
+------------------------------------------------------------------+
```

Server stays listening after each completed test, same as `iperf3 -s`. A second remote client while a test is running gets busy / access denied.

---

## UI — Internet speed test window

Same chrome as the iperf3 window, with Cloudflare-only controls. No host, port, protocol, or adapter bind.

```text
+------------------------------------------------------------------+
| Internet speed test                                         [×]  |
+------------------------------------------------------------------+
| Provider: Cloudflare (nearest PoP)                               |
|                                                                  |
| [ Start test ]   Download · Upload · Latency                     |
|                                                                  |
| Download   312 Mbps                                              |
| Upload      48 Mbps                                              |
| Latency     14 ms                                                |
|                                                                  |
| Cloudflare sees this client IP for the test.                     |
+------------------------------------------------------------------+
| Status: Ready / Running / Done / Stopped / Failed         [Close]|
+------------------------------------------------------------------+
```

Same monitoring confirm as iperf3.

---

## iperf3 — native client

Remote side can be CLI `iperf3 -s`, another SonarPing Server tab, or a public iperf3 host pasted into the Host field:

```text
iperf3 -s
iperf3 -s -p 5201
```

SonarPing implements the iperf3 **client** state machine from the ESnet wiki:

1. TCP control connect to host:port (default **5201**).
2. Send 37-byte cookie.
3. `PARAM_EXCHANGE` → send JSON params (`tcp`/`udp`, `time`, `parallel`, `reverse`/`bidirectional`, `len`, `bandwidth`, `client_version`).
4. `CREATE_STREAMS` → open N data streams; each stream starts with the same cookie.
5. `TEST_START` / `TEST_RUNNING` → pump data for `time` seconds (default **10**, clamp 1–60).
6. `TEST_END` → `EXCHANGE_RESULTS` → `DISPLAY_RESULTS` → `IPERF_DONE`.
7. Handle `ACCESS_DENIED` (server busy), `SERVER_ERROR`, `SERVER_TERMINATE`.

**TCP:** default 1 stream, optional 1–8 parallel. Report sender and receiver Mbps from the results exchange. Interval rows about every 1 s from local byte counts.

**UDP:** iperf3 UDP header (seq + timestamp) so the server can compute jitter/loss. Default bitrate **0 = unlimited** (iperf3’s own UDP default is 1 Mbit/s, which is useless as a capacity test). Show bitrate, jitter, lost/total datagrams.

**Download:** set reverse so the server sends. **Bidirectional:** both directions in one run if the remote server is new enough; otherwise fail with a clear message.

**Bind:** optional local IPv4 from [`NetworkAdapterInfo.EnumerateIPv4LanAdapters()`](src/SonarPing/Services/Network/NetworkAdapterInfo.cs).

**Cancel:** Stop/Close cancels sockets promptly; partial interval rows stay.

**Out of scope for iperf3 v1:** authentication (`--username`), JSON log file, daemon/`-D`, one-off `-1`, SCTP, IPv6-only UI (IPv6 literal can still be typed if the stack accepts it).

---

## iperf3 — native server

SonarPing implements the iperf3 **server** side of the same state machine:

1. Listen on TCP port (default **5201**), optionally bound to one adapter IPv4 or all interfaces.
2. Accept one control connection; reject extras with `ACCESS_DENIED` while busy.
3. Read cookie, drive `PARAM_EXCHANGE` → `CREATE_STREAMS` → `TEST_START` → `TEST_RUNNING` → `TEST_END` → `EXCHANGE_RESULTS` → `DISPLAY_RESULTS` → `IPERF_DONE`.
4. Honour client params: TCP/UDP, duration, parallel streams, reverse, bidirectional, UDP bitrate/length.
5. After a test, return to Listening unless the user pressed Stop or closed the window.

**Firewall:** first listen on an unpackaged EXE often triggers the Windows Security Alert. The Server tab tells the user to allow inbound **TCP and UDP** on the chosen port. Stage 4 does not create firewall rules and does not require Administrator.

**Interop:** a CLI `iperf3 -c <this-pc>` must complete TCP and UDP tests against the Server tab; SonarPing Client must complete against CLI `iperf3 -s`.

**Loopback:** Client tab may target `127.0.0.1` while this instance’s Server tab is listening, as a local smoke test. If the Server tab is busy with another client, the Client tab gets the normal busy error.

Protocol reference: [IperfProtocolStates](https://github.com/esnet/iperf/wiki/IperfProtocolStates), `src/iperf_client_api.c`, and `src/iperf_server_api.c` in esnet/iperf.

---

## Internet speed test — Cloudflare

Primary provider for Stage 4: **Cloudflare**.

- Latency: small `GET /__down?bytes=0` (or 1000) samples; report median RTT.
- Download: `GET https://speed.cloudflare.com/__down?bytes=N`
- Upload: `POST https://speed.cloudflare.com/__up` with `Content-Type: application/octet-stream`
- Ramp sizes similar to Cloudflare’s public engine: 100 KB → 1 MB → 10 MB → 25 MB, stop a direction when a request already lasts ~1 s.
- Discard samples shorter than ~10 ms; final bandwidth = **90th percentile** of remaining samples.
- Subtract `Server-Timing: cfReqDur` when present.
- Stream bodies; do not buffer 25 MB on the UI thread.
- Show a short privacy note: Cloudflare sees the client IP for the test.

### Other public servers (listed, not all implemented)

These are useful suggestions; Stage 4 implements Cloudflare only.

- **Cloudflare Speed** — [https://speed.cloudflare.com](https://speed.cloudflare.com) — HTTPS, nearest anycast PoP. **Implemented in Stage 4.**
- **Measurement Lab NDT7** — Locate API `https://locate.measurementlab.net/v2/nearest/ndt/ndt7`, then WebSocket download/upload. Open data; more protocol work. **Follow-up.**
- **Public iperf3 (manual host field)** — user can still paste these into the iperf3 Client tab if they want a public iperf3 server:
  - `speedtest.syd12.au.leaseweb.net` ports 5201–5210 (Sydney, TCP, reverse)
  - `syd.proof.ovh.net` ports 5201–5210 (Sydney, TCP + UDP)
  - `sgp.proof.ovh.net` / `speedtest.sin1.sg.leaseweb.net` (Singapore)
  - `akl.linetest.nz` / `chch.linetest.nz` (New Zealand)
  - Directory: [https://iperf3serverlist.net](https://iperf3serverlist.net)
- **Not used:** Ookla Speedtest.net and Fast.com (no suitable public embed API for this desktop tool).

---

## Monitoring interaction

Client tests, inbound server tests, and internet speed tests are allowed while monitoring is running, after confirm. Do not auto-stop the workbench. Status copy warns that live charts can spike. If the other Stage 4 tool is already running a test, confirm again before starting. Starting the iperf3 listener itself does not need that confirm; an inbound test does.

---

## Non-goals (Stage 4)

- SCTP
- Bundled or shelled `iperf3.exe`
- Separate Tools item / window for iperf3 server
- Auto-creating Windows Firewall rules
- Public iperf3 server browser / live directory download
- M-Lab NDT7 client
- Persisting test history to SQLite
- Scheduled / continuous bandwidth tests
- iperf3 authentication

---

## Implementation sketch

| Area | Notes |
|------|--------|
| `Services/Network/Iperf3/Iperf3Client.cs` | Control + streams |
| `Services/Network/Iperf3/Iperf3Server.cs` | Listen, accept, one-client session |
| `Services/Network/Iperf3/Iperf3Protocol.cs` | Cookie, framed JSON, state bytes |
| `Services/Network/Iperf3/Iperf3Models.cs` | Params, interval, summary |
| `Services/Network/CloudflareSpeedTestClient.cs` | Latency / download / upload ramp |
| `ViewModels/Iperf3ViewModel.cs` | Client/Server tabs, progress, cancel |
| `ViewModels/InternetSpeedTestViewModel.cs` | Cloudflare run, progress, cancel |
| `Views/Iperf3Window.cs` | Code-built window, Client/Server tabs |
| `Views/InternetSpeedTestWindow.cs` | Code-built window, Cloudflare results |
| `MainPage` / Tools / toolbar | Two entry points; singleton windows |
| Diagnostics | Test started / finished / failed; no per-interval spam |

Version bump to **1.3.0** and README feature notes land with the implementation, not with this plan document.

---

## Testing checklist

- [ ] TCP upload/download against a local or LAN `iperf3 -s`; Mbps in the same ballpark as CLI iperf3
- [ ] UDP unlimited: bitrate, jitter, loss reported; Stop cancels
- [ ] Busy server → ACCESS_DENIED message
- [ ] Wrong host/port → connect failure, UI stays usable
- [ ] Server tab: CLI `iperf3 -c` completes TCP and UDP; second client while busy is denied; Stop/Close ends listen
- [ ] Switching Client/Server tabs leaves the listener running
- [ ] Firewall tip visible on the Server tab
- [ ] Cloudflare download/upload/latency complete; 401/network errors shown
- [ ] Close during a run cancels; second Tools click focuses that tool’s window
- [ ] iperf3 and Internet speed test open as separate windows from separate Tools items
- [ ] Dark/Light theme on both new windows
- [ ] Confirm dialog when monitoring is running, and when the other Stage 4 tool is already running a test

---

## Follow-ups (not Stage 4)

- M-Lab NDT7 as a second internet-speed provider
- Curated public iperf3 picker with UDP/TCP capability flags
- Persist last iperf3 host/port and last speed-test provider
- Export last result CSV
- iperf3 `-1` one-off server, daemon, authentication
- Optional Windows Firewall rule helper
- SCTP if a supported Windows path appears
