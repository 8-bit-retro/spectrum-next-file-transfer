/*
 * NXFT.NEX - Spectrum Next side of NXFT: dual-pane browser + RPC executor for the PC app.
 *
 * Runs at 28 MHz (nextreg 0x07 saved and restored on every exit path). Interrupts stay enabled
 * with the ROM IM1 handler, which keeps FRAMES (timeouts) up to date; IY is reserved by the
 * compiler (-clib=sdcc_iy on +zxn) so the handler is safe.
 *
 * The link is a state machine so the UI stays usable while there is no PC: each step that talks to
 * the ESP blocks for at most a few seconds, and every retry cycle starts with UDP discovery again
 * (the PC app may have been restarted on another address).
 */
#include <string.h>
#include "nxft.h"

__sfr __banked __at 0x243B NR_SELECT;
__sfr __banked __at 0x253B NR_DATA;
__sfr __banked __at 0x133B UART_STAT;

#define S_ESP      0
#define S_DISCOVER 1
#define S_CONNECT  2
#define S_SERVE    3
#define S_WAIT     4

/* UART clock per video timing (nextreg 0x11 bits 2:0). */
static const uint32_t video_clock[8] = {
    28000000UL, 28571429UL, 29464286UL, 30000000UL, 31000000UL, 32000000UL, 33000000UL, 27000000UL
};

static uint8_t pc_ip[4];
static uint16_t pc_port;
static char pc_host[25];

static uint8_t state, next_state;
static uint16_t wait_from, wait_len, last_rx;

/* Baud change (protocol section 5). A new rate is on trial until the PC proves it: any valid frame stops the
 * revert timer; the first request that is not ECHO / SET_BAUD confirms it and saves it as baud= in NXFT.CFG. */
#define REVERT_FRAMES (6 * FPS)
static uint32_t prev_baud;
static uint16_t revert_from;
static uint8_t revert_armed, baud_unconfirmed;

/* Render budget: after a reply that is followed by a possibly large request (4 KB at up to 2 Mbaud into a 512-byte
 * FIFO), nothing is drawn until the next SOF, or 1 s. In the request window ui_poll runs at most every 1/4 s, or
 * 1/2 s while a file is open. */
static uint8_t hot, quit_req;
static uint16_t hot_from, ui_last;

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

/* Prescaler for the nearest rate (rounded, not truncated). */
static uint16_t prescaler_for(uint32_t baud)
{
    return (uint16_t)((video_clock[reg_read(0x11) & 7] + baud / 2) / baud);
}

uint32_t uart_baud_round(uint32_t baud)
{
    return video_clock[reg_read(0x11) & 7] / prescaler_for(baud);
}

uint32_t uart_set_baud(uint32_t baud)
{
    uint16_t p = prescaler_for(baud);
    uart_set_prescaler(p);
    return video_clock[reg_read(0x11) & 7] / p;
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
    ui_pc_text(buf);
}

static void wait_then(uint16_t frames, uint8_t then)
{
    state = S_WAIT;
    wait_from = FRAMES;
    wait_len = frames;
    next_state = then;
}

/* Shows a link state now: the next step may block for seconds. */
static void link_text(const char *s)
{
    ui_link_text(s);
    ui_poll();
}

/* 1 = the ESP answered afterwards; 0 = it did not (still transparent, or at another rate): restart it via S_ESP. */
static uint8_t drop_link(void)
{
    uint8_t ok;

    revert_armed = baud_unconfirmed = hot = 0;
    ok = esp_disconnect();
    rpc_reset();
    if (link_up)
        ui_disconnected();
    link_text("Disconnected");
    return ok;
}

static void show_baud(const char *prefix)
{
    char buf[40];
    char *p = str_cpy(buf, prefix);
    fmt_u32(p, link_baud);
    scr_event(buf);
}

/* Switches the UART after the PC's SET_BAUD was answered. 0 = the ESP is lost and the link must be dropped. */
static uint8_t change_baud(uint32_t baud)
{
    prev_baud = link_baud;
    if (!esp_set_baud(baud))
        return 0;
    if (baud == prev_baud) {
        scr_event("Link speed unchanged");
    } else if (link_baud == baud) {
        revert_armed = baud_unconfirmed = 1;
        revert_from = FRAMES;
        show_baud("Link speed trial: ");
    } else {
        rpc_baud_failed = 1;          /* still at prev_baud: the PC's ECHO probe gets ERROR Io */
        scr_event("Link speed change failed");
    }
    last_rx = FRAMES;
    return 1;
}

/* One pass of the connected loop. 1 = link lost. */
static uint8_t serve_step(void)
{
    uint8_t r = proto_poll(), type;
    uint32_t t0;

    if (r != RX_NONE)
        hot = 0;                      /* the awaited frame has started: rendering is safe again afterwards */
    if (r == RX_OK) {
        last_rx = FRAMES;
        uart_err = uart_tx_stuck = 0;
        revert_armed = 0;             /* any valid frame: the PC can hear us at this rate */
        if (!link_up)
            ui_connected();
        type = RX_TYPE;
        if (baud_unconfirmed && type != MT_ECHO && type != MT_SETBAUD) {
            baud_unconfirmed = 0;
            cfg_baud = link_baud;
            cfg_save(pc_ip, pc_port); /* in the request window: the PC is waiting for our reply */
            show_baud("Link speed ");
        }
        /* Request window: the PC waits for our reply, so SD work cannot overrun the UART FIFO. */
        task_run(FPS * 2 / 5);
        /* During a transfer render at most twice a second: every render delays the reply. */
        if ((uint16_t)(FRAMES - ui_last) >= (rpc_transferring() ? FPS / 2 : FPS / 4)) {
            t0 = now_ticks();
            quit_req |= ui_poll();
            proto_exclude(t0, prof_add(&prof.ui, t0));   /* count it as ui only, not as the request's work */
            ui_last = FRAMES;
        }
        do {
            r = rpc_dispatch();
            last_rx = FRAMES;
        } while (r == RPC_REDISPATCH);
        if (r == RPC_SETBAUD && !change_baud(rpc_baud))
            return 1;
        /* A 4 KB frame may follow (ECHO, SET_BAUD, WRITE): no rendering until the next SOF or 1 s. Not for READ:
         * rendering between READs overlaps the PC's turnaround, and without that pause the ESP's passthrough
         * wedged after ~600 KB (checkpoint 2b, 0.9-0.9.2). */
        if (type == MT_ECHO || type == MT_SETBAUD || rpc_writing()) {
            hot = 1;
            hot_from = FRAMES;
        }
        return r == RPC_BYE;
    }
    if (r == RX_BAD) {
        ++stats.crc_errors;
        proto_send_nak();
    } else if (revert_armed && (uint16_t)(FRAMES - revert_from) > REVERT_FRAMES) {
        /* The PC never spoke at the new rate: go back. */
        revert_armed = baud_unconfirmed = 0;
        if (!esp_set_baud(prev_baud))
            return 1;
        scr_event("Link speed reverted");
        last_rx = FRAMES;
    } else if ((uint16_t)(FRAMES - last_rx) > 10 * FPS) {
        /* Diagnostics: stray bytes and bad frames since the last good one tell silence from a rate mismatch. */
        char msg[80], *p = str_cpy(msg, "Link lost: 10 s silent, junk ");
        p = fmt_u32(p, rx_junk);
        p = str_cpy(p, " bad ");
        p = fmt_u32(p, rx_bad);
        p = str_cpy(p, " uart ");
        p = fmt_u32(p, UART_STAT);
        p = str_cpy(p, " err ");
        p = fmt_u32(p, uart_err);
        if (uart_tx_stuck)
            str_cpy(p, " stuck");
        scr_event(msg);
        return 1;
    }
    return 0;
}

static void run(void)
{
    uint16_t shown = FRAMES;
    uint32_t t0;
    uint8_t ip[4];

    state = S_ESP;
    for (;;) {
        if (hot && (uint16_t)(FRAMES - hot_from) >= FPS)
            hot = 0;
        if (state != S_SERVE)
            hot = 0;
        if (quit_req)
            break;
        if (!hot) {
            t0 = now_ticks();
            if (ui_poll())
                break;
            if (state == S_SERVE)
                prof_add(&prof.ui, t0);
        }

        if (ui_want_ip(ip)) {
            if (state == S_SERVE)
                drop_link();
            memcpy(pc_ip, ip, 4);
            pc_port = TCP_PORT_DEFAULT;
            pc_host[0] = 0;
            cfg_save(pc_ip, pc_port);
            show_pc();
            state = S_CONNECT;
        }

        switch (state) {
        case S_ESP:
            link_text("Starting ESP...");
            if (esp_init()) {
                state = S_DISCOVER;
            } else {
                ui_link_text("ESP not responding - retrying");
                wait_then(3 * FPS, S_ESP);
            }
            break;

        case S_DISCOVER:
            link_text("Looking for the PC...");
            pc_host[0] = 0;
            if (esp_discover(pc_ip, &pc_port, pc_host)) {
                cfg_save(pc_ip, pc_port);
                show_pc();
                state = S_CONNECT;
            } else if (cfg_load(pc_ip, &pc_port)) {
                show_pc();
                state = S_CONNECT;
            } else {
                ui_link_text("No PC found (P = enter its IP)");
                wait_then(5 * FPS, S_DISCOVER);
            }
            break;

        case S_CONNECT:
            link_text("Connecting...");
            if (esp_connect(pc_ip, pc_port)) {
                link_text("Waiting for the PC app...");
                last_rx = FRAMES;
                state = S_SERVE;
            } else {
                ui_link_text("PC app not answering (P = IP)");
                wait_then(2 * FPS, esp_alive() ? S_DISCOVER : S_ESP);
            }
            break;

        case S_SERVE:
            if (serve_step())
                wait_then(FPS, drop_link() ? S_DISCOVER : S_ESP);
            break;

        case S_WAIT:
            if ((uint16_t)(FRAMES - wait_from) >= wait_len)
                state = next_state;
            break;
        }

        if (state != S_SERVE)
            task_run(FPS / 10);
        if (!hot && (uint16_t)(FRAMES - shown) >= FPS / 4) {
            t0 = now_ticks();
            ui_stats();
            if (state == S_SERVE)
                prof_add(&prof.ui, t0);
            shown = FRAMES;
        }
    }
    if (state == S_SERVE)
        esp_disconnect();
}

static void fatal(const char *s)
{
    t_put(ROWS / 2, 0, C_ERROR, s, COLS);
    t_put(ROWS / 2 + 1, 0, C_NORMAL, " Press BREAK (CAPS SHIFT + SPACE) to quit", COLS);
    while (!key_break()) {
    }
}

/* No pages, so no tilemap (it would overwrite BASIC): red border until BREAK. */
static void fatal_border(void)
{
    __asm
        ld a,2
        out (0xFE),a
    __endasm;
    while (!key_break()) {
    }
    __asm
        xor a
        out (0xFE),a
    __endasm;
}

int main(void)
{
    uint8_t saved_turbo = reg_read(0x07) & 3;
    uint16_t old_alert;

    memset((void *)U_START, 0, U_END - U_START);
    reg_write(0x07, 3);   /* 28 MHz */
    __asm
        ei
    __endasm;

    if (!mem_init()) {
        mem_exit();
        fatal_border();
        reg_write(0x07, saved_turbo);
        return 1;
    }
    t_init();
    prof_init();
    crc16_init();
    if (crc16(0xFFFF, "123456789", 9) != 0x29B1) {
        fatal(" CRC-16 self-test failed");
    } else {
        old_alert = p3_set_message(0);   /* failing disk calls must return, not prompt */
        rpc_reset();
        cfg_read();
        t_put(ROWS / 2, 0, C_NORMAL, " " NXFT_APP_VERSION " - reading drives...", COLS);
        fs_scan_drives();
        ui_init();
        cfg_apply();
        run();
        rpc_reset();
        if (old_alert)
            p3_set_message(old_alert);
    }

    mem_exit();     /* copies page 11 back through tx_frame (ULA memory), so ... */
    t_exit();       /* ... the ULA screen is cleared after it */
    reg_write(0x07, saved_turbo);
    return 0;
}
