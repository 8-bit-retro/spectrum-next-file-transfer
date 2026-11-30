/*
 * NXFT - request timing (phase 6). Read by the PC with STATS (protocol section 3).
 *
 * A tick is one raster line (~64 us at 50 Hz): ticks = FRAMES * lines_per_frame + lines since the
 * frame interrupt. The interrupt line and the line count are measured once at start-up, so the
 * result does not depend on the video timing. FRAMES is the 24-bit system variable at 23672;
 * the product wraps modulo 2^32, which keeps differences correct.
 */
#include <string.h>
#include "nxft.h"

#define FRAMES24 (*(volatile uint32_t *)23672 & 0x00FFFFFFUL)

struct prof prof;
uint16_t prof_lpf = 312;
static uint16_t irq_line;

static uint16_t raster_line(void)
{
    uint8_t hi, lo;
    do {
        hi = reg_read(0x1E);
        lo = reg_read(0x1F);
    } while (hi != reg_read(0x1E));
    return ((uint16_t)(hi & 1) << 8) | lo;
}

uint32_t now_ticks(void)
{
    uint32_t f;
    uint16_t line;
    do {
        f = FRAMES24;
        line = raster_line();
    } while (f != FRAMES24);
    line = line >= irq_line ? line - irq_line : line + prof_lpf - irq_line;
    return f * prof_lpf + line;
}

/* Interrupts must be on. Takes about three frames. */
void prof_init(void)
{
    uint16_t f, line, max = 0;

    f = FRAMES;
    while (FRAMES == f) {
    }
    irq_line = raster_line();
    f = FRAMES;
    while (FRAMES == f) {
        line = raster_line();
        if (line > max)
            max = line;
    }
    prof_lpf = max + 1;
    if (irq_line >= prof_lpf)
        irq_line = 0;
    prof_reset();
}

uint32_t prof_add(uint32_t *acc, uint32_t since)
{
    uint32_t t = now_ticks();
    *acc += t - since;
    return t;
}

void prof_reset(void)
{
    memset(&prof, 0, sizeof prof);
}
