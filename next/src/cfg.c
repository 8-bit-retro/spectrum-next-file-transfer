/*
 * NXFT - NXFT.CFG in /SYS on the drive NXFT runs from, else D:/SYS, else C:/SYS (first found;
 * saves rewrite that file). Lettered paths are tried only if NextZXOS reports the drive mapped.
 * Format (text, all lines optional):
 *   ip=192.168.1.10     last known PC address, used when UDP discovery gets no reply
 *   port=2350
 *   drives=CDM          only these drive letters are offered (default: all mapped except M:)
 *   baud=921600         last link rate the PC confirmed (written by NXFT, offered to the PC in HELLO)
 *   txpace=64,300       experimental: replies go out in 64-byte blocks with a 300 us gap after each
 *   flow=1              experimental: ESP flow control above 115200 (AT+UART_CUR flag 1..3) + Next RTS/CTS
 * Re-read when the PC overwrites the file (rpc.c, CLOSE), so the bench can switch options live.
 */
#include <string.h>
#include <arch/zxn/esxdos.h>
#include "nxft.h"

#define CFG_PATHS 3
static const char *const cfg_paths[CFG_PATHS] = { "/SYS/NXFT.CFG", "D:/SYS/NXFT.CFG", "C:/SYS/NXFT.CFG" };
static uint8_t cfg_found = CFG_PATHS;   /* index of the file last read; CFG_PATHS = none */

/* Open cfg_paths[i], skipping a drive letter NextZXOS has not mapped (opening one never returns). */
static uint8_t cfg_open(uint8_t i, uint8_t mode)
{
    const char *p = cfg_paths[i];
    if (p[1] == ':' && !fs_drive_ok((uint8_t)p[0]))
        return 0xFF;
    return esx_f_open(p, mode);
}

static char cfg_ip[16];
static char cfg_port[6];
char cfg_drives[17];
static char cfg_baud_text[9];
uint32_t cfg_baud;
uint16_t cfg_pace_n, cfg_pace_us;
uint8_t cfg_flow;
uint8_t cfg_sleep = CFG_UNSET;

uint8_t parse_ip(const char *s, uint8_t *ip)
{
    uint8_t i;
    uint16_t v;
    for (i = 0; i < 4; ++i) {
        if (*s < '0' || *s > '9')
            return 0;
        v = 0;
        while (*s >= '0' && *s <= '9')
            v = v * 10 + (uint16_t)(*s++ - '0');
        if (v > 255)
            return 0;
        ip[i] = (uint8_t)v;
        if (i < 3 && *s++ != '.')
            return 0;
    }
    return 1;
}

static const char *parse_u16(const char *s, uint16_t *v)
{
    *v = 0;
    while (*s >= '0' && *s <= '9')
        *v = *v * 10 + (uint16_t)(*s++ - '0');
    return s;
}

static void copy_value(char *dst, const char *src, uint8_t max)
{
    uint8_t n = 0;
    while (n < max && *src > ' ')
        dst[n++] = *src++;
    dst[n] = 0;
}

void cfg_read(void)
{
    static char buf[161];
    uint8_t h, i;
    uint16_t n;
    char *line, *next;

    cfg_ip[0] = cfg_port[0] = cfg_drives[0] = cfg_baud_text[0] = 0;
    cfg_baud = 0;
    cfg_pace_n = cfg_pace_us = 0;
    cfg_flow = 0;
    cfg_sleep = CFG_UNSET;
    for (i = 0, h = 0xFF; i < CFG_PATHS && h == 0xFF; ++i)
        h = cfg_open(i, ESX_MODE_R | ESX_MODE_OPEN_EXIST);
    if (h == 0xFF) {
        cfg_found = CFG_PATHS;
        return;
    }
    cfg_found = i - 1;
    n = esx_f_read(h, buf, sizeof buf - 1);
    esx_f_close(h);
    if (n > sizeof buf - 1)
        return;
    buf[n] = 0;

    for (line = buf; *line; line = next) {
        next = line;
        while (*next && *next != '\n' && *next != '\r')
            ++next;
        while (*next == '\n' || *next == '\r')
            *next++ = 0;
        if (strncmp(line, "ip=", 3) == 0)
            copy_value(cfg_ip, line + 3, sizeof cfg_ip - 1);
        else if (strncmp(line, "port=", 5) == 0)
            copy_value(cfg_port, line + 5, sizeof cfg_port - 1);
        else if (strncmp(line, "drives=", 7) == 0)
            copy_value(cfg_drives, line + 7, sizeof cfg_drives - 1);
        else if (strncmp(line, "baud=", 5) == 0)
            copy_value(cfg_baud_text, line + 5, sizeof cfg_baud_text - 1);
        else if (strncmp(line, "txpace=", 7) == 0) {
            const char *q = parse_u16(line + 7, &cfg_pace_n);
            if (*q == ',')
                parse_u16(q + 1, &cfg_pace_us);
            if (cfg_pace_us > 2000)
                cfg_pace_us = 2000;
        } else if (strncmp(line, "flow=", 5) == 0 && line[5] >= '0' && line[5] <= '3')
            cfg_flow = (uint8_t)(line[5] - '0');
        else if (strncmp(line, "sleep=", 6) == 0 && line[6] >= '0' && line[6] <= '2')
            cfg_sleep = (uint8_t)(line[6] - '0');
    }
    for (line = cfg_baud_text; *line >= '0' && *line <= '9'; ++line)
        cfg_baud = cfg_baud * 10 + (uint32_t)(*line - '0');
    if (!esp_baud_valid(cfg_baud))
        cfg_baud = 0;
}

uint8_t cfg_load(uint8_t *ip, uint16_t *port)
{
    const char *s;
    uint16_t v = 0;

    if (!parse_ip(cfg_ip, ip))
        return 0;
    for (s = cfg_port; *s >= '0' && *s <= '9'; ++s)
        v = v * 10 + (uint16_t)(*s - '0');
    *port = v ? v : TCP_PORT_DEFAULT;
    return 1;
}

void cfg_apply(void)
{
    char msg[40], *p = str_cpy(msg, "Options:");
    uart_pace_n = cfg_pace_n;
    uart_pace_loops = cfg_pace_us + (cfg_pace_us >> 4);   /* 26 T = 0.93 us at 28 MHz; no division helper */
    if (cfg_pace_n) {
        p = str_cpy(p, " txpace ");
        p = fmt_u32(p, cfg_pace_n);
        *p++ = ',';
        p = fmt_u32(p, cfg_pace_us);
    }
    if (cfg_flow) {
        p = str_cpy(p, " flow ");
        p = fmt_u32(p, cfg_flow);
    }
    if (cfg_sleep != CFG_UNSET) {
        p = str_cpy(p, " sleep ");
        *p++ = (char)('0' + cfg_sleep);
        *p = 0;
    }
    if (!cfg_pace_n && !cfg_flow && cfg_sleep == CFG_UNSET)
        str_cpy(p, " none");
    scr_event(msg);
}

void cfg_save(const uint8_t *ip, uint16_t port)
{
    char buf[160];
    char *p;
    uint8_t h, i;

    p = str_cpy(buf, "ip=");
    p = fmt_ip(p, ip);
    p = str_cpy(p, "\r\nport=");
    p = fmt_u32(p, port);
    p = str_cpy(p, "\r\n");
    if (cfg_drives[0]) {
        p = str_cpy(p, "drives=");
        p = str_cpy(p, cfg_drives);
        p = str_cpy(p, "\r\n");
    }
    if (cfg_baud) {
        p = str_cpy(p, "baud=");
        p = fmt_u32(p, cfg_baud);
        p = str_cpy(p, "\r\n");
    }
    /* Keep the experiment options: before 0.9.5 every save dropped them. */
    if (cfg_pace_n) {
        p = str_cpy(p, "txpace=");
        p = fmt_u32(p, cfg_pace_n);
        *p++ = ',';
        p = fmt_u32(p, cfg_pace_us);
        p = str_cpy(p, "\r\n");
    }
    if (cfg_flow) {
        p = str_cpy(p, "flow=");
        *p++ = (char)('0' + cfg_flow);
        p = str_cpy(p, "\r\n");
    }
    if (cfg_sleep != CFG_UNSET) {
        p = str_cpy(p, "sleep=");
        *p++ = (char)('0' + cfg_sleep);
        p = str_cpy(p, "\r\n");
    }

    /* Rewrite the file that was read, so a second copy never shadows it; else create the first that opens. */
    h = 0xFF;
    if (cfg_found < CFG_PATHS)
        h = cfg_open(cfg_found, ESX_MODE_W | ESX_MODE_OPEN_CREAT_TRUNC);
    for (i = 0; i < CFG_PATHS && h == 0xFF; ++i)
        h = cfg_open(i, ESX_MODE_W | ESX_MODE_OPEN_CREAT_TRUNC);
    if (h == 0xFF)
        return;
    esx_f_write(h, buf, (uint16_t)(p - buf));
    esx_f_close(h);
    cfg_read();
}
