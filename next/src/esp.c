/*
 * NXFT - ESP8266 AT command layer: probe, discovery (UDP), TCP connect, transparent mode.
 * Protocol sections 1.1, 1.2 and 5. Every session starts at 115200; esp_set_baud() changes the rate on request
 * and esp_disconnect() always puts the ESP back to 115200.
 */
#include <string.h>
#include "nxft.h"

#define R_TIMEOUT 0
#define R_OK      1
#define R_ERROR   2
#define R_PROMPT  3

char esp_version[33];
uint8_t esp_ip[4];
uint32_t link_baud = 115200;           /* nominal (ladder) rate the PC knows */
static uint32_t esp_baud = 115200;     /* rate the UART actually runs at (clk / prescaler) */

static char __at(W_LINE) line[96];
static uint8_t __at(W_IPD) ipd_buf[300];
static uint16_t ipd_len;

static const char *cap_prefix;   /* capture the first line starting with this ("" = any non-echo line) */
static char *cap_dst;
static uint8_t cap_max;
static const char *cap_skip;     /* the command echo, never captured */

static void wait_frames(uint16_t n)
{
    uint16_t start = FRAMES;
    while ((uint16_t)(FRAMES - start) < n)
        kbd_buffer();
}

static int16_t getc_timeout(uint16_t start, uint16_t timeout)
{
    int16_t c;
    while ((c = uart_getc()) < 0) {
        if ((uint16_t)(FRAMES - start) > timeout)
            return -1;
        kbd_buffer();
    }
    return c;
}

/* "+IPD,<n>:" has been read; the payload follows as raw bytes. */
static void read_ipd(void)
{
    uint16_t start = FRAMES, n = 0, take;
    int16_t c;
    static uint8_t junk[16];

    while ((c = getc_timeout(start, 25)) >= '0' && c <= '9')
        n = n * 10 + (uint16_t)(c - '0');
    if (c != ':')
        return;
    take = n > sizeof ipd_buf ? sizeof ipd_buf : n;
    uart_gap = 25;
    ipd_len = uart_read(ipd_buf, take);
    for (n -= take; n; n -= take) {
        take = n > sizeof junk ? sizeof junk : n;
        if (uart_read(junk, take) != take)
            break;
    }
}

/* Reads one non-empty line (CR stripped). A '>' at the start of a line is returned as ">" at once. */
static uint8_t read_line(uint16_t timeout)
{
    uint16_t start = FRAMES;
    uint8_t n = 0;
    int16_t c;

    for (;;) {
        c = getc_timeout(start, timeout);
        if (c < 0) {
            line[n] = 0;
            return 0;
        }
        if (c == '\r')
            continue;
        if (c == '\n') {
            if (n == 0)
                continue;
            line[n] = 0;
            return 1;
        }
        if (n == 0 && c == '>') {
            line[0] = '>';
            line[1] = 0;
            return 1;
        }
        if (n < sizeof line - 1)
            line[n++] = (char)c;
        if (n == 5 && memcmp(line, "+IPD,", 5) == 0) {
            read_ipd();
            n = 0;
        }
    }
}

static uint8_t esp_wait(uint8_t want_prompt, uint16_t timeout)
{
    uint8_t n;
    while (read_line(timeout)) {
        if (strcmp(line, "OK") == 0 || strcmp(line, "SEND OK") == 0 || strcmp(line, "ALREADY CONNECTED") == 0) {
            if (!want_prompt)
                return R_OK;
            continue;
        }
        if (line[0] == '>' && line[1] == 0) {
            if (want_prompt)
                return R_PROMPT;
            continue;
        }
        if (strcmp(line, "ERROR") == 0 || strcmp(line, "FAIL") == 0 || strcmp(line, "SEND FAIL") == 0)
            return R_ERROR;
        if (cap_dst && (!cap_skip || strcmp(line, cap_skip) != 0)
            && strncmp(line, cap_prefix, strlen(cap_prefix)) == 0) {
            n = (uint8_t)strlen(line);
            if (n > cap_max)
                n = cap_max;
            memcpy(cap_dst, line, n);
            cap_dst[n] = 0;
            cap_dst = 0;   /* first match only */
        }
    }
    return R_TIMEOUT;
}

static void send_str(const char *s)
{
    uart_write(s, (uint16_t)strlen(s));
}

static uint8_t esp_cmd_ex(const char *cmd, uint16_t timeout, uint8_t want_prompt)
{
    uart_flush();
    send_str(cmd);
    send_str("\r\n");
    return esp_wait(want_prompt, timeout);
}

static uint8_t esp_cmd(const char *cmd, uint16_t timeout)
{
    return esp_cmd_ex(cmd, timeout, 0);
}

static void capture(const char *prefix, char *dst, uint8_t max, const char *skip)
{
    cap_prefix = prefix;
    cap_dst = dst;
    cap_max = max;
    cap_skip = skip;
    *dst = 0;
}

static void leave_transparent(void)
{
    wait_frames(FPS + 5);   /* >= 1 s of silence */
    send_str("+++");
    wait_frames(FPS + 5);
    uart_flush();
}

static uint8_t probe(void)
{
    uint8_t i;
    for (i = 0; i < 3; ++i)
        if (esp_cmd("AT", FPS / 2) == R_OK)
            return 1;
    return 0;
}

/* Flow control (NXFT.CFG flow=) is only used above 115200, so start-up and recovery never depend on it. */
static uint8_t flow_for(uint32_t rate)
{
    return rate > 120000UL ? cfg_flow : 0;
}

static char *at_uart(char *cmd, uint32_t rate)
{
    char *p = str_cpy(cmd, "AT+UART_CUR=");
    p = fmt_u32(p, rate);
    p = str_cpy(p, ",8,1,0,");
    *p++ = (char)('0' + flow_for(rate));
    *p = 0;
    return p;
}

/* Sets the Next's prescaler and its RTS/CTS to match what the ESP was told for this rate. */
static uint32_t set_rate(uint32_t baud)
{
    uart_set_frame(flow_for(uart_baud_round(baud)) ? UART_FRAME_8N1 | UART_FRAME_FLOW : UART_FRAME_8N1);
    return uart_set_baud(baud);
}

/* NXFT.CFG sleep=: Wi-Fi sleep mode. Sent in command mode on every connect and baud switch, so a changed
   option takes effect at the next of either. */
static void apply_sleep(void)
{
    char cmd[] = "AT+SLEEP=0";
    if (cfg_sleep == CFG_UNSET)
        return;
    cmd[9] = (char)('0' + cfg_sleep);
    esp_cmd(cmd, FPS);
}

static uint8_t enter_transparent(void)
{
    return esp_cmd_ex("AT+CIPSEND", 2 * FPS, 1) == R_PROMPT;
}

uint8_t esp_baud_valid(uint32_t baud)
{
    return baud == 115200UL || baud == 230400UL || baud == 460800UL || baud == 921600UL || baud == 2000000UL;
}

/*
 * Protocol section 5 steps 2-3. The ESP is told the rate the Next's divider really produces (933333, not
 * 921600), so both ends agree to within the ESP's own divider error. On any failure both ends go back to the
 * old rate. Returns 0 only if the ESP is lost; link_baud says which rate is in force afterwards.
 */
uint8_t esp_set_baud(uint32_t want)
{
    char cmd[40];
    uint32_t old = link_baud, old_actual = esp_baud, actual = uart_baud_round(want);

    if (actual == esp_baud) {
        link_baud = want;
        return 1;
    }
    leave_transparent();
    at_uart(cmd, actual);
    if (esp_cmd(cmd, FPS) == R_OK) {      /* the OK still comes back at the old rate */
        esp_baud = set_rate(want);
        if (probe()) {
            link_baud = want;
            apply_sleep();
            return enter_transparent();
        }
    }
    /* No answer at the new rate: go back, and if the ESP did switch after all, tell it blind. */
    esp_baud = set_rate(old);
    if (!probe()) {
        set_rate(want);
        at_uart(cmd, old_actual);
        uart_flush();
        send_str(cmd);
        send_str("\r\n");
        wait_frames(FPS / 5);
        esp_baud = set_rate(old);
        if (!probe())
            return 0;
    }
    return enter_transparent();
}

uint8_t esp_init(void)
{
    static char cifsr[48];
    char *q;

    uart_set_frame(UART_FRAME_8N1 | UART_FRAME_RESET);   /* idle Tx/Rx, empty FIFOs, flow control off */
    uart_set_frame(UART_FRAME_8N1);
    esp_baud = set_rate(115200);
    link_baud = 115200;
    uart_flush();

    if (!probe()) {
        /* Maybe left in transparent mode by an earlier session. */
        leave_transparent();
        if (!probe()) {
            /* Hardware reset of the ESP: nextreg 0x02 bit 7 asserts reset on the module. */
            scr_event("Resetting ESP...");
            reg_write(0x02, 0x80);
            wait_frames(10);
            reg_write(0x02, 0x00);
            wait_frames(3 * FPS);
            if (!probe())
                return 0;
        }
    }

    esp_cmd("ATE0", FPS);
    esp_cmd("AT+CIPCLOSE", FPS);      /* ignore: there may be no connection */
    esp_cmd("AT+CIPMODE=0", FPS);

    capture("", esp_version, sizeof esp_version - 1, "AT+GMR");
    esp_cmd("AT+GMR", FPS);
    cap_dst = 0;

    capture("+SLEEP:", cifsr, sizeof cifsr - 1, 0);     /* show the ESP's Wi-Fi sleep mode (diagnostic) */
    esp_cmd("AT+SLEEP?", FPS);
    cap_dst = 0;
    if (*cifsr)
        scr_event(cifsr);

    memset(esp_ip, 0, 4);
    capture("+CIFSR:STAIP", cifsr, sizeof cifsr - 1, 0);
    if (esp_cmd("AT+CIFSR", 2 * FPS) != R_OK || !*cifsr) {
        capture("+CIPSTA", cifsr, sizeof cifsr - 1, 0);   /* fallback, e.g. +CIPSTA:ip:"a.b.c.d" */
        esp_cmd("AT+CIPSTA?", 2 * FPS);
    }
    cap_dst = 0;
    q = strchr(cifsr, '"');
    if (q)
        parse_ip(q + 1, esp_ip);
    return 1;
}

uint8_t esp_discover(uint8_t *pc_ip, uint16_t *pc_port, char *host)
{
    static const uint8_t query[6] = { 'N', 'X', 'F', 'T', '?', PROTO_VERSION };
    uint8_t attempt, n, found = 0;
    uint16_t start;

    esp_cmd("AT+CIPMUX=0", FPS);
    if (esp_cmd("AT+CIPSTART=\"UDP\",\"255.255.255.255\",2351,2351,2", 3 * FPS) != R_OK)
        return 0;

    for (attempt = 0; attempt < 3 && !found; ++attempt) {
        ipd_len = 0;
        if (esp_cmd_ex("AT+CIPSEND=6", FPS, 1) != R_PROMPT)
            continue;
        uart_write(query, sizeof query);
        esp_wait(0, FPS);                       /* SEND OK */
        start = FRAMES;
        while (!ipd_len && (uint16_t)(FRAMES - start) < FPS)
            read_line(FPS / 5);                 /* +IPD is picked up inside read_line */
        if (ipd_len >= 13 && memcmp(ipd_buf, "NXFT!", 5) == 0) {
            memcpy(pc_ip, &ipd_buf[6], 4);
            *pc_port = *(uint16_t *)&ipd_buf[10];
            n = ipd_buf[12];
            if (13 + n > ipd_len)
                n = (uint8_t)(ipd_len - 13);
            if (n > 24)
                n = 24;
            memcpy(host, &ipd_buf[13], n);
            host[n] = 0;
            found = 1;
        }
    }

    esp_cmd("AT+CIPCLOSE", FPS);
    return found;
}

uint8_t esp_connect(const uint8_t *ip, uint16_t port)
{
    char cmd[48];
    char *p;

    p = str_cpy(cmd, "AT+CIPSTART=\"TCP\",\"");
    p = fmt_ip(p, ip);
    p = str_cpy(p, "\",");
    fmt_u32(p, port);

    apply_sleep();
    esp_cmd("AT+CIPMUX=0", FPS);
    if (esp_cmd(cmd, 10 * FPS) != R_OK)
        return 0;
    if (esp_cmd("AT+CIPMODE=1", FPS) != R_OK)
        return 0;
    if (esp_cmd_ex("AT+CIPSEND", 2 * FPS, 1) != R_PROMPT)
        return 0;
    return 1;   /* transparent: raw bytes from here on */
}

uint8_t esp_disconnect(void)
{
    char cmd[40];

    leave_transparent();
    if (esp_baud != uart_baud_round(115200)) {
        at_uart(cmd, uart_baud_round(115200));
        esp_cmd(cmd, FPS);
        esp_baud = set_rate(115200);
    }
    link_baud = 115200;
    if (!probe())
        return 0;   /* still in transparent mode or at another rate: only esp_init (hard reset) recovers it */
    esp_cmd("AT+CIPCLOSE", FPS);
    esp_cmd("AT+CIPMODE=0", FPS);
    return 1;
}

uint8_t esp_alive(void)
{
    return probe();
}
