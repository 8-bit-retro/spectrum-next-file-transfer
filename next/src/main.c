/*
 * NXFT.NEX - Spectrum Next side of NXFT (phase 4: RPC executor with a status screen).
 *
 * Runs at 28 MHz (nextreg 0x07 saved and restored on every exit path). Interrupts stay enabled
 * with the ROM IM1 handler, which keeps FRAMES (timeouts) and LAST_K (keyboard) up to date;
 * IY is reserved by the compiler (-clib=sdcc_iy on +zxn) so the handler is safe.
 */
#include <string.h>
#include "nxft.h"

__sfr __banked __at 0x243B NR_SELECT;
__sfr __banked __at 0x253B NR_DATA;

#define QUIT 1
#define LOST 0

/* UART clock per video timing (nextreg 0x11 bits 2:0). */
static const uint32_t video_clock[8] = {
    28000000UL, 28571429UL, 29464286UL, 30000000UL, 31000000UL, 32000000UL, 33000000UL, 27000000UL
};

static uint8_t pc_ip[4];
static uint16_t pc_port;
static char pc_host[25];

uint8_t reg_read(uint8_t reg)
{
    NR_SELECT = reg;
    return NR_DATA;
}

void reg_write(uint8_t reg, uint8_t val)
{
    NR_SELECT = reg;
    NR_DATA = val;
}

void uart_set_baud(uint32_t baud)
{
    uart_set_prescaler((uint16_t)(video_clock[reg_read(0x11) & 7] / baud));
}

/* Waits n frames; 1 if BREAK was pressed. */
static uint8_t wait_or_break(uint16_t n)
{
    uint16_t start = FRAMES;
    while ((uint16_t)(FRAMES - start) < n)
        if (key_break())
            return 1;
    return 0;
}

static void show_info(void)
{
    char buf[40];
    char *p;
    uint8_t v = reg_read(0x01), sub = reg_read(0x0E);

    p = str_cpy(buf, "Core ");
    p = fmt_u32(p, v >> 4);
    *p++ = '.';
    p = fmt_u32(p, v & 15);
    *p++ = '.';
    p = fmt_u32(p, sub);
    p = str_cpy(p, "  Timing ");
    fmt_u32(p, reg_read(0x11) & 7);
    scr_line(2, buf);

    p = str_cpy(buf, "ESP ");
    str_cpy(p, esp_version[0] ? esp_version : "?");
    scr_line(3, buf);

    p = str_cpy(buf, "Next IP ");
    fmt_ip(p, esp_ip);
    scr_line(4, buf);
}

static void show_pc(void)
{
    char buf[48];
    char *p = str_cpy(buf, "PC ");
    p = fmt_ip(p, pc_ip);
    *p++ = ':';
    p = fmt_u32(p, pc_port);
    if (pc_host[0]) {
        *p++ = ' ';
        str_cpy(p, pc_host);
    }
    scr_line(5, buf);
}

/* Manual entry of the PC's IPv4 address. 0 if BREAK. */
static uint8_t prompt_ip(void)
{
    char buf[24];
    char entry[16];
    uint8_t n = 0, k;

    entry[0] = 0;
    for (;;) {
        str_cpy(str_cpy(buf, "PC IP? "), entry);
        scr_status(buf);
        k = 0;
        while (!k) {
            if (key_break())
                return 0;
            k = key_get();
        }
        if (k == 13) {
            if (parse_ip(entry, pc_ip)) {
                pc_port = TCP_PORT_DEFAULT;
                pc_host[0] = 0;
                return 1;
            }
            scr_error("Not an IPv4 address");
        } else if (k == 12) {           /* DELETE */
            if (n)
                entry[--n] = 0;
        } else if (((k >= '0' && k <= '9') || k == '.') && n < 15) {
            entry[n++] = (char)k;
            entry[n] = 0;
        }
    }
}

static uint8_t serve(void)
{
    uint16_t last = FRAMES, shown = FRAMES;
    uint8_t r, first = 1;

    for (;;) {
        if (key_break())
            return QUIT;
        r = proto_poll();
        if (r == RX_OK) {
            last = FRAMES;
            if (first) {
                scr_status("Connected");
                first = 0;
            }
            if (rpc_dispatch() == RPC_BYE)
                return LOST;
        } else if (r == RX_BAD) {
            ++stats.crc_errors;
            proto_send_nak();
        } else if ((uint16_t)(FRAMES - last) > 10 * FPS) {
            scr_error("Link lost: no request for 10 s");
            return LOST;
        }
        if ((uint16_t)(FRAMES - shown) >= FPS / 4) {
            scr_stats();
            shown = FRAMES;
        }
    }
}

static void run(void)
{
    uint8_t ask = 0, fails = 0;

    for (;;) {
        scr_status("Starting ESP...");
        if (!esp_init()) {
            scr_error("ESP not responding");
            if (wait_or_break(3 * FPS))
                return;
            continue;
        }
        show_info();

        pc_host[0] = 0;
        if (ask) {
            if (!prompt_ip())
                return;
            cfg_save(pc_ip, pc_port);
        } else {
            scr_status("Looking for the PC (UDP 2351)...");
            if (esp_discover(pc_ip, &pc_port, pc_host)) {
                cfg_save(pc_ip, pc_port);
            } else if (!cfg_load(pc_ip, &pc_port)) {
                scr_error("No reply; no C:/SYS/NXFT.CFG");
                if (!prompt_ip())
                    return;
                cfg_save(pc_ip, pc_port);
            }
        }
        show_pc();
        ask = 0;

        scr_status("Connecting...");
        if (!esp_connect(pc_ip, pc_port)) {
            scr_error("TCP connect failed - PC app on?");
            if (++fails >= 3) {
                ask = 1;   /* offer manual entry after repeated failures */
                fails = 0;
            }
            if (wait_or_break(2 * FPS))
                return;
            continue;
        }
        fails = 0;
        scr_status("Waiting for the PC app...");
        scr_error("");
        {
            uint8_t r = serve();
            esp_disconnect();
            rpc_reset();
            if (r == QUIT)
                return;
        }
        scr_status("Disconnected - retrying");
        if (wait_or_break(FPS))
            return;
    }
}

int main(void)
{
    uint8_t saved_turbo = reg_read(0x07) & 3;
    uint16_t old_alert = 0;

    reg_write(0x07, 3);   /* 28 MHz */
    __asm
        ei
    __endasm;

    scr_init();
    if (crc16(0xFFFF, "123456789", 9) != 0x29B1) {
        scr_error("CRC-16 self-test failed");
        while (!key_break()) {
        }
    } else {
        old_alert = p3_set_message(0);   /* failing disk calls must return, not prompt */
        cfg_read();
        scr_status("Reading drives...");
        fs_scan_drives();
        run();
        if (old_alert)
            p3_set_message(old_alert);
    }

    scr_status("Bye");
    reg_write(0x07, saved_turbo);
    return 0;
}
