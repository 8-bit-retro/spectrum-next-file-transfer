/*
 * NXFT - NXFT.CFG in /SYS on the drive NXFT runs from (falls back to C:/SYS).
 * Format (text, all lines optional):
 *   ip=192.168.1.10     last known PC address, used when UDP discovery gets no reply
 *   port=2350
 *   drives=CDM          only these drive letters are offered (probing unmapped letters can hang)
 *   baud=921600         last link rate the PC confirmed (written by NXFT, offered to the PC in HELLO)
 */
#include <string.h>
#include <arch/zxn/esxdos.h>
#include "nxft.h"

static const char *const cfg_paths[2] = { "/SYS/NXFT.CFG", "C:/SYS/NXFT.CFG" };

static char cfg_ip[16];
static char cfg_port[6];
char cfg_drives[17];
static char cfg_baud_text[9];
uint32_t cfg_baud;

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
    for (i = 0, h = 0xFF; i < 2 && h == 0xFF; ++i)
        h = esx_f_open(cfg_paths[i], ESX_MODE_R | ESX_MODE_OPEN_EXIST);
    if (h == 0xFF)
        return;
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

void cfg_save(const uint8_t *ip, uint16_t port)
{
    char buf[96];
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

    for (i = 0, h = 0xFF; i < 2 && h == 0xFF; ++i)
        h = esx_f_open(cfg_paths[i], ESX_MODE_W | ESX_MODE_OPEN_CREAT_TRUNC);
    if (h == 0xFF)
        return;
    esx_f_write(h, buf, (uint16_t)(p - buf));
    esx_f_close(h);
    cfg_read();
}
