# NXFT link protocol — version 1

Single source of truth for the PC app (`pc/src/NextTransfer.Protocol`) and the Next app (`next/src/proto.c`).
All multi-byte integers are **little-endian**.

## 1. Transport

| Item | Value |
|---|---|
| Discovery | UDP port **2351** (broadcast) |
| Link | TCP port **2350**, PC = server, Next = client |
| ESP mode | `AT+CIPMUX=0`, `AT+CIPMODE=1`, `AT+CIPSEND` (transparent) |
| UART | 8N1, no hardware flow control (ESP-01 exposes no RTS/CTS) |
| Next CPU | 28 MHz for the lifetime of the app (nextreg 0x07 saved/restored) |

### 1.1 Discovery

1. Next → broadcast `255.255.255.255:2351`: ASCII `NXFT?` followed by protocol version (u8).
2. PC → unicast reply to sender: ASCII `NXFT!`, protocol version (u8), IPv4 (4 bytes, network order),
   TCP port (u16), host name (str, see §2.2).
3. Next connects to the given IPv4/port. If no reply in 3 s (three attempts), the Next uses the IP in
   `C:/SYS/NXFT.CFG`, or asks the user.

### 1.2 Connection sequence (Next side)

```
AT            -> OK                (probe; reset ESP via nextreg 0x02 if silent)
ATE0          -> OK
AT+CIFSR      -> +CIFSR:STAIP,"a.b.c.d"
(discovery)
AT+CIPMUX=0   -> OK
AT+CIPSTART="TCP","<ip>",2350 -> CONNECT / OK
AT+CIPMODE=1  -> OK
AT+CIPSEND    -> OK, '>'           now transparent
```

Leaving transparent mode: ≥1 s silence, `+++` (no CR/LF), ≥1 s silence. The TCP link stays open.

## 2. Framing

```
+------+------+-----+---------+-----------------+---------+
| 0xA5 | type | seq | len u16 | payload[len]    | crc u16 |
+------+------+-----+---------+-----------------+---------+
```

* `crc` = CRC-16/CCITT-FALSE (poly 0x1021, init 0xFFFF, no reflection, no xorout) over
  `type, seq, len, payload` (SOF excluded).
* `len` ≤ **4352** (`MaxPayload`). Receivers resynchronise by hunting for `0xA5`, rejecting frames whose
  `len` exceeds `MaxPayload` or whose CRC fails.
* The data chunk size (`ChunkSize`) is negotiated in `HELLO`; default 2048, max 4096. The accepted value is a
  **ceiling**: the PC may use any smaller size for a `READ` length or `WRITE` payload, and change it between
  requests (from PC app 6d it proposes 4096 and applies its own setting below the Next's answer).

### 2.1 Roles and sequencing

* **The PC is master.** Only the PC originates requests on the link, except for *upcalls* (§4), which
  the Next may only send **as the reply to a `PING`**. The stream therefore never carries two
  outstanding requests.
* The PC increments `seq` (mod 256) for every new request and repeats the same `seq` on a retry.
* Response `type` = request `type | 0x80`, same `seq`. Errors use `ERROR` (0xFF), same `seq`.
* **Idempotent retries:** if the Next receives a request whose `seq` equals that of the last request it
  completed, it re-sends the cached reply without executing it again (protects `WRITE`, `MKDIR`…).
* On CRC failure the receiver may send `NAK` (0xFE, `seq` = 0, empty) to trigger an early retry.
* **No bytes may arrive while the Next is busy with SD I/O.** The Next fully receives a request into
  RAM, performs any SD read/write, and only then sends its reply; the PC never sends the next request
  before that reply. This is the software substitute for RTS/CTS.
* `HELLO` resets Next-side state: all open handles are closed (open write handles are aborted, except resumable
  ones, see below).
* PC retry policy: timeout = `2 × wire time + 750 ms`, up to 8 attempts, then the link is reset.

### 2.2 Field encodings

| Name | Encoding |
|---|---|
| `str` | u8 length + bytes, ISO-8859-1. Max 255. PC replaces unrepresentable chars with `_`. |
| Next path | `C:/GAMES/foo.nex` — drive letter, colon, `/` separators. |
| PC path | Native Windows path (`C:\Users\x`), shown verbatim on the Next. |
| `attr` | FAT attribute byte: 0x01 RO, 0x02 hidden, 0x04 system, 0x10 directory, 0x20 archive |
| `fdate`,`ftime` | FAT date/time words (date: y-1980<<9 \| m<<5 \| d; time: h<<11 \| m<<5 \| s/2) |

## 3. PC → Next requests

| Type | Name | Request payload | Response payload |
|---|---|---|---|
| 0x01 | HELLO | ver u8, chunk u16 (proposed) | ver u8, chunk u16 (accepted), maxPayload u16, app str, core str, machine u8 (board id), [curBaud u32, storedBaud u32, [caps u8]] |
| 0x02 | PING | — | `PONG` (0x82, empty) **or** an upcall frame (§4) |
| 0x03 | DRIVES | — | n u8, n × { letter u8, flags u8, totalKiB u32, freeKiB u32, label str } |
| 0x04 | LIST | offset u16, path str | more u8, n u8, n × entry |
| 0x05 | STAT | path str | entry (name = leaf name) |
| 0x06 | MKDIR | path str | — |
| 0x07 | DELETE | path str | — |
| 0x08 | RMDIR | path str | — (fails `NotEmpty` unless empty) |
| 0x09 | RENAME | from str, to str | — (same drive only) |
| 0x0A | OPEN_READ | path str, [offset u32] | handle u8, size u32 (whole file) |
| 0x0B | READ | handle u8, length u16, [delay u8] | data (shorter than `length` only at EOF) |
| 0x0C | OPEN_WRITE | size u32, fdate u16, ftime u16, path str, [flags u8, offset u32] | handle u8 |
| 0x0D | WRITE | handle u8, data | written u16 |
| 0x0E | CLOSE | handle u8, mode u8 (0 commit, 1 abort) | — (abort on a write handle deletes the file) |
| 0x0F | CRC32 | path str | crc u32 (CRC-32/ISO-HDLC) |
| 0x10 | SET_BAUD | baud u32 | — (sent at old rate, then §5) |
| 0x11 | ECHO | data | same data |
| 0x12 | STATUS | jobId u16, filesDone u16, filesTotal u16, bytesDone u32, bytesTotal u32, name str, [state u8] | — |
| 0x13 | BYE | — | — (Next leaves transparent mode and closes) |
| 0x14 | STATS | [flags u8: bit 0 = reset after reading] | ver u8 (1), fps u8, linesPerFrame u16, requests u32, rx u32, gap u32, work u32, sd u32, tx u32, ui u32, bytesIn u32, bytesOut u32, crcErrors u16, retries u16 |

`HELLO` baud trailer (phase 6, optional): `curBaud` is the nominal ladder rate the Next UART runs at (115200 at
the start of every session), `storedBaud` the last rate the Next confirmed (`baud=` in `NXFT.CFG`, 0 = none). A
reply without the trailer means the Next cannot change baud; the PC then skips the ladder.

**Resume after link loss (phase 6f, NXFT 0.9.6).** `caps` follows the baud pair (absent = 0). Bit 0 = resume: the
Next accepts the optional `OPEN_READ` offset (it seeks there; the reply still gives the whole file's size) and the
optional `OPEN_WRITE` flags + offset. Flag bit 0 *resumable*: if the link drops (or a new `HELLO` arrives) while the
handle is open, the Next closes the file **without** deleting it. Flag bit 1 *resume*: open the existing file and
continue writing at `offset` (error `BadPath` if the file is shorter); the PC sends both bits when resuming.
`CLOSE(abort)` still deletes the file. The PC sends these fields only when bit 0 is set: an older Next would ignore an
offset and read or write from 0. After a link loss the PC waits for the Next to reconnect (default 60 s) and reopens
the interrupted file at the last byte the writer confirmed; the side that did not drop keeps its file open.

`STATS` (phase 6, diagnostic; older Next builds answer Unsupported): times are in raster-line ticks
(`fps × linesPerFrame` per second, ~64 µs). `rx` = SOF → frame complete; `work` = frame complete → reply
starts (includes `sd`, the esxDOS read/write calls of READ/WRITE); `tx` = reply written to the UART;
`gap` = reply written → next SOF (PC, Wi-Fi, ESP and the Next's own loop); `ui` = Next UI work while connected.

`entry` = attr u8, size u32, fdate u16, ftime u16, name str.
Drive `flags`: 0x01 read-only, 0x02 removable, 0x04 RAM drive.
`READ` `delay` (optional, 6d): milliseconds the Next waits before sending the reply; absent = 0. A safety knob for
the ESP passthrough stall described in architecture.md; NXFT before 0.9.2 ignores it.

`LIST` packs as many entries as fit in `MaxPayload`; `more` = 1 if the PC must request again with
`offset += n`. Entries `.` and `..` are never sent.

## 4. Upcalls (Next → PC, only as the reply to `PING`)

| Type | Name | Upcall payload | PC response (type \| 0x80) |
|---|---|---|---|
| 0x40 | PC_DRIVES | — | as `DRIVES` response |
| 0x41 | PC_LIST | offset u16, path str | as `LIST` response |
| 0x42 | JOB | op u8 (0 copy, 1 move), srcSide u8, dstSide u8, dstDir str, n u8, n × path str, [conflict u8] | jobId u16 |
| 0x43 | CANCEL | jobId u16 | — |
| 0x44 | PC_MKDIR | path str | — |
| 0x45 | PC_DELETE | path str | — (file or folder, recursive; the app sends it to the Recycle Bin) |
| 0x46 | PC_RENAME | from str, to str | — |

Side: 0 = Next, 1 = PC. The PC executes every job with its own transfer engine, sending `STATUS` to the
Next once per file and at most twice per second, so the Next UI can show progress.

Optional trailing bytes (added in phase 5; a receiver that does not find them uses the default):
* JOB `conflict`: 0 ask on the PC (default), 1 overwrite, 2 skip, 3 keep both (`name (2).ext`).
* STATUS `state`: 0 running (default), 1 done, 2 failed, 3 cancelled. The PC sends one final STATUS with
  state ≠ 0 when a job involving the Next ends (name = error message on failure).

Upcall reply handling on the Next: it waits for the PC's response with the PING's `seq`. A repeated
PING with the same `seq` means the upcall was lost and gets the cached upcall resent. A request with a
new `seq` means the PC's response was lost: the Next handles that request normally and sends the
upcall again at the next PING, except `JOB`, which is never re-sent (the PC may already have queued it).

## 5. Baud change

1. PC sends `SET_BAUD(b)` (`b` must be a ladder rate, else `Unsupported`); Next replies OK at the current rate.
2. Next leaves transparent mode and sends `AT+UART_CUR=a,8,1,0,0`, where `a` is the rate its divider really
   produces (`clk / round(clk / b)`, e.g. 933333 for 921600), so both ends agree to within the ESP's own
   divider error. It switches its prescaler and probes with `AT`. On failure it goes back to the old rate (and,
   if the ESP did switch after all, tells it blind to return) and probes again; if the ESP is lost the link is
   dropped and the normal reconnect (hard reset) recovers it.
3. Next re-enters transparent mode (`AT+CIPSEND`) and waits for the PC. It also resets its `last_rx` clock, so
   the 10 s link-lost check starts from here. If the switch failed and the Next is still at the old rate, it
   answers the next `ECHO` with `ERROR Io` ("Baud change failed"); any request clears that state. (TCP decouples
   the PC from the Next's UART, so the `ECHO` would otherwise verify at either rate.)
4. PC waits 3 s, then sends `ECHO` with 4 KiB of pseudo-random data, up to 3 tries, **without faulting the
   link**. Pass → rate kept. `ERROR` reply → the Next is still at the previous rate: the PC switches its own
   notion back and the step has failed, with no recovery. No valid reply → PC sends `SET_BAUD(previous)` twice
   (ignoring failures), switches its own notion of the rate back, waits about 4 s and probes with a 16-byte
   `ECHO` for up to 8 s (not `PING`, whose reply may carry an upcall); only if that fails is the link faulted. The Next independently **reverts** (to the previous rate, via the same steps) if no valid frame
   arrives within 6 s of re-entering transparent mode; any valid frame disarms that timer.
5. The new rate is **confirmed** by the first valid request that is neither `ECHO` nor `SET_BAUD`; the Next then
   saves it as `baud=` in `NXFT.CFG` (during the request window, before replying). Every session, and every
   NXFT start, begins at 115200: `esp_disconnect` returns the ESP to 115200.
6. Probe ladder (PC, after HELLO and before the app is told the Next is connected): the stored rate first (if ≤
   the cap), then upwards from the current rate until the first failure or the cap (setting *Max baud*); if
   the stored rate failed, the climb stops one rung below it.
   Ladder: 115200 → 230400 → 460800 → 921600 → 2000000. More than 3 retried requests in a 64-request window
   (> 5 %) while above 115200 → the PC steps down one rung (same sequence) before its next request.
7. A Next that answers `SET_BAUD` with an error (`Unsupported`) leaves the rate unchanged.

## 6. Errors (`ERROR` 0xFF payload: code u8, message str)

| Code | Name | Code | Name |
|---|---|---|---|
| 1 | NotFound | 7 | NotEmpty |
| 2 | Exists | 8 | Io |
| 3 | AccessDenied | 9 | Unsupported |
| 4 | DiskFull | 10 | BadFrame |
| 5 | BadPath | 11 | Busy |
| 6 | BadHandle | 12 | Cancelled |
