/*
 * NXFT - Spectrum Next side. Shared declarations.
 * Protocol: docs/protocol.md (source of truth). All multi-byte integers little-endian.
 *
 * Memory map (phase 5), CPU view:
 *   0x4000-0x41FF  CRC-16 tables (built by crc16_init)   ULA screen memory: the ULA display is off,
 *   0x4200-0x5306  tx_frame                                and slot 2 never changes, so this counts
 *   0x5310-0x57DF  ui.c buffers (U_* below)                as main RAM (t_put strings may live here)
 *   0x57E0-0x57F1  IDE_DOS_MAPPING buffer (P3_MAPBUF)
 *   0x5800-0x5AFF  temporary stack for M_P3DOS calls (TEMP_SP)
 *   0x5C00-        system variables (ROM IM1 handler: FRAMES)
 *   0x6000-0x7FFF  MMU slot 3: our "work page" (layout below). The pane store pages and page 11
 *                  (for drawing) swap in here and the work page is always mapped back.
 *   0x8000-        code, data, BSS, stack (0xFF58 down)
 * Page 11 (bank 5 upper half, normally BASIC's) holds the 80x32 tilemap at +0x0000 and the
 * 1-bit font at +0x1400; the tilemap hardware reads bank 5 directly. Its BASIC contents are saved
 * to an allocated page at start-up and restored on exit.
 */
#ifndef NXFT_H
#define NXFT_H

#include <stdint.h>

#define NXFT_APP_VERSION   "NXFT.NEX 0.9.8"
#define PROTO_VERSION      1
#define TCP_PORT_DEFAULT   2350
#define DISCOVERY_PORT     2351
#define MAX_PAYLOAD        4352
#define MAX_CHUNK          4096
#define SOF                0xA5

/* Message types (protocol sections 3/4) */
#define MT_HELLO     0x01
#define MT_PING      0x02
#define MT_DRIVES    0x03
#define MT_LIST      0x04
#define MT_STAT      0x05
#define MT_MKDIR     0x06
#define MT_DELETE    0x07
#define MT_RMDIR     0x08
#define MT_RENAME    0x09
#define MT_OPENREAD  0x0A
#define MT_READ      0x0B
#define MT_OPENWRITE 0x0C
#define MT_WRITE     0x0D
#define MT_CLOSE     0x0E
#define MT_CRC32     0x0F
#define MT_SETBAUD   0x10
#define MT_ECHO      0x11
#define MT_STATUS    0x12
#define MT_BYE       0x13
#define MT_STATS     0x14
#define MT_PC_DRIVES 0x40
#define MT_PC_LIST   0x41
#define MT_JOB       0x42
#define MT_CANCEL    0x43
#define MT_PC_MKDIR  0x44
#define MT_PC_DELETE 0x45
#define MT_PC_RENAME 0x46
#define MT_RESPONSE  0x80
#define MT_NAK       0xFE
#define MT_ERROR     0xFF

/* Error codes (protocol section 6) */
#define E_NOTFOUND     1
#define E_EXISTS       2
#define E_ACCESS       3
#define E_DISKFULL     4
#define E_BADPATH      5
#define E_BADHANDLE    6
#define E_NOTEMPTY     7
#define E_IO           8
#define E_UNSUPPORTED  9
#define E_BADFRAME     10
#define E_BUSY         11

/* HELLO caps byte (6f) and optional OPEN_WRITE flags */
#define CAPS_RESUME    0x01
#define OW_RESUMABLE   0x01           /* keep the partial file if the link drops */
#define OW_RESUME      0x02           /* open the existing file and continue at the offset */

#define SIDE_NEXT 0
#define SIDE_PC   1

/* ---- fixed addresses ---- */
#define TEMP_SP     0x5B00
#define WORK        0x6000
#define TX_FRAME    0x4200               /* 5 + MAX_PAYLOAD + 2 = 4359 bytes, to 0x5306 */
/* ui.c buffers moved out of BSS to give the stack room (0.7 had grown BSS to ~0xFBC7, leaving ~900 bytes).
 * Not zeroed by the CRT: main() clears U_START..U_END before anything else runs. */
#define U_START     0x5310
#define U_PANES     0x5310               /* struct pane[2] (<= 544) */
#define U_ENT       0x5530               /* struct ent (<= 272) */
#define U_EDIT      0x5640               /* 256 */
#define U_MSG       0x5740               /* 80 */
#define U_ASK       0x5790               /* 80 */
#define U_END       0x57E0
#define P3_MAPBUF   0x57E0               /* fs.c IDE_DOS_MAPPING description buffer (18, to 0x57F1) */
#define RX_FRAME    0x6000               /* 4 + MAX_PAYLOAD + 2 = 4358 bytes */
#define CRC32_TAB   0x6400               /* crc.asm: 1 KiB CRC-32 table inside RX_FRAME, only while a request runs */
#define W_HPATH     0x7110               /* 4 x 256: open handle paths */
#define W_PATH_A    0x7510
#define W_PATH_B    0x7610
#define W_LISTPATH  0x7710
#define W_PARENT    0x7810
#define W_DIRENT    0x7910               /* fs.c LIST cache dirent (288) */
#define W_UDIRENT   0x7A30               /* ui.c local listing dirent (288) */
#define W_IPD       0x7B50               /* esp.c +IPD buffer (300) */
#define W_LINE      0x7C80               /* esp.c AT response line (96) */
#define W_DPATH     0x7D00               /* local task path (256) */
#define W_EDIT      0x7E00               /* prompt line editor (256) */
#define W_FOCUS     0x7F00               /* name to put the cursor on after a reload (256) */

/* ---- timing: FRAMES system variable, incremented by the ROM IM1 handler (50/60 Hz) ---- */
#define FRAMES (*(volatile uint16_t *)23672)
#define FPS 50u

/* ---- nextreg access (ports 0x243B / 0x253B) ---- */
uint8_t reg_read(uint8_t reg);
void reg_write(uint8_t reg, uint8_t val);

/* ---- uart.asm ---- */
extern uint8_t uart_gap;                      /* inter-byte timeout for uart_read, in frames */
void uart_set_prescaler(uint16_t p) __z88dk_fastcall;
void uart_putc(uint8_t c) __z88dk_fastcall;
int16_t uart_getc(void);                     /* -1 if the RX FIFO is empty */
void uart_write(const void *p, uint16_t n);
uint16_t uart_read(void *p, uint16_t n);     /* returns bytes read; short on timeout */
void uart_flush(void);
void uart_set_frame(uint8_t f) __z88dk_fastcall; /* port 0x163B */
#define UART_FRAME_8N1   0x18
#define UART_FRAME_FLOW  0x20                    /* hardware flow control (RTS/CTS) */
#define UART_FRAME_RESET 0x80                    /* reset Tx/Rx, empty both FIFOs */
extern uint16_t uart_pace_n;                     /* TX pacing: bytes per block, 0 = off */
extern uint16_t uart_pace_loops;                 /* TX pacing: 26-T loops per gap */
extern uint8_t uart_tx_stuck;                    /* set when the TX FIFO never freed (flow control) */
extern uint8_t uart_err;                         /* OR of status bits 2/5/6 seen (overflow, framing) */
uint32_t uart_set_baud(uint32_t baud);       /* main.c: sets the prescaler, returns the rate actually produced */
uint32_t uart_baud_round(uint32_t baud);     /* the rate uart_set_baud(baud) would produce */

/* ---- crc.asm ---- */
void crc16_init(void);                        /* builds the table at 0x4000-0x41FF; call before crc16 */
uint16_t crc16(uint16_t crc, const void *p, uint16_t n);
void crc32_init(void);                        /* builds the table at CRC32_TAB; once per request, after parsing */
uint32_t crc32_update(uint32_t crc, const uint8_t *p, uint16_t n); /* no pre/post inversion */

/* ---- tile.c: 80x32 tilemap text screen ---- */
#define COLS 80
#define ROWS 32
/* colour pairs (paper/ink), see tile.c */
#define C_NORMAL   0
#define C_DIR      1
#define C_CURSOR   2
#define C_SEL      3
#define C_CURSEL   4
#define C_TITLE    5
#define C_KEYS     6
#define C_KEYHI    7
#define C_ERROR    8
#define C_CURIDLE  9
#define C_BAR      10
#define C_DIM      11
#define C_PROMPT   12
#define C_HEAD     13
#define G_VLINE    1                          /* custom glyphs */
#define G_BLOCK    2
#define G_SHADE    3
void t_init(void);
void t_exit(void);
void t_put(uint8_t row, uint8_t col, uint8_t colour, const char *s, uint8_t width);   /* pads with spaces */
void t_tail(uint8_t row, uint8_t col, uint8_t colour, const char *s, uint8_t width);  /* keeps the tail of long text */
void t_glyph(uint8_t row, uint8_t col, uint8_t colour, uint8_t tile);
char *fmt_u32(char *dst, uint32_t v);         /* returns end (NUL) */
char *fmt_ip(char *dst, const uint8_t *ip);
char *fmt_size(char *dst, uint32_t v);        /* "1234", "123K", "12M" */
char *str_cpy(char *dst, const char *src);    /* returns end (NUL) */

/* ---- messages (ui.c) ---- */
void scr_status(const char *s);               /* link state, title row */
void scr_event(const char *s);                /* last event, message row */
void scr_error(const char *s);                /* error, message row in red */

struct stats {
    uint32_t bytes_in;
    uint32_t bytes_out;
    uint16_t requests;
    uint16_t crc_errors;
    uint16_t retries;
    uint16_t mmu_fixes;
};
extern struct stats stats;
extern uint16_t rx_junk, rx_bad;              /* proto.c: stray bytes / bad frames since the last good frame */
/* Delay (ticks) before the next reply goes out; consumed by that send. Set by READ from its optional delay byte:
 * a safety knob for the ESP passthrough wedge seen in 0.9-0.9.2 (checkpoint 2b); 0 by default. */
extern uint32_t tx_delay;
#define READ_DELAY_MS_DEFAULT 0

/* ---- prof.c: request timing in raster-line ticks (STATS request) ---- */
struct prof {
    uint32_t requests;          /* frames received whole */
    uint32_t rx;                /* SOF seen -> frame complete */
    uint32_t gap;               /* reply sent -> next SOF (PC, Wi-Fi, ESP and our own loop) */
    uint32_t work;              /* frame complete -> reply starts (dispatch, incl. sd) */
    uint32_t sd;                /* esxDOS read/write calls for READ/WRITE */
    uint32_t tx;                /* reply written to the UART */
    uint32_t ui;                /* ui_poll/task_run while connected */
};
extern struct prof prof;
extern uint16_t prof_lpf;                     /* raster lines per frame (ticks per frame) */
uint32_t now_ticks(void);
uint32_t prof_add(uint32_t *acc, uint32_t since);   /* *acc += now - since; returns now */
void prof_init(void);                         /* interrupts on; ~3 frames */
void prof_reset(void);

/* ---- kbd.c ---- */
#define K_LEFT   0x80
#define K_DOWN   0x81
#define K_UP     0x82
#define K_RIGHT  0x83
#define K_HOME   0x84                         /* SS + left */
#define K_PGDN   0x85                         /* SS + down */
#define K_PGUP   0x86                         /* SS + up */
#define K_END    0x87                         /* SS + right */
#define K_EDIT   0x88
#define K_BREAK  0x89
#define K_DELETE 0x8A
#define K_ENTER  13
uint8_t key_break(void);                      /* CAPS SHIFT + SPACE held */
uint8_t kbd_get(void);                        /* key code with auto-repeat, 0 if none */
void kbd_buffer(void);                        /* call from blocking waits: queues key events */

/* ---- mem.c: 8K pages, work page in slot 3, pane store ---- */
#define MAX_ENTRIES 1024
struct ent {
    uint8_t attr;
    uint8_t sel;
    uint32_t size;
    uint8_t nlen;
    char name[256];
};
extern uint8_t work_page;
#define MAP_WORK() reg_write(0x53, work_page)
uint8_t mem_init(void);                       /* 0 if pages cannot be allocated */
void mem_exit(void);
void st_clear(uint8_t pane);
uint16_t st_count(uint8_t pane);
uint8_t st_add(uint8_t pane, uint8_t attr, uint32_t size, const char *name, uint8_t sorted);   /* 0 = full */
void st_get(uint8_t pane, uint16_t i, struct ent *e);
uint8_t st_sel(uint8_t pane, uint16_t i);
void st_set_sel(uint8_t pane, uint16_t i, uint8_t on);
uint16_t st_find(uint8_t pane, const char *name);   /* index, or 0xFFFF */
uint16_t bank_alloc(void);                    /* page in L, 0x00FF-style failure: returns 0xFFFF */
void bank_free(uint8_t page) __z88dk_fastcall;

/* ---- esp.c ---- */
extern char esp_version[33];
extern uint8_t esp_ip[4];
uint8_t esp_init(void);                       /* 1 = ESP answers AT */
uint8_t esp_discover(uint8_t *pc_ip, uint16_t *pc_port, char *host);
uint8_t esp_connect(const uint8_t *ip, uint16_t port);   /* TCP + transparent mode */
uint8_t esp_disconnect(void);                 /* leave transparent mode, close, back to 115200; 0 = ESP not answering */
uint8_t esp_alive(void);                      /* answers AT at the current rate */
extern uint32_t link_baud;                    /* nominal (ladder) rate in use, 115200 at the start of every session */
uint8_t esp_baud_valid(uint32_t baud);        /* a ladder rate */
uint8_t esp_set_baud(uint32_t baud);          /* leaves/re-enters transparent mode; 0 = ESP lost (link must be dropped) */

/* ---- cfg.c ---- */
extern char cfg_drives[17];                   /* "drives=" letters, empty = all mapped C..P except M */
extern uint32_t cfg_baud;                     /* "baud=": last confirmed link rate, 0 = none */
extern uint16_t cfg_pace_n, cfg_pace_us;       /* "txpace=<bytes>,<us>": paced TX, 0 = off */
extern uint8_t cfg_flow;                       /* "flow=0..3": ESP flow control above 115200, 0 = off */
extern uint8_t cfg_sleep;                      /* "sleep=0..2": AT+SLEEP before each connect, CFG_UNSET = leave */
#define CFG_UNSET 0xFF
void cfg_apply(void);                          /* pacing into the UART driver; shows "Options: ..." */
void cfg_read(void);
uint8_t cfg_load(uint8_t *ip, uint16_t *port);
void cfg_save(const uint8_t *ip, uint16_t port);
uint8_t parse_ip(const char *s, uint8_t *ip);

/* ---- proto.c ---- */
#define RX_NONE 0
#define RX_OK   1
#define RX_BAD  2
#define rx_frame ((uint8_t *)RX_FRAME) /* type, seq, len lo, len hi, payload..., crc lo, crc hi */
#define tx_frame ((uint8_t *)TX_FRAME) /* SOF, type, seq, len lo, len hi, payload..., crc */
#define RX_TYPE    (rx_frame[0])
#define RX_SEQ     (rx_frame[1])
#define RX_LEN     (*(uint16_t *)&rx_frame[2])
#define RX_PAYLOAD (&rx_frame[4])
#define TX_PAYLOAD (&tx_frame[5])
uint8_t proto_poll(void);
void proto_send(uint8_t type, uint8_t seq, uint16_t len);   /* payload already in TX_PAYLOAD */
void proto_resend(void);
void proto_send_nak(void);
void proto_exclude(uint32_t from, uint32_t to);   /* time spent outside the request's work (request-window UI) */

/* ---- rpc.c ---- */
#define RPC_CONTINUE   0
#define RPC_BYE        1
#define RPC_REDISPATCH 2                      /* rx_frame holds a new request: dispatch it again */
#define RPC_SETBAUD    3                      /* reply sent; switch the UART to rpc_baud */
extern uint32_t rpc_baud;
extern uint8_t rpc_baud_failed;               /* the last switch failed: answer the next ECHO with ERROR Io */
uint8_t rpc_transferring(void);               /* a file handle is open (a transfer is in progress) */
uint8_t rpc_writing(void);                    /* a write handle is open (PC->Next transfer in progress) */
void rpc_reset(void);                         /* close handles, abort writes */
uint8_t rpc_dispatch(void);                   /* handle rx_frame, send reply */

/* ---- upcall.c (Next -> PC, sent as the reply to PING) ---- */
typedef uint16_t (*up_build_fn)(uint8_t *out);                 /* writes the payload, returns its length */
typedef void (*up_done_fn)(uint8_t ok, const uint8_t *p, uint16_t len);   /* ok = 0: p is an ERROR payload or 0 */
void up_request(uint8_t type, up_build_fn build, up_done_fn done, uint8_t timeout_s, uint8_t once);
uint8_t up_pending(void);
void up_cancel(void);                         /* link lost: done(0) */
uint16_t up_send(uint8_t seq);                /* rpc.c PING: payload into TX_PAYLOAD, returns len; type via up_type() */
uint8_t up_type(void);
uint8_t up_wait(uint8_t seq);                 /* RPC_CONTINUE or RPC_REDISPATCH */

/* ---- fs.c (payload encoders return 0 or a protocol error code) ---- */
uint8_t fs_error(void);                       /* errno -> protocol error code */
uint16_t fs_drives(uint8_t *out);             /* returns payload length */
uint8_t fs_drive_count(void);
uint8_t fs_drive_letter(uint8_t i);
uint8_t fs_list(const char *path, uint16_t offset, uint8_t *out, uint16_t *len);
uint8_t fs_stat(const char *path, uint8_t *out, uint16_t *len);
void fs_list_reset(void);
void fs_scan_drives(void);                    /* start-up: existence + free space, cached */
uint8_t fs_drive_ok(uint8_t letter) __z88dk_fastcall;   /* NextZXOS has the letter mapped (safe to open) */
uint16_t p3_set_message(uint16_t alert) __z88dk_fastcall;   /* 0 = no ALERT prompts; returns old */
const char *err_text(uint8_t code);

/* ---- ui.c ---- */
extern uint8_t link_up;                       /* a frame has been received on the current connection */
void ui_init(void);
uint8_t ui_poll(void);                        /* keys + redraw; 1 = user confirmed quit */
void ui_connected(void);
void ui_disconnected(void);
void ui_job_status(uint16_t id, uint16_t fdone, uint16_t ftotal, uint32_t bdone, uint32_t btotal, const char *name, uint8_t state);
void ui_stats(void);                          /* title counters, throttled by caller */
uint8_t ui_want_ip(uint8_t *ip);              /* 1 once after the user entered a PC IP with P */
void task_run(uint8_t frames);                /* runs local SD work for up to n frames */
uint8_t task_busy(void);
void ui_link_text(const char *s);             /* "Connected", "Looking for the PC..." */
void ui_pc_text(const char *s);               /* PC address/host */

#endif
