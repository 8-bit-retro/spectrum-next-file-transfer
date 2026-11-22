/*
 * NXFT - Spectrum Next side. Shared declarations.
 * Protocol: docs/protocol.md (source of truth). All multi-byte integers little-endian.
 */
#ifndef NXFT_H
#define NXFT_H

#include <stdint.h>

#define NXFT_APP_VERSION   "NXFT.NEX 0.4"
#define PROTO_VERSION      1
#define TCP_PORT_DEFAULT   2350
#define DISCOVERY_PORT     2351
#define MAX_PAYLOAD        4352
#define MAX_CHUNK          4096
#define SOF                0xA5

/* Message types (protocol section 3/4) */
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
void uart_set_baud(uint32_t baud);           /* main.c: prescaler from the video timing */

/* ---- crc.asm / crc32 in rpc.c ---- */
uint16_t crc16(uint16_t crc, const void *p, uint16_t n);
uint32_t crc32_update(uint32_t crc, const uint8_t *p, uint16_t n);

/* ---- screen.c ---- */
void scr_init(void);
void scr_line(uint8_t row, const char *s);    /* print, clear rest of row */
void scr_status(const char *s);               /* state line */
void scr_event(const char *s);                /* last event line */
void scr_error(const char *s);                /* last error line */
void scr_stats(void);                         /* counters, throttled by caller */
char *fmt_u32(char *dst, uint32_t v);         /* returns end (NUL) */
char *fmt_ip(char *dst, const uint8_t *ip);
char *str_cpy(char *dst, const char *src);    /* returns end (NUL) */

struct stats {
    uint32_t bytes_in;
    uint32_t bytes_out;
    uint16_t requests;
    uint16_t crc_errors;
    uint16_t retries;
};
extern struct stats stats;

/* ---- input ---- */
uint8_t key_break(void);                      /* CAPS SHIFT + SPACE held */
uint8_t key_get(void);                        /* ROM LAST_K, 0 if no new key */

/* ---- esp.c ---- */
extern char esp_version[33];
extern uint8_t esp_ip[4];
uint8_t esp_init(void);                       /* 1 = ESP answers AT */
uint8_t esp_discover(uint8_t *pc_ip, uint16_t *pc_port, char *host);
uint8_t esp_connect(const uint8_t *ip, uint16_t port);   /* TCP + transparent mode */
void esp_disconnect(void);                    /* leave transparent mode, close */

/* ---- cfg.c ---- */
extern char cfg_drives[17];                   /* "drives=" letters, empty = probe C..P */
void cfg_read(void);
uint8_t cfg_load(uint8_t *ip, uint16_t *port);
void cfg_save(const uint8_t *ip, uint16_t port);
uint8_t parse_ip(const char *s, uint8_t *ip);

/* ---- proto.c ---- */
#define RX_NONE 0
#define RX_OK   1
#define RX_BAD  2
extern uint8_t rx_frame[];   /* type, seq, len lo, len hi, payload..., crc lo, crc hi */
extern uint8_t tx_frame[];   /* SOF, type, seq, len lo, len hi, payload..., crc */
#define RX_TYPE    (rx_frame[0])
#define RX_SEQ     (rx_frame[1])
#define RX_LEN     (*(uint16_t *)&rx_frame[2])
#define RX_PAYLOAD (&rx_frame[4])
#define TX_PAYLOAD (&tx_frame[5])
uint8_t proto_poll(void);
void proto_send(uint8_t type, uint8_t seq, uint16_t len);   /* payload already in TX_PAYLOAD */
void proto_resend(void);
void proto_send_nak(void);

/* ---- rpc.c ---- */
#define RPC_CONTINUE 0
#define RPC_BYE      1
void rpc_reset(void);                         /* close handles, abort writes */
uint8_t rpc_dispatch(void);                   /* handle rx_frame, send reply */

/* ---- fs.c (payload encoders return 0 or a protocol error code) ---- */
uint8_t fs_error(void);                       /* errno -> protocol error code */
uint16_t fs_drives(uint8_t *out);             /* returns payload length */
uint8_t fs_list(const char *path, uint16_t offset, uint8_t *out, uint16_t *len);
uint8_t fs_stat(const char *path, uint8_t *out, uint16_t *len);
void fs_list_reset(void);
void fs_scan_drives(void);                    /* start-up: existence + free space, cached */
uint16_t p3_set_message(uint16_t alert) __z88dk_fastcall;   /* 0 = no ALERT prompts; returns old */

#endif
