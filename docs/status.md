# Status and handover

Last updated: 2026-11-21. Branch: `feature/phase1-protocol`. Remote: https://github.com/TonyAPreston/spectrum-next-file-transfer (private).

## Phase status

| Phase | Scope | State |
|---|---|---|
| 1 | Scaffold, protocol spec, Protocol lib, unit tests | **Done** |
| 2 | Core (link, server, file systems, transfer engine), Simulator, integration tests | **Done** — 49/49 tests pass |
| 3 | WPF app against the simulator | Not started — **next** |
| 4 | Next comms: z88dk toolchain, UART, ESP AT, discovery, transparent link, RPC executor | Not started |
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

## Phase 3 — what to build next (WPF, `pc/src/NextTransfer.App`)

- `net11.0-windows`, `UseWPF`, CommunityToolkit.Mvvm. Add to `NextTransfer.slnx`.
- Startup: `NextServer.Start()`. On `Connected`, create `UpcallDispatcher(local, engine, conn).Attach()` and set
  `engine.StatusSink = (_, s) => conn.SendStatusAsync(s)` (exactly as `Rig.StartAsync` does in
  `tests/NextTransfer.Tests/IntegrationTests.cs`).
- `FilePane` user control bound to an `IFileSystem` + current path: drive combo, breadcrumb bar from
  `PathUtil.Breadcrumbs` (clickable; editable on click), virtualised `ListView`/GridView (Name, Size,
  Type, Modified; sortable; folders first), status line (item count, selection size, free space).
- Path `""` means the drive list; `PathUtil.GetParent` of a root returns `""`.
- Keyboard: arrows, PgUp/PgDn, Home/End, Enter, Backspace, Tab (switch pane), Ctrl+A, Space/Ctrl-click,
  Shift range, F5 copy, F6 move, F2 rename, F7 mkdir, Del, F10/Esc. Mouse: rubber-band select.
- Drag & drop: between panes and within a pane (Ctrl = copy, Shift = move; default copy across machines,
  move within the same drive). Accept `DataFormats.FileDrop` from Windows Explorer onto either pane.
- Transfer queue panel bound to `TransferEngine.JobAdded/JobChanged` (marshal to the dispatcher):
  progress, speed, ETA, warnings, cancel. Conflict dialog backing `TransferEngine.ConflictResolver`
  (Overwrite / Skip / Keep both / Cancel + "apply to all").
- Connection indicator: Next IP, app/core version, baud, retries (`NextLink.Statistics`).
- Settings: TCP port, chunk size, theme (light/dark, follow Windows).
- Refresh panes when a job finishes touching their directory.
- Verify by running the simulator (`--baud 115200`) and copying trees both ways.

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
