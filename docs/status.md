# Status and handover

Last updated: 2026-11-30 (**phase 7 done**: `NXFT.NEX 0.9.7` on the Next; verify, all drag checks and a published-exe transfer passed on hardware; default baud 460800; resume limit counts only resumes without progress). `main` holds phases 1–7 (PR #1, merged 2026-11-30, `f891618`); GitHub default. The feature branches named in
the phase headings below were deleted after the merge; each tip is kept as an annotated tag (`phase1-done`,
`phase4-done` … `phase7-done`). Remote: https://github.com/TonyAPreston/spectrum-next-file-transfer (private).

## Phase status

| Phase | Scope | State |
|---|---|---|
| 1 | Scaffold, protocol spec, Protocol lib, unit tests | **Done** |
| 2 | Core (link, server, file systems, transfer engine), Simulator, integration tests | **Done** — 49/49 tests pass |
| 3 | WPF app against the simulator | **Done** — core flows verified live; checklist below for the rest |
| 4 | Next comms: z88dk toolchain, UART, ESP AT, discovery, transparent link, RPC executor | **Done** on real hardware — throughput below target (see open items) |
| 5 | Next UI: dual pane, PC browsing via upcalls, JOB submission, progress | **Done** on real hardware (18-step test passed); 52/52 tests |
| 6 | Baud probing ladder, auto step-down, chunk tuning | **Done** — 6a done, checkpoint 1 passed; 6b/6c done (`NXFT.NEX 0.8`), checkpoint 2a passed: **2 Mbaud, 38–50 KB/s**; 6d done (`NXFT.NEX 0.9.3`): chunk 4096 default, ESP stall found and worked round; 6e (2026-11-24): stall investigation (ESP firmware; baud switch is a trigger), hang fixed; 6f: resume after link loss, `NXFT.NEX 0.9.6`, hardware 20/20 verified with resumes (8 KiB chunks deferred) |
| 7 | Drag out to Windows Explorer, CRC-32 verify, single-file publish | **Done** 2026-11-30 (`NXFT.NEX 0.9.7`), PC 90/90; hardware verify, drag steps 5–10 and published exe passed; default Max baud 460800, `PC_DRIVES` link-loss fix, resume limit without progress |

Phase 6 **closed 2026-11-24**: stall traced to the ESP's transparent-mode flush (see 6f); resume is the fix in use.

## Decisions and findings (beyond docs/plan.md)

- **No hardware flow control on any board.** The ESP-01's 8 pins do not expose CTS/RTS (GPIO13/15), so
  KS1, KS2 and KS3 are identical. Software rule (protocol.md §2.1): the Next receives a whole request,
  does its SD I/O, *then* replies; the PC never sends before the reply. Write-then-ACK, not ACK-then-write.
- **Next at 28 MHz** for the app's lifetime (nextreg 0x07 saved/restored on every exit path). It doesn't
  change baud (the baud comes from the video clock) but is needed for the RX loop above ~230400.
- **The PC runs every transfer**, including those started on the Next (JOB upcall), so the Next is an RPC
  executor plus a UI.
- **Upcalls** (Next→PC) only travel as the reply to the PC's idle `PING` (every 250 ms), so the stream
  never has two outstanding requests.
- **Early retry:** a CRC failure seen by the PC's decoder is injected as a synthetic NAK, so the
  request is retried at once rather than after a timeout. Without it the 8 %-fault test timed out.
- `DirEntry.Size` is `long` on the PC and clamped to u32 on the wire, so PC files over 4 GB display correctly;
  the engine skips them for the Next with a warning.
- PC writes go to `*.nxft-part` and are renamed on commit; aborted writes leave nothing behind (tested).
- Whole-drive copy creates `Next_<letter>` / `PC_<letter>` at the destination.
- Same-drive move on either machine = rename; otherwise copy, then delete sources (ancestors of skipped files kept).
- Names going to the Next: illegal FAT characters and anything outside ISO-8859-1 become `_`.

## Phase 3 — WPF app (`pc/src/NextTransfer.App`, done 2026-11-21)

MVVM with CommunityToolkit.Mvvm 8.4 (partial-property `[ObservableProperty]`). Executable: `NextTransfer.exe`.

- `Services/ConnectionService` owns `NextServer`, `TransferEngine`, `LocalFileSystem`; wires `Connected`
  exactly as the test `Rig` does. `StatusSink` swallows link errors so a dead link never fails a PC-only job.
- `ViewModels/FilePaneViewModel` — path `""` = drive list; folders always sort first; `RefreshAsync` climbs to
  the nearest existing ancestor if the folder vanished. `MainViewModel` — F5/F6/F7/F2/Del, refresh-on-finish
  (destination pane, and source pane for moves), delete: PC → Recycle Bin via `Services/RecycleBin` (SHFileOperation, FOF_ALLOWUNDO, verified live);
  Next → permanent recursive delete (FAT has no bin; confirmation defaults to Cancel).
- `TransferQueueViewModel` coalesces `JobChanged` per job (one pending dispatcher update at a time).
- `Behaviours/RubberBandSelection` (marquee from empty list space, Ctrl adds, auto-scroll; list uses pixel
  scrolling) and `Behaviours/PaneDragDrop` (custom in-proc format between panes; `FileDrop` from Explorer;
  default Move on same machine + drive, else Copy; Ctrl = Copy, Shift = Move; drop on a folder row targets it).
- Theme: WPF Fluent `Application.ThemeMode` (Light/Dark/System, follows Windows live). Still flagged
  experimental (`WPF0001`, suppressed in the App csproj only). Colours come from Fluent brush keys via
  `DynamicResource`, so there are no custom theme dictionaries.
- Settings in `%APPDATA%\NXFT\settings.json`: TCP port (restarts listener), chunk size (next connection),
  theme, show hidden/system files, last PC folder.
- Gotchas: an `ItemContainerStyle` based on `{x:Type ListViewItem}` takes the Fluent ListBox-style template
  and ignores `GridView` (rows render as `ToString()`); base it on `GridView.GridViewItemContainerStyleKey`.
  F10 is a system key: handle it in `PreviewKeyDown` via `e.SystemKey`.
- C# Dev Kit faulted on the WPF `*_wpftmp.csproj` ("duplicate items, projectReferences") while the App referenced
  Protocol both directly and via Core; the direct reference was removed. If it recurs after a reload, it is a Dev Kit
  bug, not ours — reload the window after command-line builds.

**Verified live** (app + simulator at 115200, keystrokes sent with SendKeys, screenshots checked): connection
indicator and link stats; Next drive list; Tab / Enter navigation; F5 PC→Next copy of a tree (SHA-256 match);
conflict dialog with "apply to all" + Overwrite; F7 new folder; F6 Next→PC move (hashes match, source removed
on the Next, no `.nxft-part` left); both panes refresh when a job ends. 49/49 tests still pass.

**Not yet verified by hand** — please run through:
- [ ] Drag between panes; drag onto a folder row; Ctrl/Shift override; drop from Windows Explorer onto each pane
- [ ] Rubber-band selection, Ctrl+rubber-band, Space toggle, Shift-range, Ctrl+A, Backspace
- [ ] Column-header sorting; breadcrumb click; typing a path in the breadcrumb bar (Enter / Esc)
- [ ] F2 rename, Del (file and folder) on both sides; Cancel on a running job; simulator `--corrupt 0.05`
- [ ] Settings: port change, Light/Dark theme, hidden files; disconnect/reconnect of the simulator mid-browse

Deferred / deviations from the plan: Esc does not quit (it cancels path editing; F10 quits); delete on
the Next is permanent (a `C:/TRASH` scheme would need protocol work); no hover highlight on the drop-target row; dragging out to Explorer is
phase 7.

## Phase 4 — Next comms (`next/`, done 2026-11-22)

`NXFT.NEX` 0.4: an RPC executor with a ULA status screen (full UI is phase 5). Build: `next/build.ps1`
(z88dk build v26997, 2026-11-11, in `C:\z88dk`; `zcc +zxn -subtype=nex -clib=sdcc_iy -startup=31`, BSS initialisation forced with
`-pragma-define:CRT_INITIALIZE_BSS=1`; fails on any warning). Output `next/build/NXFT.nex` (~33 KB, ignored by git).

| File | Content |
|---|---|
| `uart.asm` | ESP UART select, prescaler (bits 13:0 via 0x143B, 16:14 via 0x153B), put/get, block read with inter-byte gap timeout |
| `crc.asm` | table-driven CRC-16/CCITT-FALSE (256-aligned table); CRC-32 is a nibble table in `rpc.c` |
| `esp.c` | AT layer: probe, `+++` escape, hard reset (nextreg 0x02 bit 7), `ATE0`/`AT+GMR`/`AT+CIFSR`, UDP discovery, TCP + `CIPMODE=1` transparent link |
| `proto.c` | frame RX/TX, NAK on CRC failure |
| `rpc.c` | all §3 requests, 4 handles, seq-reply cache; `SET_BAUD` → Unsupported (phase 6); aborted writes are unlinked |
| `fs.c` | DRIVES / LIST (LFN, paged) / STAT encoders over z88dk `esxdos.h`; errno → §6 codes |
| `cfg.c` | `/SYS/NXFT.CFG` on the current drive, then `D:/SYS`, then `C:/SYS` (lettered paths only if mapped); saves rewrite the file read |
| `screen.c` | ROM-font text screen, own keyboard matrix scan |
| `main.c` | 28 MHz (nextreg 0x07 restored on exit), `ei` (FRAMES timing; IY reserved so IM1 is safe), connect/serve loop |

Deploy: the first copy went on the removable SD card (the Next's **D:**; the system card is C:). Since then
the app updates itself: copy `next/build/NXFT.nex` over `D:/NXFT/NXFT.NEX` from the PC app, quit NXFT
(CAPS SHIFT + SPACE), run it again. NextSync was not used (dot commands not installed); `tools/sync.ps1`
remains for when it is.

**Verified on a real Next** (KS, core 3.03.03, video timing 0, ESP AT 1.2.0.0, 115200 baud):
UDP discovery; TCP transparent link; reconnect after the PC app restarts; drive list; LFN listing; PC→Next
and Next→PC tree copy (0 B, 12 B, 2048 B, 4097 B, 100 KB random, LFN with spaces, nested) — SHA-256 identical;
F7 / F2 / Del (file, empty folder, folder with contents); drag and drop; PC app killed mid-write → "Link lost"
after 10 s, partial file removed; BREAK exits. 0 CRC errors, 0 retries throughout. `dotnet test` 49/49.

**Hardware findings:**
- Probing `A:`/`B:` (+3DOS floppy letters) or an unmapped letter (e.g. `E:`) with F_OPENDIR never returns,
  even with ALERT prompts disabled (DOS_SET_MESSAGE via M_P3DOS). Fixed in 0.9.8: the scan asks
  IDE_DOS_MAPPING ($00F7) first and skips unmapped letters (see "Start-up hang from GetIt" below).
- F_STAT fails on directories under NextZXOS: STAT falls back to finding the leaf in its parent's listing.
- F_GETFREE with a drive letter in A returns 0, so free space shows 0.
- F_GETFREE / probing can be slow, so drives are scanned once at start-up and cached.
- CSpect 4.5.1.0 (the public build) only has the old ESP emulation; its host-folder SD did not find the cfg
  file, and SendKeys cannot reach it. Useful only for start-up/screen checks. The AT 1.7 emulator is ≥ 4.5.5.
- Smart App Control blocked the z88dk binaries; it was turned off on this machine.

`NXFT.CFG` (text, all lines optional, rewritten after each successful discovery/entry):
```
ip=192.168.1.193
port=2350
drives=CD
```

**Open items (carry forward):**
- ~~**Throughput ~4.5–5 KB/s**~~ (closed 2026-11-23: 8.7–9.1 KB/s, see phase 6) at 115200 (1.1 MB: PC→Next 220 s, Next→PC 248 s), target 9–10 KB/s. 4096-byte
  chunks gave 217 s vs 220 s at 2048, so the cost is per byte, not per request. Next step: time the phases of a
  request on the Next (UART RX, SD I/O, TX) before changing anything.
- Free space 0 (above); received files are not given their source timestamp (no esxDOS call used yet).
- Recursive delete on the Next shows no progress in the PC app until the folder is gone.
- Proper drive enumeration (above).

## Phase 5 — Next UI (`NXFT.NEX` 0.5, built 2026-11-22)

**Memory (the constraint of this phase).** Main RAM was full, so:
- 10 × 8K pages are allocated with IDE_BANK (`mem.c`, own M_P3DOS wrapper on a temporary stack at 0x5B00):
  1 work page, 1 save page, 4 pages per pane. They are freed on exit. The emulator build
  (`build.ps1 -Emulator`) uses fixed pages 0x60+ instead, because CSpect has no IDE_BANK. **Never deploy it.**
- Slot 3 (0x6000) normally holds the **work page**: `rx_frame` and all 256-byte path buffers (addresses in `nxft.h`).
  Pane pages and page 11 swap in there briefly. `proto_poll` re-maps it if anything left another page in
  slot 3 (counted as "MMU n" in the title bar; should stay absent).
- The **tilemap** (80×32, text mode, attributes) and font live in **page 11** (bank 5 + 0x2000; the
  hardware reads bank 5 directly). Page 11's BASIC contents are copied to the save page at start-up and
  copied back on exit. `tx_frame` is in the ULA screen memory at 0x4000 (ULA display off). Strings
  passed to `t_put` must be in main RAM.
- Result: code to 0xE63B, BSS to 0xF007, about 3.9 KB of stack.

**Structure.** `tile.c` (tilemap, palette pairs), `kbd.c` (matrix decode, repeat, queue filled during
blocking ESP waits), `mem.c` (pages, pane store: index + records, binary-insertion sort for Next
listings, max 1024 entries), `upcall.c`, `ui.c` (panes, keys, prompts, Next-side tasks, upcall
builders), `main.c` (link state machine). `screen.c` is gone.
- Next-side SD work runs as a resumable **task** in small steps: while connected only in the "request
  window" (after a request arrives, before the reply, ≤0.4 s), offline continuously. Recursive delete is
  iterative, with one directory handle open at a time.
- **Upcalls:** one pending at a time, sent as the PING reply. While one is pending, commands are
  refused ("Busy"); navigation still works. JOB is never re-sent (`once`).
- **Link state machine:** every retry cycle rediscovers first (closes the phase 4 open item). Link state
  is shown in the title bar, so retries don't overwrite operation messages. **P** enters the PC IP by hand.

**Protocol additions** (protocol.md §4; backwards compatible, as optional trailing bytes):
- JOB `conflict` byte; the Next's **O** key cycles skip / overwrite / keep both.
- STATUS `state` byte: the PC sends a final STATUS when a job involving the Next ends, and the Next
  then refreshes both panes.
- New upcalls `PC_MKDIR` / `PC_DELETE` (to the Recycle Bin via the app; permanent in Core without a
  delegate) / `PC_RENAME`.
- Tests: 52/52 (+3).

**Keys:** arrows move; Left/Right switch pane; SYM SHIFT + arrows = page / top / end; ENTER open;
DELETE parent; SPACE select; A all/none; C copy; M move; R rename; K mkdir; D delete (Y/N); F refresh;
O conflict policy; X cancel the job; P PC IP; BREAK quit (Y/N). No PS/2 F-keys (NextZXOS uses them
for reset/video).

**Checked in CSpect 4.5.1** (emulator build, keys injected as CAPS SHIFT+digit, since CSpect ignores
injected PC arrows): the tilemap text mode renders correctly; palette, divider, key bar, drive list,
cursor movement, ENTER into a drive, mkdir prompt and line editor, BREAK prompt. CSpect's host-folder
esxDOS returns empty listings and its mkdir silently does nothing.

**Verified on the real Next** (same setup as phase 4), all passed:
- start-up screen, fully visible on the user's monitor
- PC drives listed automatically
- Next and PC navigation
- multi-select copy Next→PC and PC→Next, with progress and refresh at job end
- conflict policy overwrite
- K / R / D on both sides (PC delete → Recycle Bin)
- X cancels a running job
- automatic reconnect after the PC app restarts
- BREAK → Y returns cleanly to NextZXOS

**Deferred:** mouse (moved to phase 7), Shift-range selection, Next→Next / PC→PC copies from the Next
UI. Rendering is not yet budgeted per frame: fine at 115200, to revisit for phase 6's higher rates
(512-byte UART FIFO).

## Phase 6 — Speed (in progress, `feature/phase6-speed`)

Plan (approved 2026-11-22): **6a** instrument → hardware checkpoint 1 → fix the dominant cost; **6b** Next
`SET_BAUD` per protocol §5 (+ `baud=` in NXFT.CFG, optional HELLO trailer u32, faster `uart_read` fast
path, full render only in the request window); **6c** PC ladder (stored rate first, then 230400 upward,
cap setting, re-probe), step-down at > 5 % retries per 64 frames, simulator `--max-baud`; **6d** chunk /
pacing tuning at each stable rate (checkpoint 2).

**6a done** (verified on hardware 2026-11-23):
- Next `NXFT.NEX 0.6`: `prof.c`. Ticks are raster lines (nextreg 0x1E/0x1F, ~64 µs), calibrated against
  the frame interrupt at start-up (`prof_init`), using the 24-bit FRAMES. `rx`, `work` (incl. `sd`), `tx`,
  `gap`, `ui` are accumulated in `proto.c` / `rpc.c` / `main.c`. Code end 0xEA3B, BSS end 0xF433 (~2.8 KB stack).
- New request `STATS` 0x14 (protocol.md §3); older builds answer Unsupported, so the PC treats it as optional.
- PC: `Core/LinkProfile.cs` (per-type RTT / first byte / reply time, recorded in `NextLink.ExchangeAsync`)
  and `PerfReport.Format`; `TransferEngine.JobStarting` / `JobEnded` hooks; `ConnectionService` resets STATS
  at job start and logs a `PERF` block at job end to the log pane and `%APPDATA%\NXFT\perf.log`.
- Tests 54/54 (+2: STATS codec, profile against the simulator).

**Checkpoint 1** (2026-11-23, real Next, 115200, chunk 4096, 1 MiB random file, SHA-256 identical, 0 CRC / 0 retries):

| | PC→Next | Next→PC |
|---|---|---|
| Throughput | 8.66 KB/s (118.3 s) | 9.07 KB/s (113.0 s) |
| Next UART time (rx / tx) | 94.0 s (≈367 ms per Write) | 88.7 s (≈345 ms per Read) |
| SD | 6.9 s | 2.1 s |
| gap + ui (all ~520 requests) | 15.3 + 10.9 s | 16.1 + 11.5 s |

- **The link is UART-bound:** 4106 bytes take 356 ms on the wire at 115200 (11.52 KB/s raw), which matches
  the measured RX/TX time. No Next-side fix is needed before 6b. The phase 4 throughput item (4.5–5 KB/s)
  is closed: it roughly doubled during phase 5.
- Read `1st` ≈ 290 ms: the ESP sends ~2920-byte TCP segments in transparent mode, so the first byte arrives late. It's harmless.
- Minor (≈7 %): idle PINGs (131) and STATUS (133) still interleave during a job. Suppress PING while a
  job runs and throttle STATUS to ≤ 1/s.
- At higher rates the fixed ≈ 50 ms per request on the Next (gap ≈ 30 ms, ui ≈ 21 ms) will dominate. Hence
  "full render only in the request window" (6b) and larger chunks (6d).

**6b + 6c implemented** (2026-11-23; PC 60/60 tests, `next/build.ps1` clean, code end 0xE600, BSS end 0xF1C3, ~3.4 KB stack). Not yet run on hardware.
- **Next 0.7:** `uart_read` fast path (~67 T/byte; FRAMES timeout only in the slow path); `uart_set_baud` rounds the prescaler and
  returns the actual rate (`uart_baud_round` previews it); `esp_set_baud` (leave transparent → `AT+UART_CUR=<actual>` → prescaler →
  probe → `AT+CIPSEND`, with rollback and a blind "go back" if the ESP switched anyway); `esp_disconnect` returns the ESP to
  115200; `MT_SETBAUD` validates the ladder and returns `RPC_SETBAUD`; HELLO trailer `curBaud`/`storedBaud`; revert timer (6 s,
  disarmed by any valid frame); the rate is confirmed (saved as `baud=` in NXFT.CFG) by the first request that is not ECHO/SET_BAUD;
  render budget (`hot` after OPEN_WRITE/WRITE/ECHO/SET_BAUD until the next SOF or 1 s; request-window `ui_poll` every ≥ 1/4 s).
- **PC:** `HelloResponse` trailer; `NextLink.ChangeBaudAsync` (→ `BaudResult` Ok / Rejected / Failed, rollback without faulting) with
  `BaudSettle` / `BaudRevertWait` / `BaudRecoveryWindow`; step-down (> 3 retried of the last 64 requests, above 115200) before the next
  request, logged via `NextLink.Log`; `NextConnection.NegotiateBaudAsync` run by `NextServer` before `Connected` (log: "Negotiating link
  speed…"); `AppSettings.MaxBaud` + Settings combo box; no idle PING faster than every 2 s while a job runs, STATUS ≤ 1/s (final always).
- **Deviation from the plan:** idle PING is slowed to 2 s during a job rather than suppressed, because the Next's X key (CANCEL) is an
  upcall and only travels as a PING reply.
- **Simulator:** HELLO trailer; options `MaxBaud` (`--max-baud`), `StoredBaud` (`--stored-baud`), `RevertAfter`, `DegradeAbove` /
  `DegradedDrop`, `NoBaudSupport`. Tests (+6): HELLO codec, ChangeBaud, old build rejected, ladder to cap, ladder stops at the first
  failure, stored rate first, step-down. In the test rig the ladder is off unless `maxBaud` is given.

**Review of 6b/6c (2026-11-23, Opus) — all fixed in `NXFT.NEX 0.8`** (PC 63/63 tests, `next/build.ps1` clean):
1. **Failed switch passed the ECHO check** (TCP decouples the UARTs). Now `change_baud` sets `rpc_baud_failed` when
   `link_baud` ≠ the requested rate; `rpc.c` answers the next ECHO with `ERROR Io` "Baud change failed" (any request
   clears it). PC: a `ProtocolException` in the ECHO loop → `Baud = previous`, `Failed`, no recovery. Simulator
   `RefuseSwitchAbove` / `--refuse-above`; tests `ChangeBaud_RefusedByNext_FailsWithoutRecovery`, `Ladder_StopsAtARefusedRate`.
2. **X (CANCEL) during a transfer:** while `JobRunning` the poller PINGs every `BusyPollInterval` (now 1 s) on a fixed
   schedule, not after idleness. Test `Upcall_IsDeliveredWhileAJobKeepsTheLinkBusy`. **Re-verify X on hardware.**
3. **Render budget:** `hot` after ECHO / SET_BAUD or while any write handle is open (`rpc_writing()`).
4. **Recovery probe** is a 16-byte ECHO (an ERROR reply also counts as heard), so no upcall is consumed.
5. Stored rate failed → climb capped at `RungBelow(stored)`; `ApplyChunkSize` → `ApplyLinkSettings`; SET_BAUD to the
   current rate shows "Link speed unchanged"; request-window `ui_poll` time is moved out of `work` (`proto_exclude`).
6. `BaudSettle` left at 3 s — still a watch item for checkpoint 2a.

**0.7/0.8 never reached the ESP (fixed 2026-11-23, verified on hardware: connects at 115200).** "ESP not responding"
on every start, even after a cold boot; 0.6 fine. A diagnostic build showed the UART set to 9 961 472 baud. Cause: **z88dk
v26997 links `__divulong` from `libsrc/l/xcc` (sdcccall(1): dividend in DE:HL, divisor on the stack), while our code is
sdcccall(0) (both on the stack)**, so every u32 division was wrong unless DE:HL happened to hold the dividend. 0.6's
`clk / baud` was lucky; 0.7's rounded `(clk + baud/2) / baud` was not. Fix: `next/src/divulong.asm` (copy of
`l/sdcc/__divulong.asm`) overrides it. **After every build check that `__code_l_xcc_size` is 0 in `NXFT.map`**; if another
helper starts coming from `l/xcc`, override it the same way. (Ruled out on the way: ESP left at another rate, stack overflow
— measured: ~140 B of stack used at start-up.)

**Memory (0.8):** the end of code+data+BSS is `__BSS_END_tail` in `NXFT.map` (0.6 = 0xF433; 0.7 = 0xFBC7, ≈ 900 B of
stack below 0xFF58 — the "0xF1C3" quoted for 0.7 above was `__BSS_head`). 0.8 frees main RAM by using the unused ULA screen
memory: CRC-16 tables built by `crc16_init` at 0x4000–0x41FF, `tx_frame` at 0x4200–0x5306, ui.c's `panes`, `e`, `edit`,
`msg`, `ask` at 0x5310–0x57DF (`U_*` in `nxft.h`, zeroed in `main`). **0.8: BSS end 0xF54A → ≈ 2.5 KB stack.**

**Hardware checkpoint 2a — passed (2026-11-23, real Next, NXFT 0.8, chunk 4096):**
- Ladder reached **2 000 000 baud** at once (the ESP accepts the non-standard rates; 3 s settle was fine).
- 1 MiB random file PC→Next→PC, SHA-256 identical. **0 CRC errors, 0 retries** at 2 Mbaud.
- X on the Next during a PC→Next copy: "Job cancelled" on both sides, partial file removed (aborted CLOSE).

| | PC→Next | Next→PC |
|---|---|---|
| 115200 (checkpoint 1) | 8.66 KB/s | 9.07 KB/s |
| **2 Mbaud** | **38.5 KB/s** (26.6 s) | **50.4 KB/s** (20.3 s) |
| per request (Write / Read RTT) | 98 ms: rx 31, sd 24, gap 31 | 74 ms: tx 17, work 20, gap 29, ui 20 |

The wire is no longer the limit (4106 B = 20.5 ms at 2 Mbaud). Per 4 KiB request the fixed costs now dominate: ≈ 30 ms
`gap` (PC + TCP/ESP turnaround), SD writes ≈ 24 ms, and on Next→PC ≈ 20 ms of `ui` (rendering is not budgeted for READ
replies). **Next: 6d** — larger chunks (> 4096 needs `MaxPayload` / buffer changes on both sides; the Next's RX buffer
is in the work page, `tx_frame` now ends at 0x5306), skip the request-window render during READ too, and a "re-probe"
button.

**6d — done (2026-11-23), `NXFT.NEX 0.9.3`; phase 6 closed at the user's decision.** PC 66/66 tests, `next/build.ps1`
clean, `__code_l_xcc_size` 0, BSS end 0xF6A9 (≈ 2.2 KB stack).
- **PC:** HELLO proposes 4096 and the Next's answer is a ceiling (`NextConnection.MaxChunk`); `SetChunkSize` applies the
  setting live. **Default chunk 4096** (`AppSettings`). Extra chunk choices (1536…3584) for measurement. Re-probe button
  (`ConnectionService.ReprobeAsync`, disabled while a Next job runs). PERF `DATA` line. Log pane mirrored to
  `%APPDATA%\NXFT\app.log` (the pane cannot be copied from). Settings **Read delay (ms)** (default 0) → READ's optional
  `delay` byte (protocol.md §3).
- **Next:** `tx_delay` before a READ reply (from the delay byte, default 0). **Recovery fix:** `esp_disconnect` returns
  whether the ESP answers AT afterwards; if not (still transparent / other rate), the state machine goes to `S_ESP`, which
  hard-resets the ESP (before: endless "Connecting…" while the ESP kept redialling the PC). Also after a failed
  `esp_connect` (`esp_alive`). **Diagnostics:** the 10 s link-lost message shows `junk` (stray bytes) / `bad` (bad frames)
  since the last good frame and the raw UART status (port 0x133B).
- Rendering: as 0.8 — held (`hot`) only after ECHO / SET_BAUD / while writing; request-window `ui_poll` every ≥ 1/2 s
  while a file is open. **0.9–0.9.2 held it during READs too; that was a mistake, see below.**

**Checkpoint 2b (2026-11-23, real Next, 2 Mbaud, 1 MiB random file `fd3567e8…`):**

| Next→PC | chunk 4096 | chunk 2048 |
|---|---|---|
| redraw between READs (0.8, 0.9.3) | pass 3/3, **52.2 KB/s** (0.8; 0.9.3 run: 35.0 KB/s, see below) | **stall** 1/1 |
| no pause (0.9, 0.9.1) | **stall** 1/1 at 55 % | **stall** 3/3 at 50–60 % |
| fixed delay (0.9.2): 20 / 10 / 5 ms | pass: 36.8 / 42.0 / 44.6 KB/s | — |

PC→Next chunk 2048 (0.9): 28.6 KB/s, 0 errors (4096 at 2a: 38.5 KB/s). RTT ≈ 33 ms + 16 ms/KiB.
- **The stall is the ESP (AT 1.2.0.0):** link-lost shows `junk 0 bad 0` — the Next receives nothing at all — while the ESP's
  TCP side stays up and redials the PC every ~9 s (passthrough auto-reconnect, no discovery logged). It happens when READ
  requests/replies follow each other too closely; never seen PC→Next.
- **The workaround is not reliable** (user, after the 6d commit): several more 1 MiB Next→PC copies on 0.9.3 at chunk
  4096, with read delay 5 and 0, stalled (lost link, auto-reconnected). So redraw-between-READs and a 5 ms delay only
  made the stall rarer; the 3/3 passes above were luck. Not yet investigated: check `app.log` for where each run stopped,
  and try read delay 10–20 ms and a lower Max baud (921600) to find a setting that holds. **Open issue.**
- **0.8's ≈ 18 ms of drawing per READ was free:** it runs after the reply, overlapping the PC's ≈ 27 ms turnaround. Removing
  it (0.9's plan) gained nothing and exposed the stall; a fixed delay instead sits in series and is slower.
- **Unexplained:** the 0.9.3 4096 run took 29.3 s (gap 57 ms, ui 39 ms per request; ~7 s outside requests on the PC) vs
  0.8's 19.6 s. Nothing in the 0.8 → 0.9.3 READ path explains it; suspected PC-side variance (e.g. Defender scanning the
  overwritten file). Re-measure when next on hardware.
- Not run: PC→Next at 4096 on 0.9.3; chunks 2920 / 3072.

## Phase 6e — Next→PC stall investigation (2026-11-24, issue 5 board)

**Test boards:** all results so far are on a Next **issue 5** board (KS, core 3.03.03, ESP AT 1.2.0.0). The user
will repeat on **issue 4** and **issue 2**. Record the board issue with every hardware result.

**Tooling (committed 2026-11-24):**
- `pc/src/NextTransfer.Bench` — headless bench (see architecture.md §2.3). Example:
  `NextTransfer.Bench.exe --src D:/NXFT/rand1m.bin --dst <PC dir> --expect <local rand1m.bin> --runs 6 --settle 20
  --set "2000000:0:4096" --set "2000000:0:4096 txpace=64,300" --log <file>`. Sets are
  `"<maxBaud>:<readDelayMs>:<chunk> [NXFT.CFG options]"`; it rewrites the Next's NXFT.CFG per set and restores it at
  the end. `--upload <local> D:/NXFT/NXFT.NEX --require-version 0.9.4` deploys first and waits for the user to restart
  NXFT. Run it from Bash in the background with output to a file in the scratchpad; the WPF app must be closed.
- App: every job involving the Next now logs a start line and, if it doesn't complete, bytes done + error
  (failed jobs used to leave no trace in `app.log`). Re-probe now steps *down* when Max baud is lowered.
- Test file `rand1m.bin` (SHA-256 `fd3567e8…`) is at `D:/NXFT/rand1m.bin` on the Next; the PC copy lives in the
  session scratchpad (regenerate or copy it back from the Next with the app if the scratchpad is gone).

**Bench results (NXFT 0.9.3, chunk 4096, 1 MiB Next→PC, issue 5):**

| Setting | Result |
|---|---|
| 2 Mbaud, read delay 20, copy started right after the baud switch | 0/3 (stalled at 28 KB, 0, 96 KB) |
| 2 Mbaud, read delay 0, started right after the switch | 0/3 (one failed during the switch itself) |
| 921600, read delay 0, started right after the switch | 2/3 (37.8 / 36.9 KB/s) |
| **2 Mbaud, 20 s settle before each copy** | **2/3** (52.6 / 48.8 KB/s; one stall at 672 KB) |
| 921600, 10 s settle | 3/4 (38.6 KB/s; one stall at 292 KB) |

- Two effects: the ESP is very fragile for a while **after a baud switch**, and there is a **background stall rate**
  (~1 per 2–4 MB) that a lower rate does not remove. Read delay does not help. 921600 is slower and not clearly safer.
- At every stall the Next showed `junk 0 bad 0 uart 16`. Core 3.x port 0x133B (read): bit 7 break, 6 framing error
  (clears on read), 5 byte after error, **4 TX empty**, 3 RX 3/4 full, 2 RX overflow (clears on read), 1 TX full,
  0 RX data. So 16 = TX empty only: the Next sent everything and received nothing — the **ESP passthrough froze**
  in both directions while its TCP side stayed up. Port 0x163B (frame, hard reset 0x18): bit 7 reset Tx/Rx + FIFOs,
  6 break, **5 hardware flow control** ("the esp only honours flow control on an issue 4 board"), 4:3 bits/frame,
  2 parity enable, 1 odd parity, 0 two stop bits. (MrKWatkins' ports.txt is older: no FIFOs, bits 3–7 undefined.)
- Hypothesis: the ESP's small UART RX FIFO overflows while it takes unbroken 4 KiB READ replies during Wi-Fi TX.

**NXFT 0.9.4 (built, `next/build.ps1` clean, `__code_l_xcc_size` 0; BSS end 0xFA9A → ≈ 1.2 KB stack, down from
2.2 KB: +753 B C, +175 B asm, +70 B rodata — acceptable for the experiment, trim before release):**
- NXFT.CFG `txpace=<bytes>,<us>` (paced `uart_write`: wait TX empty, then a 26-T loop ≈ 0.93 µs) and `flow=<0..3>`
  (0x163B bit 5 + `AT+UART_CUR=…,<flow>`, only above 115200). Both off by default; kept by `cfg_save`.
- Hot reload: a normal CLOSE of a written `…SYS/NXFT.CFG` re-reads it and shows "Options: …" (pacing applies at once,
  flow from the next baud switch — the bench re-switches the link when `flow` changes).
- TX waits time out after `uart_gap` frames (`uart_tx_stuck`); `uart_getc` / slow `uart_read` keep 0x133B bits
  2/5/6 in `uart_err`; link-lost shows `err N` and `stuck`; `esp_init` resets the UART via 0x163B.
- Verified only by build + bench dry run against the simulator (the simulator does not run Next code).

**Bench matrix on 0.9.4 (2026-11-24, issue 5, 2 Mbaud, chunk 4096, 1 MiB Next→PC, 6 runs per row):**

| Setting | settle | Passed | KB/s when passing | Stall points (bytes done) | Next tx per READ |
|---|---|---|---|---|---|
| baseline | 20 s | 4/6 | 51.7–52.9 | 413696, 65536 | 17.5 ms |
| `txpace=64,300` | 20 s | 5/6 | 38.3–38.8 | 212992 | 32.9 ms |
| `txpace=256,500` | 20 s | 2/5 + 1 hang | 44.9 / 47.0 | 471040, 413696, 225280 | 24.2 ms |
| `flow=1` | 20 s | 2/6 | 52.2 / 53.0 | 413696 ×2, 806912, 487424 | 17.5 ms |
| `flow=3` | 20 s | 2/6 | 51.7 / 47.2 | 192512, 458752, 208896, 110592 | 17.4 ms |
| baseline | 40 s | **5/6** | 49.7–52.0 | 458752 | — |
| baseline | 5 s | **2/6** | 52.2 / 52.4 | 24576, 20480, 352256, 733184 | — |

- Options are verified from PERF without the user watching: the Next's tx time per READ rose by ≈ 15 / 7 ms with
  `txpace` (predicted 19 / 8). Flow is re-applied by a baud re-switch (logged). No one needs to watch the screen.
- **Pacing and flow control do not fix the stall.** Pacing costs 10–25 % throughput; flow control is ignored on issue 5.
  The "ESP UART RX FIFO overflow" hypothesis is unlikely (64-byte paced bursts still stall).
- **The stall is tied to time since the link was set up (TCP connect + baud switch), not to data or rate.** Four
  stalls at exactly 413696 B = 20 s settle + 7.7 s of copying, i.e. ≈ 27.7 s after "Link speed". By settle: 5 s →
  stalls at ≈ 5–19 s after the switch, 2/6 pass; 20 s → 4/6; 40 s → 5/6 (one stall 171 s in). So the ESP is fragile
  for roughly the first 30 s after a (re)connect, then there is a lower background rate (≈ 1 per 5 MB).
- ICMP ping to the ESP every 200 ms throughout (settle 40 + settle 5): **no loss or latency spike at any stall onset**;
  the 20 lost pings are all after a stall, while the Next hard-resets the ESP. 120–300 ms spikes appear at random
  (typical of Wi-Fi modem sleep), uncorrelated with stalls. So Wi-Fi/TCP stays up; only the UART passthrough freezes.
- Not a data pattern: no `+++` in `rand1m.bin`; only one `++` near a stall.
- **PC bug (open):** once (`txpace=256,500` run 6) a copy job never ended after a link loss ("No reply … Ping after
  8 attempts"), though the Next reconnected; earlier losses failed the job at once. The WPF app shares the engine.
  The bench now has a 30 s no-progress watchdog that cancels the job. Root cause not found.
- Bench fixes: `--upload` writes `NXFTUPLD.TMP`, checks size, deletes the target and renames (first attempt lost
  the link mid-upload and the Next's abort deleted `D:/NXFT/NXFT.NEX`; recovered by running the old 0.8 copy), with
  settle and 5 retries. Config restore strips `txpace=`/`flow=` (a killed run had left them in NXFT.CFG).

**NXFT 0.9.5 (2026-11-24, deployed to `D:/NXFT/NXFT.NEX`; `__code_l_xcc_size` 0, BSS end 0xFC57 → ≈ 770 B stack —
trim before release):**
- NXFT.CFG `sleep=0|1|2` → `AT+SLEEP=n`, sent in command mode on every connect *and* every baud switch (the bench
  re-switches baud when `sleep=` or `flow=` changes). Shown in "Options:". At start-up NXFT shows the ESP's own
  mode: **`+SLEEP:2` (modem sleep) is the ESP default** on the issue 5 board.
- Fix: `cfg_save` (e.g. storing a new link speed) used to drop `txpace=`/`flow=`; it now writes them and `sleep=`.
- **`sleep=0` does not fix the stall:** settle 5, 2/5 passed (stalls at 52 KB, 32 KB, 716 KB), the same as the
  default (0.9.5 default, settle 5: 2/6; stalls twice at exactly 454656 B). Nothing tried on the Next side (pacing,
  flow, sleep) changes it; the suspect is the ESP AT 1.2.0.0 passthrough itself.

**Hung-job bug — found and fixed (2026-11-24):** `TransferEngine.WorkerAsync` caught only Protocol/Link/IO/
UnauthorizedAccess exceptions. Anything else thrown on a link loss escaped and ended the worker task silently: the
job stayed `Running` for ever (cancel had nothing to cancel) and every later job stayed `Queued`. It also affects the
WPF app. Now any exception fails the job (`Type: message`) and the worker carries on; the final STATUS send swallows
everything. Regression test `EngineTests.UnexpectedExceptionFailsTheJobAndTheWorkerCarriesOn` (hangs without the
fix). PC 67/67. Located with bench tracing (`NextTransfer.Bench/Tracing.cs`: in-flight call table printed by the
watchdog — it was empty, so the job was in no I/O call); `dotnet-dump`'s `dumpasync` cannot show .NET 11
runtime-async chains, so dumps were no help. The bench watchdog now dumps and exits if a job still will not end.

**Hang fix confirmed on hardware (0.9.5, `sleep=2`, settle 5, 12 runs):** 6/12 passed (50.5–52.7 KB/s), 6 stalls
(300 KB, 880 KB ×2, 84 KB, 344 KB, 28 KB), **no hang, watchdog never fired**. Run 12 showed the escaping type:
`ObjectDisposedException` on `SemaphoreSlim` — a request waiting on `NextLink._gate` while a reconnect disposed the
old link. `NextLink` now takes/releases the gate through `EnterAsync`/`Leave`, which turn a disposed gate into
`LinkException("Link is down.")` (and ignore a disposed Release). PC 67/67; app and bench build.

**Trigger separation (0.9.5 default `sleep=2`, issue 5, 2 Mbaud, chunk 4096, settle 5, 2 × 8 runs):** bench
`--reswitch` drops to 115200 and back on the *same* TCP connection before each run; every run/stall now logs its age
since connect and since the last switch. Each reconnect also switches baud (the server switches before `Connected`),
so "new connection without a switch" cannot be tested at 2 Mbaud.

| Run started after | Passed | Stall onset (s after last switch) |
|---|---|---|
| baud re-switch on an established connection (A) | **0/3** | 38.9, 18.0, 26.0 |
| reconnect after a stall (new TCP + switch, A and B) | 4/7 | 21.8, 34.0, 26.6 |
| previous run passed, no switch (B) | 3/5 | 80.1, 104.7 |

- **A baud switch alone is enough** to bring on the early fragile window — no new TCP connection needed. Stalls
  after a switch fall 18–39 s after it. Small samples; the background stalls (80 s, 105 s) were more frequent this
  session than in earlier ones (≈ 1 per 2 MB).
- Practical consequences: never re-switch baud mid-session (the app only switches on connect, already the case);
  holding off bulk data for ~40 s after a switch would avoid the early window but still leaves the background rate,
  so resume-after-loss is still needed.

**Prior art:** ZXNextRemote 1.16 (jclauzel, itch.io; NextSync-based Next file tool over the ESP) reports the same:
"During long or busy transfer sessions the ESP Wi-Fi link can occasionally drop"; "files over 10 MB may not transfer
reliably". Its answer is also to wait for the reconnect and resume (at the file, not the byte). It lists hardware flow
control on issue 5 as "pending validation" (we found it ignored). Forum question posted 2026-11-24:
`docs/forum-esp-stall.md`.

## Phase 6f — Resume after link loss (2026-11-24, `NXFT.NEX` 0.9.6)

- Protocol: HELLO `caps` byte (bit 0 resume) after the baud pair; OPEN_READ `[offset u32]`; OPEN_WRITE
  `[flags u8, offset u32]` (resumable = keep the partial file on link loss; resume = open existing + seek). See
  protocol.md and architecture.md §3.5.
- PC: `IResumableFileSystem`, `TransferEngine.ReconnectAsync` / `ResumeWait` 60 s / `MaxResumes` 10,
  `TransferJob.Resumes`, `NextServer.WaitForReconnectAsync`; the app and bench use it. Bench: `--direction up`
  (CRC-32 check on the Next), resume count per run, watchdog now `ResumeWait` + 30 s.
- Simulator: `DropLinkAfterBytes`, `ReconnectDelay`, `NoResumeSupport`. Tests 76/76 (6 new resume tests, 3 protocol).
- Next 0.9.6: `__code_l_xcc_size` 0. **Start-up crash found and fixed:** the first 0.9.6 build (BSS end 0xFD72)
  flashed white and returned to the Browser. Cause: z88dk's default `CLIB_MALLOC_HEAP_SIZE=-1` places a heap
  between BSS end and SP, and the CRT jumps to `__Exit` when `BSS_END + 512 + 15 > SP` (0xFF58), i.e. BSS must end
  by 0xFD49. 0.9.5 (0xFC57) fitted; 0.9.6 and a 0.9.5 build padded by 300 B (0xFD9C) did not. NXFT never calls
  malloc, so `build.ps1` now passes `-pragma-define:CLIB_MALLOC_HEAP_SIZE=0` and fails the build if
  `__code_l_xcc_size` ≠ 0 or the stack room (0xFF58 − BSS end) is under 400 B. 0.9.6 now: BSS end 0xFD4F, 521 B.
- Bench fix: `--expect` is now made absolute with `Path.GetFullPath`. Given with `/`, the engine (which splits local
  paths on `\`) took the whole path as the file name and recreated it as folders under the Next's `--dst`.

**Hardware results (issue 5, 2 Mbaud, chunk 4096, settle 5, 1 MiB random):**

| Direction | Completed + verified | Resumes per run | Time per run | Notes |
|---|---|---|---|---|
| Next→PC (SHA-256) | 10/10 | 0,0,0 in 3 runs; 1–4 in 7 (19 total) | 19–22 s clean, up to 134 s | reconnect gap 1–13 s |
| PC→Next (CRC-32 on the Next) | 10/10 | exactly 1 every run, always at 0 B | 44–51 s | one stall ~0–3 s into each job |

- Resume works in both directions: no failed job, no corrupt file.
- **Stall rate is higher than in 6e** (~2/MiB Next→PC, vs one per 2–5 MB). Each resume is an ESP reset + baud
  switch, which reopens the fragile window after a switch (6e): recovery breeds the next stall.
- **Upload stalls are systematic:** every PC→Next job stalled once before the first write was confirmed, then
  ran the full 1 MiB clean. The preceding step was the bench's CRC-32 request (the Next's C CRC-32 takes ~75 s
  per MiB, with the link idle) then 5 s settle. Unexplained; worth a trace of the first requests of a job.
- Same drop offsets in two Next→PC runs (888,832 and 929,792 B in runs 7 and 10). Possibly chance; watch for it.

**Upload stall trace (2026-11-24 evening, same NXFT 0.9.6, issue 5, 2 Mbaud, chunk 4096, settle 5, 1 MiB):**
- New tooling: `NextLink.Trace` (off by default; every send with attempt and timeout, each socket read and the
  frames decoded from it, timeouts, NAKs, stale replies, CRC errors, the fault) and bench `--trace S` (wire trace
  plus every file-system call start/end, from settle start until S s into the job and for S s after each resume).
- **Not reproduced: 8/8 uploads clean, 0 resumes, CRC OK**: 4 with `--trace 8` (32.7–39.2 KB/s) and 4 without
  (33.9–39.1 KB/s). Trace of every job start: Stats reset → Stat → Status → OpenWrite (≈ 257 ms) → Write, all first
  try; no timeout, NAK, stale reply or CRC error; Next `retries=0`. Same sequence and conditions as the 6f U2 run
  (CRC-32 then 5 s settle before each job), so the "systematic" stall depends on session conditions, not on the
  job's first requests. The earlier 6f session (`U` log, CRC step failing on the `--expect` path bug) stalled 5/10,
  and 6e already saw the background stall rate vary between sessions.
- **Second batch, 10 runs with `--trace 8`: 10/10 clean, 0 resumes**, 28.5–39.9 KB/s (median ≈ 37.5); no timeout,
  NAK, CRC error or link loss; Next `retries=0` throughout. Run 5 (28.5 KB/s) was slow in Next `rx` (43 vs ≈ 32 ms)
  and `gap` (46 vs ≈ 30 ms) with normal SD time, i.e. Wi-Fi/TCP delivery, not the card. Session total **18/18**
  uploads clean (6f: 10/10 stalled). The 0-byte stall is not systematic; treat it as part of the session-dependent
  ESP stall rate (6e) unless a trace shows otherwise.
- **Next→PC, 10 runs with `--trace 8`: all 10 hash OK; 7 runs stalled (8 stalls, 0–2 per run)**, 12–51 KB/s
  (clean runs 47–51 KB/s). All stalls fell within ~0.5–8 s of a job start or resume; every link loss surfaced as
  "No reply from the Next to Ping after 8 attempts" ≈ 20 s after the last good frame. Three stalls are cleanly in
  the trace window, and **all three are a truncated READ reply**: the 4103 B frame arrived as 2920 + 1136 B (47 B
  missing) once and 2920 + 1171 B (12 B missing) twice, then nothing. So the ESP forwarded most of the frame to
  TCP and kept the tail; the stall begins mid-frame, ESP→PC. (Three more only seem to end at the window's edge, two
  are ambiguous.)
- **Consequence for 6e's "junk 0 bad 0":** while a READ is outstanding the PC sends nothing for 10.8 s (the link gate
  blocks pings), and the Next drops the link after 10 s of silence. So the Next seeing nothing during a stall does
  not show that the ESP's PC→Next direction was frozen: nothing was sent. `uart 16` (port 0x133B read live at the
  loss: TX empty, no RX data, no overflow/framing) fits the same picture: the Next had pushed the whole 4103 B
  reply out of its UART, the PC received only 4056/4091 B of it, so **the ESP holds the tail**; and nothing arrived
  from the PC because the PC sent nothing. Whether a prompt retry would get through (and flush the held tail) is
  untested.
- Bench `--trace` now keeps the last 400 trace lines outside the window and writes them out at every link loss,
  then opens the window for the reconnect.
- **Quick retry (built, not yet on hardware):** `NextLink.QuickRetryTimeout` / `QuickRetryAttempts` (default 3),
  READ and WRITE only, off by default; bench `--quick-retry MS[:N]` (shown in the `Bench:` and `===` lines). A
  request answered after a quick timeout logs `Read seq N: no reply in … ms; answered on try K, … ms after the first
  send.` No Next change: a retry with the same seq is answered from the cached reply. Simulator models the stall
  (`--hold-tail`, `--lose-tail`). Simulator smoke at 1000 ms: tail released → original frame completes on try 2,
  cached resend arrives as `stale`; tail lost → CRC error → NAK → answered on try 3 (1.7 s), 0 resumes. A leftover
  synthetic NAK makes the next request retry once (harmless, existing behaviour). Tests 79/79 (3 new).
  How to read the hardware run: answered on try 2 with a `stale` duplicate = the ESP flushed the held tail on new
  traffic; answered after a CRC error = the tail was lost but PC→Next still worked; still a link loss = the ESP is
  frozen both ways, and the Next's `junk/bad/uart` now means something, since the PC sent during the silence.
- **Quick retry on hardware (Next→PC, 10 runs, `--quick-retry 1000 --trace 8`, `Q10.log`): 10/10 hash OK; 6 stalls
  caught by the quick retry, every one answered on try 2 (~1.08 s after the first send)**, so the PC→ESP→Next path
  works during a stall. But 5 of the 6 then lost the link ~27 s later via the automatic step-down (below), and one via
  "No reply to Ping after 8 attempts"; resumes 0–2 per run, 11–52 KB/s. Net: not yet better than without it.
- **What the trace shows — the ESP stops flushing on its own and falls one reply behind.** Read seq 104: 2920 +
  1172 B arrive (11 B held). The retry goes out; at once 2920 B arrive = the held 11 B (original frame completes) +
  the first 2909 B of the cached resend, then 1190 B, i.e. the resend is held back by 4 B in turn. From then on
  *every* reply (Pong, Status ack) arrives only when the PC sends its next frame: each request times out once
  (~0.8 s), its retry releases the previous reply (`stale`), and so on. The ESP's UART→TCP idle flush has stopped;
  it only sends when a full 2920 B segment fills, or when data arrives from the PC.
- **Then the step-down kills the link:** those retries exceed the step-down limit (> 3 in 64) ~5 s after the stall;
  `SET_BAUD` to 921600 meets the same lag, "did not verify", and the revert to 2 Mbaud fails too → link loss →
  ESP reset + reconnect (which clears the ESP state).
- **Next ideas (not built):** (1) nudge: when a reply is overdue (e.g. a partial frame and no bytes for ~50–100 ms),
  send a single non-SOF byte that the Next discards as junk, so the ESP flushes, instead of a full retry; (2) do not
  count a request as retried for the step-down when its late original reply turns up (`stale`): lag is not line
  noise; (3) find out whether the ESP ever leaves the no-flush state by itself, or only on reset.
- **Timeout mismatch (found while tracing, not changed):** a Write/Read waits `SlowOperation` 10 s + wire time
  (≈ 10.8 s) before its first retry, but the Next declares the link lost after 10 s of silence (`main.c`) and resets
  the ESP. So any single lost bulk frame becomes a full stall + resume; it can never be retried in place. A shorter
  first-attempt timeout for Write/Read (SD work is ~25 ms per 4 KiB) would let a one-off loss retry; it would not
  help when the ESP passthrough freezes outright (6e: `junk 0 bad 0`).

**Phase 6 closed (2026-11-24).** Transfers are reliable (resume; every bench run today completed with a matching
hash/CRC: 18/18 up, 30/30 down); throughput is 46–52 KB/s clean, lower when the ESP stalls. The stall is an ESP AT
1.2.0.0 transparent-mode flush fault (above); workarounds tried on the PC side do not beat resume. Carried forward:

**Next steps:**
1. ~~Trace the first requests of an upload job~~ (done; not reproduced). Keep `--trace 8` on hardware runs so the
   next stall is caught with its preceding frames.
1a. If throughput under stalls matters later: force an early reconnect on the first quick-retry recovery, or bench
   ESP normal mode for Next→PC replies (see the note below).
2. Reduce stalls after a resume: e.g. settle after a reconnect, or reconnect at a lower baud and step up later.
3. Trim the Next code (stack margin 521 B).
4. ~~Optional: 115200 with no baud switch at all~~ (done 2026-11-25: no ESP stall in 20 MiB; see "Baud comparison").
5. Repeat on issue 4 and issue 2.

**Last attempt: nudge + no step-down (2026-11-24, `N10.log`; bench `--nudge 150 --no-stepdown --quick-retry 1000`):
failed.** `NextLink.NudgeAfter` sends one 0x00 byte (the Next drops it while hunting SOF) after 150 ms of silence
while a reply is awaited; `--no-stepdown` sets `AutoStepDown = false`. 10/10 hash OK, but: runs 6–8 and 10 clean
(46–52 KB/s), runs 1, 3, 5 ≈ 16–17 KB/s with resumes, run 2 9 KB/s, run 4 **2.3 KB/s**, run 9 **1.0 KB/s (17 min)**;
7,783 nudges. Findings:
- **A nudge does not release the held data**; requests still needed the full 1 s retry (Read seq 81, 85, 89 … each
  "answered on try 2"). So the ESP flushes when more **UART data from the Next** arrives (the Next's cached resend),
  not on TCP data from the PC.
- **The no-flush state persists until the ESP is reset.** With the step-down off nothing reset it, and the link
  limped for minutes. The link loss → ESP reset → resume path is what actually clears it.
- Consequence: the app keeps its defaults (no quick retry, no nudge, step-down on). The options stay in `NextLink`
  and the bench (off by default) for future work. Simulator `--hold-tail` now releases on any inbound data.
- **Idea for later, not built:** treat the first quick-retry recovery as "ESP stuck" and force the reconnect at once
  (the Next resets its ESP) instead of waiting ~20 s for the silence timeout; each stall would cost a reconnect
  (~3–13 s) instead of ~20 s plus a reconnect. Or remove the cause with normal mode (below).

**ESP transparent mode vs normal mode (note, 2026-11-24).** NXFT uses transparent mode (`AT+CIPMODE=1` +
`AT+CIPSEND`) since phase 4 (plan.md): the UART carries the raw protocol stream both ways, so the Next needs no
`+IPD,<n>:` parsing on receive and no `AT+CIPSEND=<n>` / `>` / `SEND OK` handshake per reply: least code, stack and
latency on the Z80. It was chosen up front and **never measured against normal mode**; status.md listed normal mode as
"considered, not taken" without a reason, and the Nexus 1.7 analysis (which uses normal mode only, ≤ 115200)
recommended benching it first.
- Phase 6 traces put the Next→PC stall **inside transparent mode**: the ESP decides when to flush UART data to TCP
  (a full ~2920 B segment, or an idle gap), and that idle flush stops; it then flushes only when data arrives from the
  PC. In normal mode the Next states the length of every send and the ESP transmits it when complete — no idle-flush
  decision — so normal mode would most likely avoid the fault rather than work round it. Inference, untested.
- Cost of normal mode: a Next send path that splits a 4103 B reply into ≤ 2048 B `CIPSEND`s (AT 1.2 limit, per the
  Nexus analysis), and a `+IPD` parser on receive (the mode is per connection, both directions); a Next build with
  ~521 B of stack left; an estimated 10–25 % below clean transparent throughput (handshake per send). Roughly a day.
- Suggested first step if reopened: bench only the Next→PC READ reply via `AT+CIPSEND` at 2 Mbaud (Nexus idea 1).

**Deferred (user, 2026-11-23): 8 KiB chunks with a dedicated RX page.** Halves the READ request rate (kinder to the ESP)
and the fixed cost per byte (model: +20–40 %). The user also wants to explore buffering in page RAM to "buffer better
and minimise losses". Needs: RX frame in its own 8K page (8199 B > the work page's room beside 3.8 KB of path buffers),
`MaxPayload` / `MaxChunkSize` raised on both sides, `tx_frame` (ULA area, ends 0x5306) also too small for 8 KiB READ
replies. Other options considered and not taken: newer ESP AT firmware; ESP normal mode (`AT+CIPSEND=<len>`).

**Nexus 1.7 analysis (2026-11-24, side session):** see [nexus-analysis.md](nexus-analysis.md). Nexus uses only
ESP normal mode at ≤ 115200 and picks its baud from measured SD write latency. Its leading idea for NXFT is to
reconsider normal mode, starting with a bench test of Next→PC READ replies via `AT+CIPSEND` at 2 Mbaud. Other
ideas: time SD operations on the Next (CTC3) into PERF; a 2064-space flush before `AT`; wait for `WIFI GOT IP`
after an ESP reset; step the speed back up after idle.

## Phase 7 — Polish (2026-11-24, `feature/phase7-polish`)

Scope (user decisions 2026-11-24): drag-out to Explorer, CRC-32 verify **off by default**, **self-contained**
single-file exe. Next mouse deferred again.

- **7a: CRC-32 in assembler (`NXFT.NEX 0.9.7`).** `crc.asm` `crc32_init` builds a 1 KiB byte table (4 planes) at
  0x6400 inside the idle RX frame, once per `CRC32` request; `crc32_update` is ~125 T/byte (C nibble version was
  ~75 s per MiB). Checked in z88dk-ticks: `123456789` → `cbf43926`, 4 KiB split buffer matches zlib, n = 0 returns
  the input. Removing the C version freed code: stack margin **521 → 702 B** (BSS ends 0xFC9A). Uses the alternate
  register set (saved/restored), as `divulong.asm` already does.
- **7b: verify option.** `IChecksumFileSystem` (Next: `CRC32` request; PC: `LocalFileSystem.Crc32Async`),
  `TransferEngine.VerifyCrc`, `TransferJob.FilesVerified`. Mismatch → warning + one recopy; second mismatch fails
  the job. Settings checkbox, queue summary "n verified", app.log line. Simulator `--corrupt-write n,…`; bench
  `--verify`, and the bench now times its own CRC checks ("CRC OK in x s").
- **7c: drag-out.** `StagingArea` (Core) + `PaneDragDrop` `QueryContinueDrag` staging + `StagingDialog`; design in
  architecture.md §3.5. Engine's drive-root naming factored into `TransferEngine.TopLevelName` (shared with staging).
  PC-pane drags now carry `FileDrop` too (Explorer may move them; the pane refreshes after a Move).
- **7d: publish.** `pc/publish.ps1 [-WithNex]` → `pc/publish/NextTransfer.exe` (67.7 MB, git-ignored), profile
  `Properties/PublishProfiles/win-x64.pubxml`. With native-library self-extract only, the exe died at start-up:
  `BadImageFormatException` on WPF's mixed-mode `DirectWriteForwarder.dll`; `IncludeAllContentForSelfExtract`
  fixed it. Smoke test: copied to a folder outside the repo, started, listened on TCP 2350, logged to app.log.
- Tests: PC **89/89** (6 verify, 3 staging new).

**Hardware (2026-11-24, issue 5, 2 Mbaud, chunk 4096, 1 MiB, bench `--verify --trace 8`):**
- First attempt reported `verified 0`: the bench's `TracingFileSystem` did not expose `IChecksumFileSystem`, and the
  engine skipped verify silently. Fixed (wrapper forwards `Crc32Async`); the engine now warns "Not verified: one
  side cannot compute a CRC-32" instead of skipping in silence.
- **Next CRC-32: 7.1–7.2 s per MiB** (incl. SD read-back), every run, vs ~75 s with the C version.
- Down (`B.log`): 5/5 hash OK, 5/5 verified; clean runs 36.3–38.1 KB/s incl. verify; runs 1 and 4 hit the ESP stall
  (4 resumes each, 7.3–7.4 KB/s).
- Up (`C.log`): 5/5 completed, verified by the engine and by the bench's CRC, **0 resumes**; 26.6–31.5 KB/s incl.
  the 7.2 s verify (32.6–38.5 s per job).

**Manual drag-out checks (2026-11-24, WPF Debug build, steps in the session):**
- Step 5 **pass**: `D:/NXFT/rand1m.bin` dragged to an Explorer folder; staging survived 2 link losses (ESP stall,
  Next showed `uart 16`), the drop completed, SHA-256 `fd3567e8…` matches. Explorer copied (not moved) from staging.
- Step 6 **failed on the resume limit, not on drag code**: the folder `D:/NXFT` → Explorer. The link held only ~20 s
  after each reconnect; 3.5 MB arrived in 368 s, then the 11th loss failed the job ("Link is down",
  `MaxResumes` = 10 per job). The PC showed "Could not copy from the Next: Link is down" and the progress window
  closed by itself; the drop was cancelled.
- Step 6 **retry pass (2026-11-30, 460800, resume-limit change)**: `D:/NXFT` (10 files, 5 409 280 B) → `C:\Temp\NXFT-drag`
  in 199.8 s = 26.4 KB/s, **0 link losses**; sizes match, `bench1m.bin` and `rand1m.bin` SHA-256 match.
- Steps 7 (Esc) and 8 (mouse click on Cancel) **pass**: `D:/NXFT/rand1m.bin` → Explorer, cancelled after 10–14 s
  (jobs 2/3 "Cancelled" at 380 928 / 286 720 B); nothing dropped, the staging folders were removed at once, link
  stayed up. So the Cancel button does respond to the mouse during the OLE drag loop.
- Step 9 **pass**: `D:/NXFT/rand1m.bin` dragged Next pane → PC pane (`C:\Temp\NXFT-drag9`): an ordinary job straight
  to the target (not staged), 38.6 s = 26.5 KB/s, SHA-256 `fd3567e8…` OK; the usual progress on both sides.
- Step 10 **pass**: `C:\Temp\NXFT-drag9\rand1m.bin` dragged PC pane → Explorer (`C:\Temp\NXFT-drag10`): Explorer
  moved it (same volume), the PC pane refreshed by itself, SHA-256 OK. **All manual drag checks done.** (Esc mid-staging and whether Cancel responds to the mouse; Next → PC pane drag; PC pane →
  Explorer drag).

**Resume limit (approved and done 2026-11-30):** `MaxResumes` now counts only consecutive resumes *without
progress* (`TransferJob.ResumesWithoutProgress`, reset when `BytesDone` grew since the last resume); `Resumes` and
the warnings are unchanged. Affects app and bench. Tests: `Resume_StopsAfterMaxResumes_WithoutProgress` (drops at
100 000/100 001/100 002 sim bytes, no reply between) and `Resume_ManySpacedDrops_ExceedingMaxResumes_Complete`
(12 drops, completes). PC **90/90**.

**Published exe (2026-11-30):** `pc/publish.ps1` (expected `NETSDK1244` warning about
`IncludeAllContentForSelfExtract`), copied to `C:\Temp\NXFT-publish\NextTransfer.exe` (67 701 683 B) and run instead
of the Debug app: listened on TCP 2350, Next reconnected, `D:/NXFT/bench1m.bin` → `C:\Temp\NXFT-pubtest` in 37.7 s =
27.2 KB/s at 460800, SHA-256 `51d302b9…` OK. **Phase 7 closed.**

### Baud comparison and drive-list fix (2026-11-25, issue 5, NXFT 0.9.7)

Prompted by forum replies (forum-esp-stall.md): Simon Goodwin advised ≤ 460800. Bench: Next→PC, new 1 MiB random
`D:/NXFT/bench1m.bin` (SHA-256 `51d302b9…`; PC copy in the session scratchpad), chunk 4096, settle 5, `--trace 8`,
10 runs per rate. Session B1 ran 115200 → 460800 → 2 Mbaud; B2 (after the fix below) ran 2 Mbaud → 460800 → 115200.

**Bug found: `PC_DRIVES` killed the link after every job.** The Next asks for the PC's drives (`PcDrives` upcall)
after a job; `LocalFileSystem.GetDrivesAsync` checked `IsReady` drive by drive, and a disconnected network mapping
(`M:`) took **21 s** to report "not ready". The PC holds the link while it answers, the Next drops it after 10 s of
silence, so the next job's first request failed and resumed at 0 B (~13 s lost). In B1 this hit every run at 115200
and 460800 and some at 2 Mbaud. It very likely explains the "systematic" 0-byte upload stalls of 6f (session-dependent
because it depends on the network mapping's state) and affects the app whenever the Next's PC pane lists drives.
Fix: drives are probed in parallel and any drive that has not answered within 1.5 s (`DriveProbeTimeout`) is
left out. B2: no 0-byte losses (16 `PcDrives` upcalls answered).

**ESP stalls mid-transfer** (0-byte losses excluded; all 60 runs hash OK):

| Rate | B1 | B2 | Clean KB/s | Mean KB/s incl. stalls (B1 / B2) |
|---|---|---|---|---|
| 115200 | 0 stalls / 10 MiB | 0 / 10 MiB | 9.1–9.4 | 9.1 / 9.2 |
| 460800 | 0 / 9 MiB (run 1 failed at link set-up) | 1 / 10 MiB (run 1, 745 KB, ~50 s after the switch down from 2 Mbaud) | 23.6–26.7 | ≈ 23 (corrected for the bug) / 24.7 |
| 2 Mbaud | 15 / 9 MiB (run 1 failed at link set-up) | 10 / 10 MiB, 5 runs clean | 47.8–52.6 | ≈ 15 / 31.2 |

- **The stall rate depends on the rate:** 1 stall in 39 MiB at ≤ 460800 against 25 in 19 MiB at 2 Mbaud, whichever
  order the sets run in. 115200 with no baud switch at all: never stalled. At 2 Mbaud a stall is often followed by
  another ~37 KB after the resume (the window after a switch, 6e).
- In sustained use 460800 beat 2 Mbaud in B1 (≈ 23 vs ≈ 15 KB/s) and lost in B2 (24.7 vs 31.2); 2 Mbaud varies a lot
  between sessions, 460800 does not, and each 2 Mbaud stall costs 8–20 s.
- **Decision (user, 2026-11-25): default Max baud 460800.** `AppSettings.DefaultMaxBaud`; `SettingsVersion` 1 lowers
  a stored 2 Mbaud once (existing installs had the old default stored); 2 Mbaud stays selectable. Also reduces stall
  recovery to a rare event, which matters more for large folders (`MaxResumes`, step 6 above).
- Tests 89/89. Logs: `U0.log`, `B1.log`, `B2.log` (session scratchpad).
- **PC→Next at 460800 (`U2.log`): 10/10 completed, CRC-32 OK on the Next, 0 resumes**, 21.6–23.6 KB/s.
- **WPF app (Debug):** the user's stored `MaxBaud` 2000000 was migrated to 460800 (`SettingsVersion` 1); negotiated
  460,800 at once; `D:/NXFT/bench1m.bin` → `C:\Temp\NXFT-test` in 39.8 s = 25.7 KB/s, 0 resumes, SHA-256 OK.
- Not yet done: issue 4 / issue 2 boards.

### Start-up hang from GetIt (2026-12-02, NXFT 0.9.8, verified on hardware)

Run from the GetIt download folder, 0.9.7 stopped on "reading drives...". `/SYS/NXFT.CFG` resolved to a drive
without the file, the `C:/SYS` fallback had none either (on a KS3 it lives in `D:/SYS`), so there was no `drives=`
line and the scan probed every letter C..P; F_OPENDIR on an unmapped letter never returns.

- **`fs.c` `drive_mapping`:** NextZXOS IDE_DOS_MAPPING ($00F7) through M_P3DOS (C=7, TEMP_SP): L = letter,
  BC = 18-byte buffer `P3_MAPBUF` (0x57E0, must be in 0x4000–0xBFE0; BSS is above). Fc=1/Fz=1 = not mapped.
  `fs_drive_ok` = mapped; if the call fails (no NextZXOS) only C: and D: count. The scan probes letters that are
  mapped and, if `drives=` is set, listed; without `drives=` M: (RAM disk) is skipped (user decision).
- **`cfg.c`:** paths `/SYS`, `D:/SYS`, `C:/SYS`, lettered ones opened only if `fs_drive_ok`; `cfg_save` rewrites
  the file it read (`cfg_found`) before trying the list, so a second copy never shadows the first.
- Start-up screen shows "Scanning X:" / "Free space X:" under the version line, so a stall names the letter.
- Stack room after the change: 504 bytes (build minimum 400).
- **Hardware (2026-12-02):** all NXFT files removed from the Next, 0.9.8 fetched with GetIt and run from its
  download folder on C: with no `NXFT.CFG` anywhere: start-up completed and the app worked.

## Environment notes

- .NET SDK 11.0.100 was installed via winget on this machine; the 10.x SDKs remain.
- `pc/Directory.Build.props` enables `TreatWarningsAsErrors`.
- Write build and test logs to the scratchpad, not the repo: `dotnet test > <file> 2>&1`, then grep it.
- PowerShell scripts are blocked by the execution policy when run as `powershell -File`; run them in-session
  (`& .
extuild.ps1`).
