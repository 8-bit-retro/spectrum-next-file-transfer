# NXFT architecture

Developer overview. Normative detail lives elsewhere: wire format in [protocol.md](protocol.md), rationale
in [plan.md](plan.md), progress and hardware findings in [status.md](status.md). End-user instructions are
in [user-manual.md](user-manual.md).

## 1. The system in one picture

```mermaid
flowchart LR
    subgraph PC["Windows PC"]
        UI["WPF app<br/>(dual pane, queue)"]
        ENG["TransferEngine<br/>(runs every job)"]
        SRV["NextServer / NextLink<br/>TCP server, UDP discovery,<br/>retries, stats"]
        LFS["LocalFileSystem"]
        NFS["NextFileSystem<br/>(remote proxy)"]
        UI --> ENG
        ENG --> LFS
        ENG --> NFS
        NFS --> SRV
        SRV -. upcalls .-> ENG
    end

    subgraph NEXT["ZX Spectrum Next"]
        ESP["ESP-01 (ESP8266)<br/>AT firmware"]
        UART["UART<br/>115200 8N1, no flow control"]
        RPC["NXFT.NEX<br/>RPC executor + UI"]
        SD["SD card<br/>(esxDOS / NextZXOS)"]
        ESP <--> UART
        UART <--> RPC
        RPC <--> SD
    end

    SRV <-- "Wi-Fi: TCP 2350 (link)<br/>UDP 2351 (discovery)" --> ESP
```

Plain-text version of the data path for a PC → Next copy:

```
 App UI -> TransferEngine -> NextFileSystem -> NextLink --TCP--> ESP-01 --UART--> NXFT.NEX --> SD
   (F5)     (queue, recursion)  (OPEN_WRITE/WRITE/CLOSE)  (frames, CRC, retry)   (RX, reply after SD write)
```

### The one idea that shapes everything

**The PC is the master and runs every transfer**, including those started from the Next's keyboard. The
Next receives a request, does it, and replies. A Next-initiated copy is a `JOB` *upcall* asking the PC to
run the job. This keeps the Z80 code small: it is an RPC executor plus a UI, with no queueing, recursion or
conflict handling of its own.

## 2. Components

### 2.1 PC (`pc/`, C#, .NET 11)

| Project | Role | Depends on |
|---|---|---|
| `NextTransfer.Protocol` | Frame codec (`Framing`), CRC-16 / CRC-32 (`Checksums`), message encoders and decoders (`Messages`, `Payload`), constants. Pure, no I/O. | nothing |
| `NextTransfer.Core` | `NextServer` (TCP listener, UDP discovery responder), `NextLink` (request/response, sequence numbers, retries, timeouts, `LinkProfile` timing), `FileSystem` abstraction with `LocalFileSystem` and `NextFileSystem` (both `IChecksumFileSystem`), `TransferEngine` (queue, recursion, conflicts, move, cancel, progress, CRC-32 verify), `StagingArea` (drag-out temp folders), `UpcallDispatcher` (handles Next → PC requests) | Protocol |
| `NextTransfer.App` | WPF UI, MVVM. `ConnectionService` wires server, engine and file systems. View models per pane, queue and settings. Behaviours for drag and drop (including drag-out to Explorer) and rubber-band selection. Recycle Bin via `SHFileOperation`. Published as one self-contained exe by `pc/publish.ps1`. | Core, CommunityToolkit.Mvvm 8.4 |
| `NextTransfer.Simulator` | Console "fake Next" speaking the protocol against a local folder, with baud throttling and fault injection (`--corrupt`, `--drop`, `--corrupt-write`). Lets the PC side be developed and tested without hardware. | Core |
| `NextTransfer.Tests` | xUnit unit and integration tests; the integration tests run the simulator over loopback TCP. | all above |

Layering rule: `Protocol` knows nothing of sockets or files; `Core` knows nothing of WPF. Anything the
engine needs from the UI (for example sending deletes to the Recycle Bin, or asking about a conflict) comes
in through a delegate or interface.

### 2.2 Next (`next/`, C and Z80 assembly, z88dk)

| File | Role |
|---|---|
| `main.c` | Start-up, 28 MHz set/restore, link state machine (discover → connect → serve), main loop |
| `uart.asm` | ESP UART select, prescaler, byte and block read/write with inter-byte gap timeout |
| `crc.asm` | Table-driven CRC-16/CCITT-FALSE; CRC-32 (IEEE) with a 1 KiB table built per request inside the idle RX frame (0x6400) |
| `esp.c` | AT command layer: probe, hard reset, `ATE0`, `CIFSR`, UDP discovery, TCP connect, transparent mode |
| `proto.c` | Frame receive/transmit, NAK on CRC failure |
| `rpc.c` | One handler per request type, 4 file handles, last-reply cache for idempotent retries |
| `fs.c` | esxDOS / NextZXOS file calls: drives (only letters IDE_DOS_MAPPING reports mapped), paged LFN listing, stat, mkdir, delete, rename; errno → protocol error code |
| `cfg.c` | Reads and writes `NXFT.CFG`: `/SYS` on the current drive, else `D:/SYS`, else `C:/SYS` |
| `upcall.c` | Builds Next → PC upcalls (PC listing, JOB, PC mkdir/delete/rename) |
| `ui.c` | Two panes, key handling, prompts, resumable Next-side SD tasks |
| `tile.c`, `kbd.c` | Hardware tilemap text mode (80×32); keyboard matrix scan and queue |
| `mem.c` | Banked-memory pages (IDE_BANK), pane store, sorting |
| `prof.c` | Raster-line timing for the `STATS` request |

Build: `next/build.ps1` runs `zcc +zxn -subtype=nex -clib=sdcc_iy -startup=31` and treats warnings as
errors. Output is `next/build/NXFT.nex` (about 35 KB). `-Emulator` builds a CSpect variant with fixed memory
pages. **Never deploy that build to hardware.**

### 2.3 Tools and docs

`pc/src/NextTransfer.Bench` is a headless hardware bench: it hosts the PC side like the app and copies one Next file
to the PC repeatedly for a matrix of settings (max baud, READ delay, chunk, NXFT.CFG options it uploads), checks the
SHA-256 and logs where failed runs stopped, with each run's and stall's age since connect and since the last baud
switch (`--upload`/`--require-version` deploy a new NXFT first; `--reswitch` re-switches baud on the same connection
before every run). The WPF app must
be closed while it runs (both use TCP 2350). `tools/cspect.ps1` launches the CSpect emulator. `tools/sync.ps1` deploys via NextSync (not currently used).
`--direction up` copies a PC file to the Next and checks it with the Next's CRC-32. Jobs resume after a link loss as in
the app, and each result shows the resume count. `--trace S` logs `NextLink.Trace` (every frame sent with its attempt
and timeout, each socket read and the frames decoded, timeouts, NAKs, CRC errors, the fault) and every file-system
call, from the settle before a job until S s into it and for S s after each resume or link loss; outside those
windows it keeps the last 400 trace lines and writes them out at each link loss. `--quick-retry MS[:N]` sets
`NextLink.QuickRetryTimeout` (see §3.3); `--nudge MS` sets `NextLink.NudgeAfter` (one 0x00 byte after MS ms of
silence while a reply is awaited; tried and found not to help, status.md 6f) and `--no-stepdown` clears
`AutoStepDown`. `docs/` holds this document, the protocol, the plan and the running
status. `tools/release.ps1` builds and publishes a release (§8).

## 3. How it works

### 3.1 Connection

1. The Next probes the ESP with `AT`, resets it if silent, reads its own IP (`AT+CIFSR`).
2. **Discovery:** the Next broadcasts `NXFT?` on UDP 2351. The PC replies with its IP, TCP port and host
   name. If no reply arrives, the Next uses the `ip=` in `NXFT.CFG` or asks the user (key **P**).
3. The Next opens TCP to the PC on port 2350 and switches the ESP to **transparent mode**
   (`CIPMODE=1`, `CIPSEND`). From that point the UART carries the raw byte stream and the ESP does no
   `+IPD` parsing.
4. The PC sends `HELLO` (version, chunk size negotiation). Each retry cycle on the Next rediscovers the PC
   first, so a changed PC address is handled.

### 3.2 Framing and reliability

```
0xA5 | type | seq | len (u16 LE) | payload (len ≤ 4352) | CRC-16/CCITT-FALSE (u16)
```

- Receivers hunt for `0xA5` to resynchronise and discard frames with a bad length or CRC.
- Every request has a sequence number. A retry reuses it. The Next caches its last reply, so a repeated
  `WRITE` is answered from the cache and not written twice.
- A CRC failure produces a NAK so the sender retries at once rather than waiting for a timeout.
- The PC retries up to 8 times (timeout = 2 × wire time + 750 ms; most requests that touch the SD card,
  including READ and WRITE, add 10 s), then resets the link. The Next drops the link after 10 s with no valid frame, so a
  lost READ/WRITE reply is never retried before that. `NextLink.QuickRetryTimeout` (off by default; bench
  `--quick-retry`) gives READ and WRITE `QuickRetryAttempts` (3) first attempts of 2 × wire time + that value, and
  logs each request answered after a quick timeout. A partly written
  file is deleted on the Next (aborted write) and, on the PC, goes to a `*.nxft-part` file that is only
  renamed when complete.

### 3.3 Flow control without flow control

The ESP-01 module does not expose CTS/RTS, so nothing in hardware stops the ESP overrunning the Next. The
protocol substitutes a rule: **the Next receives a whole request, does its SD work, then replies; the PC
never sends again before that reply.** There is therefore never traffic arriving while the Next is
busy with the SD card. Cost: it is strictly stop-and-wait, one request in flight.

At higher baud rates the Next's own drawing is part of the same problem: a screen redraw takes far longer
than the 2.5 ms in which a 512-byte UART FIFO fills at 2 Mbaud. The **render budget** therefore applies:
after replying to `ECHO` or `SET_BAUD`, or to any request while a write handle is open (a PC→Next transfer, where
`PING` and `STATUS` replies are also followed by a 4 KB `WRITE`), the Next does not
draw until the next frame starts or 1 s passes; in the request window (frame complete, PC waiting) it draws
at most every 1/4 s, so progress and the X key still work during a transfer. `uart_read` has a ~67 T/byte
fast path for the same reason.

The ESP's side is the open problem: at high rates its passthrough can freeze in both directions during Next→PC
copies (status.md, phase 6). 0.9.4 adds two experimental NXFT.CFG options, both off by default because they are
board-dependent: `txpace=<bytes>,<us>` makes `uart_write` wait for the TX FIFO to empty (port 0x133B bit 4) after
each block and then pause, so the ESP sees gaps on the wire; `flow=<1..3>` sets port 0x163B bit 5 on the Next and
the flow-control flag of `AT+UART_CUR` on the ESP, but only above 115200, so start-up and recovery never depend on
it. With flow control on, a TX wait that never ends gives up after `uart_gap` frames (`uart_tx_stuck`) instead of
hanging. `esp_init` resets the UART (0x163B bit 7) before talking to the ESP. 0.9.5 adds `sleep=<0..2>`:
`apply_sleep` sends `AT+SLEEP=n` in command mode on every `esp_connect` and successful `esp_set_baud`, so a changed
value takes effect at the next connect or baud switch; `esp_init` shows the ESP's current mode (`AT+SLEEP?`).
`cfg_save` writes all three options back, so storing a new link speed no longer drops them.

### 3.3.1 Changing baud

After HELLO the PC climbs the ladder (stored rate first, then upwards, capped by *Max baud*, default **460800**:
ESP AT 1.2 stalls often enough at 2 Mbaud that 460800 is faster in sustained use; `AppSettings` lowers a stored
2 Mbaud once, via `SettingsVersion` 1). Each step is
`SET_BAUD` → the Next leaves transparent mode, retunes the ESP with `AT+UART_CUR` using the rate its divider
really produces, re-enters transparent mode → the PC waits 3 s and verifies with a 4 KiB `ECHO`. TCP decouples
the two UARTs, so an `ECHO` alone cannot prove the Next switched: if the switch failed on the Next side it answers
that `ECHO` with `ERROR Io` and the PC simply stays at the old rate. A step that fails on the wire rolls both ends
back (the PC explicitly, the Next after a 6 s revert timer) without faulting the link; the PC's recovery probe is a
small `ECHO`, not `PING`, so no upcall can be consumed by it. The
Next saves the rate once a real request has succeeded at it. During transfers the PC counts requests that
needed a retry and steps down one rung when more than 5 % of the last 64 did. The sequence is specified in
protocol.md §5.

### 3.4 Upcalls (Next → PC)

The PC is the only side that sends requests, so the Next can only speak when spoken to. The PC sends an
idle `PING` every 250 ms, and while a job runs one `PING` per second on a fixed schedule (a transfer never
leaves the link idle, and the Next's X key is a `CANCEL` upcall); the Next may answer with an upcall frame
instead of `PONG`. This is how the Next
browses the PC (`PC_LIST`), starts copies (`JOB`) and manipulates PC files. Only one upcall is pending
at a time.

The PC answers an upcall while holding the link, and the Next drops the link after 10 s of silence, so every
upcall handler must finish well inside 10 s. `PC_DRIVES` probes the drives in parallel and leaves out any that
has not answered within 1.5 s (`LocalFileSystem.DriveProbeTimeout`): a disconnected network mapping takes ~21 s
to report "not ready" and used to cost a link loss after every job.

### 3.5 A transfer, end to end

PC → Next, one file: `OPEN_WRITE` (size, timestamp, path) → n × `WRITE` (chunk 2–4 KiB) → `CLOSE(commit)`.
Next → PC: `OPEN_READ` → n × `READ` → `CLOSE`. Folders are walked recursively by the engine. `STATUS`
frames carry progress to the Next display. Conflict policy (ask, overwrite, skip, keep both) is applied
by the PC.

**Resume after link loss (phase 6f).** The ESP passthrough freezes now and then (status.md §6e). NXFT resets the
ESP and dials back in by itself. `TransferEngine.ReconnectAsync` (set by the app and the bench to
`NextServer.WaitForReconnectAsync`) lets a running job wait for that new connection (`ResumeWait`, 60 s;
`MaxResumes`, 10 resumes in a row with no bytes confirmed in between; a resume followed by progress resets the
count), swap the new `NextFileSystem` into `job.Source`/`Destination` and carry on. Planning and
per-item steps (stat, mkdir, conflicts, deletes for a move) are simply repeated. A file copy reopens only the side
on the dead link, at the last confirmed offset, through `IResumableFileSystem` (OPEN_READ offset, or OPEN_WRITE
resume on a partial file the Next kept); the PC side and its `.nxft-part` file stay open, and bytes already read but
not confirmed written are kept and re-sent. `TransferJob.Resumes` counts resumes, and each one adds a warning. A
Next without the resume capability behaves as before (the job fails). The simulator's `DropLinkAfterBytes` and
`ReconnectDelay` options reproduce this in the tests. `HoldReadReplyTail` / `HeldTailBytes` / `ReleaseHeldTail`
(CLI `--hold-tail n,…`, `--lose-tail`) withhold the last bytes of chosen READ replies, as the ESP does at a Next→PC
stall, and either send them with the next reply or lose them.

**CRC-32 verify (phase 7b).** With `TransferEngine.VerifyCrc` on (app setting, bench `--verify`), each copied file
is checked after `CLOSE`: both file systems compute the CRC-32 of their stored file (`IChecksumFileSystem`; the
Next answers `CRC32` by reading the file back from the card), in parallel and inside `WithResumeAsync`. A mismatch
copies the file once more and adds a warning; a second mismatch fails the job. `TransferJob.FilesVerified` counts
matches. The simulator's `CorruptWrites` (`--corrupt-write n,…`) flips a byte in chosen written files.

**Drag-out to Explorer (phase 7c).** Explorer only accepts real files and the source cannot learn the drop folder,
so a drag from the Next pane carries `FileDrop` paths in a fresh folder under `%TEMP%\NXFT\drag\<guid>`
(`StagingArea.StagedPaths`, using the engine's own `TopLevelName`) plus a `Preferred DropEffect` of Copy. In
`QueryContinueDrag`, when the button is released over a window of another process and the target accepts the
drop, `PaneDragDrop` enqueues an ordinary Copy job Next → staging folder and shows `StagingDialog` modally until it
ends; the drop then goes ahead (`DragAction.Drop`) and Explorer copies from staging, or is cancelled. OLE keeps the
mouse captured during that loop, but both Esc and a click on the dialog's Cancel button cancel the staging (checked
on hardware 2026-11-30). Drops inside the app use the in-process pane format
and are not staged. Staging folders older than 10 minutes are purged at start-up and exit. PC-pane drags carry
their real paths.

### 3.6 Next-side memory

Main RAM is full, so the Next app pages 8 KB banks in with `IDE_BANK` (10 pages: work, save, 4 per pane).
Slot 3 (0x6000) normally holds the work page with the receive buffer. The tilemap and font sit in page 11
(BASIC's contents are saved at start-up and restored on exit). The unused ULA screen memory (slot 2, never remapped)
holds the CRC-16 tables (0x4000), `tx_frame` (0x4200) and the larger UI buffers (0x5310–0x57DF). While a `CRC32`
request runs, its 1 KiB table occupies 0x6400–0x67FF inside the (then idle) RX frame buffer. Stack is about
2.5 KB (0xF54A–0xFF58), so recursion is
avoided (recursive delete is iterative with one directory handle open).

## 4. Languages, tools and dependencies

| Area | Choice | Notes |
|---|---|---|
| PC runtime | .NET 11 (`net11.0-windows` for the App, `net11.0` elsewhere), C# latest | STS release; SDK 11.0.100 |
| PC UI | WPF, Fluent theme via `Application.ThemeMode` | Still flagged experimental (`WPF0001`, suppressed in the App project) |
| MVVM | CommunityToolkit.Mvvm 8.4.2 | the only runtime NuGet dependency |
| Tests | xUnit 2.9.3, Microsoft.NET.Test.Sdk 17.14.1, coverlet | |
| Warnings | `TreatWarningsAsErrors` in `pc/Directory.Build.props` | |
| Next toolchain | z88dk (v26997, 2026-11-11) in `C:\z88dk`, SDCC, `zcc +zxn`, C plus Z80 asm | Windows Smart App Control must be off or it blocks the z88dk binaries. This build links `__divulong` from the sdcccall(1) `l/xcc` runtime; `next/src/divulong.asm` overrides it (check `__code_l_xcc_size` = 0 in the map) |
| Emulator (optional) | CSpect 4.5.1 | Checks rendering and keys only: its esxDOS file calls and ESP emulation are too limited for transfers |
| Target hardware | Spectrum Next KS1/KS2/KS3, core 3.03.x, ESP-01 AT firmware 1.2.0.0 | AT firmware must support `UDP broadcast` and `CIPMODE`; `AT+UART_CUR` is needed for the planned baud increase |
| State | `%APPDATA%\NXFT\settings.json` (PC), `/SYS/NXFT.CFG` (Next) | |

## 5. Limitations

### Speed

| Limit | Detail |
|---|---|
| **Baud rate: 115200 at 0.6** | The ESP-01 powers up at 115200 and the Next UART derives its rate from the video clock via a prescaler. Throughput there is **UART-bound** at about 8.7–9.1 KB/s (raw line speed 11.5 KB/s). Measured on hardware: a 4106-byte frame takes about 356 ms on the wire. |
| Higher baud rates (from 0.7) | Ladder 115200 → 230400 → 460800 → 921600 → 2 Mbaud via `AT+UART_CUR` with automatic step-down (§3.3.1). Without flow control the ceiling is set by the Next's 512-byte UART FIFO, the ESP's buffering during Wi-Fi stalls and the Z80 receive loop. Checkpoint 2a (0.8): 2 Mbaud with 0 CRC errors, 38.5 KB/s PC→Next and 50.4 KB/s Next→PC. |
| Stop-and-wait | One request in flight, so every chunk pays a round trip (Wi-Fi, ESP, Z80 loop). At 2 Mbaud a 4 KiB request costs 72–98 ms, of which only ~20 ms is wire time: ≈ 30 ms `gap` (reply sent → next request received), SD ≈ 24 ms on writes. Measured PC→Next RTT ≈ 33 ms + 16 ms per KiB (chunk 2048: 65 ms, 4096: 98 ms). The Next redraws between READs; that costs nothing, as it overlaps the PC's turnaround. |
| ESP passthrough stall (checkpoint 2b) | With AT 1.2.0.0 at 2 Mbaud, the ESP's passthrough stops forwarding in both directions (its TCP side stays up and keeps redialling) when READ requests and replies follow each other too closely: after ~600 KB with chunk 2048 always, and with chunk 4096 when the Next sends each reply immediately. 4096 with the Next redrawing between READs (≈ 18 ms, overlapping the PC's turnaround) passed at first, as did a fixed 5–20 ms delay before each reply (slower, as the delay is in series), but later 4096 runs with 0 and 5 ms delay stalled too: the pause makes the stall rarer, not impossible. Open issue. PC→Next never stalled. Hence chunk 4096 by default, the optional READ delay byte, and the Next's recovery (no reply to AT after a lost link → hard-reset the ESP). The ≈ 30 ms `gap` per request is the ESP and Wi-Fi turnaround (the PC sets `NoDelay`); possibly the passthrough 20 ms send timer, unconfirmed. Fewer, larger requests (8 KiB chunks) are the direction the ESP prefers. |
| ESP segmenting | The ESP sends about 2920-byte TCP segments in transparent mode, so the first byte of a large read reply arrives about 290 ms late. Harmless at present. |
| 2.4 GHz Wi-Fi only | ESP8266 limitation. |

### Protocol and design

- **One link, one request at a time.** No pipelining; upcalls are polled at 250 ms.
- **No flow control** of any kind in hardware, on any board (the ESP-01 does not expose the pins).
- **No encryption or authentication.** Plain TCP on the local network. Anyone on the LAN who answers
  discovery can be a "PC". Use trusted networks only.
- **Discovery needs UDP broadcast** on the same subnet; otherwise enter the IP by hand.
- `MaxPayload` is 4352 bytes, chunk size at most 4096.
- Names: ISO-8859-1 only on the wire; anything else (and FAT-illegal characters) becomes `_`.

### Next side

- **FAT32 only**: files over 4 GB are skipped. `DirEntry.Size` is clamped to 32 bits on the wire.
- Up to **4 open handles** and **1024 entries per listing** held in the Next UI.
- **Drive scan:** `F_OPENDIR` on A:, B: or an unmapped letter never returns under NextZXOS. Since 0.9.8 the
  scan asks IDE_DOS_MAPPING first and probes only mapped letters (C:–P:; M: only if `drives=` lists it), verified
  on hardware. Without NextZXOS the call fails and only C: and D: are tried. `drives=` in `NXFT.CFG` still
  narrows the list if a mapped drive misbehaves.
- `F_STAT` fails on directories under NextZXOS: STAT falls back to scanning the parent listing.
- Free space reads as 0 (`F_GETFREE` with a drive letter).
- No source timestamps applied to files created on the Next yet (no esxDOS call used).
- Delete on the Next is permanent and recursive delete shows no progress on the PC until finished.
- Main RAM is full: at 0.9.8 about 500 bytes of stack remain (code, data and BSS end ≈ 0xFD60, `__BSS_END_tail`
  in `next/build/NXFT.map`; the stack grows down from 0xFF58, and `next/build.ps1` fails below 400 bytes).
  Strings given to the tilemap routines must be in main RAM or slot 2.
- The Next runs at 28 MHz for the life of the app; `nextreg 0x07` is restored on every exit path.
- No mouse (deferred again in phase 7), no Shift-range select, no Next→Next or PC→PC copies from the Next UI.

### PC side

- Drag-out to Explorer stages Next items in `%TEMP%` first, so a large drag needs that much free space and the
  drop waits for the whole copy.
- The single-file exe unpacks itself to `%TEMP%\.net` at first start (WPF's mixed-mode `DirectWriteForwarder.dll`
  cannot load from inside the bundle).
- Files over 4 GB display correctly but cannot be sent to the Next.
- WPF Fluent theming is an experimental API in .NET 11.
- The exe is not code-signed; SmartScreen warns at first start until the file has built up reputation.

## 6. Testing

| Level | How | Covers |
|---|---|---|
| Unit | `dotnet test` in `pc/` | Codec and CRC vectors, message encoders, STATS and profile |
| Integration | Same command, simulator over loopback TCP | Throttled 115200, fault injection (8 % corruption), cancel, deep trees, 0-byte and large files, aborted writes (54 tests) |
| UI smoke | App against the simulator with scripted keys and screenshots | Navigation, copy, move, conflicts |
| Next rendering | CSpect with `build.ps1 -Emulator` | Tilemap, palette, key handling |
| Hardware | Manual on a real Next, with SHA-256 comparison | Everything else. Results recorded in `status.md` |

Performance instrumentation: the `STATS` request returns time-in-phase counters from the Next
(receive, SD, transmit, gap, UI); the PC adds round-trip timings and writes a `PERF` block per job to
`%APPDATA%\NXFT\perf.log`.

## 7. Keeping the documentation current

- `user-manual.md`: update when a user-visible feature, key or limitation changes.
- `architecture.md` (this file): update when components, dependencies or limits change.
- `protocol.md`: update with every wire change, then both implementations.
- `status.md`: end-of-phase results, hardware findings, handover notes.
- `CHANGELOG.md`: one section per release; the release script copies it into the GitHub release notes.

## 8. Versions, releases and the update check

**One version number** for both apps: `<Version>` in `pc/Directory.Build.props` (assembly version of every PC
project) and `NXFT_APP_VERSION` in `next/src/nxft.h`. They must match; the release script refuses otherwise.
Tags are `v<major>.<minor>.<patch>`.

**Update check.** `NextTransfer.Core.ReleaseVersion` parses tags (optional `v`, 2–4 numeric parts; pre-release
suffixes rejected) and compares them with the assembly version; it does no I/O and is unit-tested.
`App/Services/UpdateChecker` makes one GET to `api.github.com/repos/<RepoSlug>/releases/latest` (User-Agent
`NXFT-UpdateCheck/<version>`, 5 s timeout) and returns the newer version and its `html_url`, or null on any failure.
`App.OnStartup` fires it without awaiting once the window is up, if `AppSettings.CheckForUpdates` (default true);
`MainViewModel.UpdateText`/`UpdateUrl` drive a hyperlink at the right of the key bar, opened with
`UseShellExecute`. The repo slug lives in one constant (`UpdateChecker.RepoSlug`). GitHub's unauthenticated limit
is 60 requests an hour per IP, far above one per start-up.

**Release** (`tools/release.ps1 -Version x.y.z [-SkipTests] [-DryRun]`, run on `main` from PowerShell):

1. Pre-flight: clean tree, on `main` and level with `origin/main`; both version sources equal `-Version`; tag
   `vx.y.z` not yet present locally or on origin; `CHANGELOG.md` has a `## [x.y.z]` section;
   `docs/user-guide.pdf` not older than `docs/user-guide.md` (by commit time).
2. Build: `next/build.ps1` (which checks the map file), `dotnet test` unless `-SkipTests`,
   `pc/publish.ps1 -WithNex`.
3. Package `dist/NXFT-x.y.z.zip`: `NextTransfer.exe`, `NXFT.NEX`, `NXFT User Guide.pdf`, `LICENSE.txt`, `README.txt`;
   SHA-256 printed and written to `dist/NXFT-x.y.z.zip.sha256`.
4. Annotated tag `vx.y.z`, pushed; `gh release create` with the zip and the standalone `NXFT.NEX`; notes = the
   CHANGELOG section plus the SHA-256. `-DryRun` stops before this step.

**Ongoing workflow:** feature branch → PR → merge; then a PR that bumps both versions and adds the CHANGELOG
section; then `tools/release.ps1 -Version x.y.z`. Users see the in-app link (or watch the repo for releases) and
update `NXFT.NEX` by copying it over with NXFT itself.
