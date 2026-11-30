# Spectrum Next File Transfer — implementation plan

> Approved 2026-11-21. Progress is tracked in [status.md](status.md); decisions made during the build are recorded there too.

## Context

Greenfield project (empty folder, no git). Goal: move files between a Windows PC and a ZX Spectrum Next
(KS1/KS2/KS3) over Wi-Fi via the Next's ESP8266 ESP-01 (AT firmware, 115200 baud default).

Two front ends, one protocol:
- **PC app** (C# WPF): Explorer-style dual pane (PC | Next), breadcrumbs, drive selection, full mouse +
  keyboard multi-select, drag & drop between panes and within a pane, transfer queue.
- **Next app** (`.nex`): its own dual-pane browser (Next | PC) with the same capabilities: select
  drive/folder/files (single or multiple) and send to the PC, or pull from the PC.

Decisions taken: WPF on .NET 11 (`net11.0-windows`; STS now 24 months ≈ same end date as .NET 10 LTS;
only SDK 10.x installed → install SDK 11 in phase 1); own protocol; auto link speed by probing.

Reference findings (ZX-Next-Unite/NextSync5, MIT): PC = TCP server, Next = client; framed packets with
checksum + per-block ack; 2 KB chunks; ~23–30 KB/s at raised baud. We borrow concepts only, no code.

**No hardware flow control on any board**: the ESP-01 module's 8 pins (GND, VCC, TX, RX, EN, RST, GPIO0,
GPIO2) do not expose U0CTS/U0RTS (GPIO13/15). KS1/KS2/KS3 are therefore treated identically; flow
control is done in the protocol.

## Architecture

### Link topology
- PC app runs a **TCP server** (default port 2350, configurable) and answers a **UDP discovery** broadcast.
- Next app: verifies ESP (`AT`, `ATE0`, `AT+CIFSR`; Wi-Fi credentials already stored in ESP via NextZXOS
  setup), discovers the PC via UDP broadcast (fallback: IP stored in `C:/SYS/NXFT.CFG`), then
  `AT+CIPMUX=0`, `AT+CIPSTART="TCP",ip,port`, `AT+CIPMODE=1`, `AT+CIPSEND` → **transparent mode**
  (raw bytes, no `+IPD` parsing overhead). Exit: 1 s guard, `+++`, 1 s guard, `AT+CIPCLOSE`.
- Speed negotiation after connect (same on all boards): start at 115200, PC sends `SET_BAUD` stepping
  230400 → 460800 → 921600 → ~2 Mbaud; Next issues `AT+UART_CUR=n,8,1,0,0` (flow control off),
  reprograms its UART prescaler for the current video timing, then a CRC-checked burst test in both
  directions must pass or both sides revert (timeout-based) to the last good rate. Highest clean rate
  is saved in the Next config; runtime error rate above threshold → automatic step down.

### Protocol (`docs/protocol.md` is the source of truth)
- Frame: `0xA5 | type u8 | seq u8 | len u16 LE | payload[len ≤ 4096] | CRC-16/CCITT u16`.
- **PC is the transfer master.** All bulk transfers are executed by the PC's transfer engine, whichever
  side the user started them from. This keeps the Next code small: it is an RPC executor plus a UI.
- PC → Next requests: `HELLO`, `DRIVES`, `LIST(path, offset)` (paged, LFN, 32-bit size, FAT date/time,
  attrs), `STAT`, `MKDIR`, `DELETE`, `RMDIR`, `RENAME/MOVE` (same drive → `F_RENAME`),
  `OPEN_READ`, `READ(chunk)`, `OPEN_WRITE(size, date)`, `WRITE(chunk)`, `CLOSE(commit|abort)`,
  `CRC32(path)` (optional verify), `SET_BAUD`, `PING`.
- Next → PC (only inside the reply to the PC's idle `PING`, so the stream never collides):
  `PC_DRIVES`, `PC_LIST(path)` (so the Next UI can browse the PC), and
  `JOB(op=copy|move, src side, src paths[], dst side, dst dir)` which the PC enqueues and runs.
- Flow (software only): stop-and-wait per chunk. Next receives a whole chunk into RAM with a tight asm
  RX loop, ACKs, *then* writes to SD, so no SD latency ever occurs while bytes are arriving and the
  512-byte UART RX FIFO cannot overflow. Next→PC chunks are paced to the ESP's transparent-mode buffer.
  Chunk size is tunable (start 2 KB, measure up to 4 KB). NAK/timeout → resend (max 8), then abort with
  the partial file deleted.
- **CPU at 28 MHz**: the Next app saves nextreg 0x07, sets 28 MHz on start and restores it on every
  exit path (incl. BREAK/error). UART baud derives from the video clock (prescaler), so CPU speed does
  not change line rate, but it gives ~300 T-states/byte at 921600 (vs ~38 at 3.5 MHz), and cuts CRC
  and SD time between chunks, shrinking stop-and-wait dead time. Required for anything above ~230400.
- Expected throughput: ~9–10 KB/s at 115200; target 25–40 KB/s at the probed higher rates.

### Repository layout
```
docs/protocol.md                 frame format, opcodes, error codes, sequence diagrams
pc/NextTransfer.sln
pc/src/NextTransfer.Protocol/    Frame codec, CRC16/CRC32, opcode records (pure, no I/O)
pc/src/NextTransfer.Core/        IFileSystemProvider (LocalFs, NextFs), NextLink (TCP server, discovery,
                                 request/response, retries), TransferEngine (queue, recursion, conflicts,
                                 move = copy+verify+delete, cancel, progress/ETA)
pc/src/NextTransfer.App/         WPF, CommunityToolkit.Mvvm
    Views/FilePane.xaml          breadcrumb bar (clickable + editable), drive combo, virtualised ListView
                                 (Name/Size/Type/Modified, sortable), status line
    Views/TransferQueue.xaml     progress, speed, ETA, cancel; conflict dialog (overwrite/skip/rename/all)
    Behaviours/DragDrop*.cs      intra/inter-pane DnD, Ctrl = copy / Shift = move, drop from Windows
                                 Explorer onto Next pane; later: drag Next items out to Explorer
                                 (virtual files, CFSTR_FILEDESCRIPTOR/FILECONTENTS)
pc/src/NextTransfer.Simulator/   Fake Next speaking the protocol over TCP against a local folder, with
                                 configurable baud throttling, latency, and byte drop/corruption
pc/tests/NextTransfer.Tests/     xUnit: codec/CRC vectors, engine against simulator, fault injection
next/                            z88dk (`zcc +zxn -subtype=nex -clib=sdcc_iy`)
    src/main.c                   main loop: UI input ↔ link poll; 28 MHz set/restore
    src/uart.asm                 UART TX/RX (ports 0x133B/0x143B), prescaler per video timing
    src/esp.c                    AT command layer, discovery, connect, transparent mode, baud change
    src/proto.c / crc.asm        framing, CRC-16 table, CRC-32
    src/fs.c                     esxDOS/NextZXOS rst 8 wrappers: drives, opendir/readdir (LFN),
                                 open/read/write/close, mkdir, unlink, rename, stat, getcwd/chdir
    src/ui.c / font.asm          80×32 tilemap text UI, two panes, breadcrumb line, drive picker,
                                 cursor + SPACE/Shift multi-select, F-key bar, Kempston/PS2 mouse,
                                 transfer progress, connection status
    build.ps1                    builds NXFT.NEX
tools/                           build/run scripts
```

### UX parity (both apps)
Keyboard: arrows/PgUp/PgDn/Home/End, Enter = open, Backspace = up, Tab = switch pane, Ctrl+A,
Space/Ctrl-click toggle, Shift range, F5 copy, F6 move, F2 rename, F7 mkdir, Del delete, F10/Esc quit
(Next maps to its keys: EDIT/symbol shift combos documented on-screen).
Mouse: click/double-click, Ctrl/Shift click, rubber-band (PC), drag & drop (PC), click-select (Next).

### Filesystem rules
- FAT32 limits enforced on PC→Next: 4 GB max file, illegal chars `\ / : * ? " < > |` → prompt/sanitise,
  case-insensitive collision check. Timestamps preserved both ways (FAT date ↔ DateTime).
- "Copy whole drive" = recursive copy of the drive root into a named PC folder (`Next_C`).
- Same-machine move: rename if same volume, otherwise copy+delete.

## Phases (each ends runnable and verified)

1. **Scaffold + protocol**: install .NET 11 SDK (`winget install Microsoft.DotNet.SDK.11`), `git init` on a branch, `.gitignore`, `docs/protocol.md`, Protocol lib, tests.
2. **Simulator + Core**: NextLink, LocalFs/NextFs providers, TransferEngine; integration tests against
   the simulator (incl. throttled 115200 and fault injection).
3. **WPF app** against simulator: dual panes, breadcrumbs, selection, DnD, queue, conflicts, settings.
4. **Next comms**: install z88dk (+ CSpect/MAME for emulation), UART + ESP + discovery + transparent
   link + RPC executor with a minimal status screen → real PC app browses/transfers to a real Next.
5. **Next UI**: dual-pane browser, PC browsing via `PC_LIST`, `JOB` initiation, progress.
6. **Speed**: baud probing ladder, auto step-down, measure and tune chunk size/pacing.
7. **Polish**: drag Next items out to Windows Explorer, CRC-32 verify option, published single-file exe.
   (Next-side mouse support, deferred here from phase 5, was deferred again on 2026-11-24.)

## Verification
- `dotnet build` + `dotnet test` each PC phase (codec vectors, engine vs simulator with 1 % byte
  corruption and dropped frames, cancel/resume, 0-byte and >64 KB/>16 MB files, deep trees, LFN/Unicode).
- Manual: run App + Simulator, round-trip a folder tree, compare hashes.
- Next: build `NXFT.NEX`, test in emulator where ESP emulation allows, then on real hardware KS1/KS2/KS3:
  record the highest stable probed baud per board; transfer a full SD card folder both ways and diff
  SHA-256s on PC.
- Throughput logged by the PC app per transfer.

## Risks / open points
- ESP AT firmware version on each board (UDP broadcast, `AT+UART_CUR` support) — check with `AT+GMR` in
  phase 4; manual IP fallback covers discovery; probing falls back to 115200 if `UART_CUR` is absent.
- Achievable baud without flow control depends on ESP buffering under Wi-Fi stalls — the probe +
  step-down logic exists for exactly this; real numbers only come from hardware.
- Exact UART prescaler port bits (incl. high bits on newer cores) — verify against current core docs
  before coding `uart.asm`.
- Hardware testing on KS1/KS2/KS3 must be done by you; I can only verify against the simulator/emulator.
