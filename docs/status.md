# Status and handover

Last updated: 2026-11-21 (phase 3). Branch: `feature/phase1-protocol`. Remote: https://github.com/TonyAPreston/spectrum-next-file-transfer (private).

## Phase status

| Phase | Scope | State |
|---|---|---|
| 1 | Scaffold, protocol spec, Protocol lib, unit tests | **Done** |
| 2 | Core (link, server, file systems, transfer engine), Simulator, integration tests | **Done** — 49/49 tests pass |
| 3 | WPF app against the simulator | **Done** — core flows verified live; checklist below for the rest |
| 4 | Next comms: z88dk toolchain, UART, ESP AT, discovery, transparent link, RPC executor | Not started — **next** |
| 5 | Next UI: dual pane, PC browsing via upcalls, JOB submission, progress | Not started |
| 6 | Baud probing ladder, auto step-down, chunk tuning | PC side partly done (`NextConnection.SetBaudAsync`) |
| 7 | Drag out to Windows Explorer, CRC-32 verify, single-file publish | Not started |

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

## Phase 4 notes (Next side)

- Install z88dk (Windows build) and an emulator (CSpect or MAME; check which emulates the ESP).
- Verify against current core docs before writing `uart.asm`: UART ports 0x133B (TX/status) and 0x143B
  (RX/prescaler), prescaler high bits on newer cores, video-timing-dependent clock (nextreg 0x11).
- Check ESP firmware with `AT+GMR`: is UDP broadcast supported (else use the manual IP in `C:/SYS/NXFT.CFG`),
  and is `AT+UART_CUR` supported (else stay at 115200)?
- Reference for comparison only, no code copying: ZX-Next-Unite / NextSync5 (MIT) — PC server, Next client,
  ~23–30 KB/s at raised baud.

## Environment notes

- .NET SDK 11.0.100 was installed via winget on this machine; the 10.x SDKs remain.
- `pc/Directory.Build.props` enables `TreatWarningsAsErrors`.
- Write build and test logs to the scratchpad, not the repo: `dotnet test > <file> 2>&1`, then grep it.
