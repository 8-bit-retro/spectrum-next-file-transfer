/*
 * NXFT - keyboard: direct 8x5 matrix scan (no ROM modes), shifts decoded here, auto-repeat.
 * The Next's cursor keys, DELETE, EDIT and BREAK arrive as CAPS SHIFT + 5..8 / 0 / 1 / SPACE; with
 * SYMBOL SHIFT also held the cursor keys mean Home / PgDn / PgUp / End.
 * PS/2 F-keys are not used: NextZXOS maps several of them to reset and video functions.
 */
#include "nxft.h"

/* Half-rows in scan order: address high byte, keys for bits 0..4. 0 = shift key / none. */
static const uint8_t rows[8] = { 0xFE, 0xFD, 0xFB, 0xF7, 0xEF, 0xDF, 0xBF, 0x7F };

static const char k_norm[40] = {
    0,   'z', 'x', 'c', 'v',
    'a', 's', 'd', 'f', 'g',
    'q', 'w', 'e', 'r', 't',
    '1', '2', '3', '4', '5',
    '0', '9', '8', '7', '6',
    'p', 'o', 'i', 'u', 'y',
    13,  'l', 'k', 'j', 'h',
    ' ', 0,   'm', 'n', 'b'
};

/* SYMBOL SHIFT: the keys' red symbols, plus ~ | \ { } [ ] from extended mode (useful in names). */
static const char k_sym[40] = {
    0,   ':', '`', '?', '/',
    '~', '|', '\\', '{', '}',
    0,   0,   0,   '<', '>',
    '!', '@', '#', '$', '%',
    '_', ')', '(', '\'', '&',
    '"', ';', 0,   ']', '[',
    13,  '=', '+', '-', '^',
    ' ', 0,   '.', ',', '*'
};

static uint8_t in_port(uint8_t hi) __z88dk_fastcall __naked
{
    (void)hi;
    __asm
        ld b,l
        ld c,0xFE
        in l,(c)
        ret
    __endasm;
}

uint8_t key_break(void)
{
    return !(in_port(0xFE) & 1) && !(in_port(0x7F) & 1);
}

/* Position (1..40) of the first non-shift key down, 0 if none; shifts in *cs / *ss. */
static uint8_t scan(uint8_t *cs, uint8_t *ss)
{
    uint8_t r, b, v, pos = 0;

    *cs = !(in_port(0xFE) & 1);
    *ss = !(in_port(0x7F) & 2);
    for (r = 0; r < 8; ++r) {
        v = ~in_port(rows[r]) & 0x1F;
        if (r == 0)
            v &= ~1;           /* CAPS SHIFT */
        if (r == 7)
            v &= ~2;           /* SYMBOL SHIFT */
        for (b = 0; b < 5; ++b)
            if (v & (1 << b))
                return (uint8_t)(r * 5 + b + 1);
    }
    return pos;
}

static uint8_t decode(uint8_t pos, uint8_t cs, uint8_t ss)
{
    char c = k_norm[pos - 1];

    if (cs) {
        if (c == ' ')
            return K_BREAK;
        if (c >= '5' && c <= '8')
            return (uint8_t)((ss ? K_HOME : K_LEFT) + (c - '5'));
        if (c == '0')
            return K_DELETE;
        if (c == '1')
            return K_EDIT;
        if (c >= 'a' && c <= 'z')
            return (uint8_t)(c - 32);
        return c == 13 ? 13 : 0;
    }
    if (ss)
        return (uint8_t)k_sym[pos - 1];
    return (uint8_t)c;
}

/* Key event with auto-repeat, 0 if none. */
static uint8_t event(void)
{
    static uint8_t held;        /* matrix position, so releasing a shift first does not re-trigger */
    static uint16_t next;
    uint8_t cs, ss, pos = scan(&cs, &ss);

    if (!pos) {
        held = 0;
        return 0;
    }
    if (pos != held) {
        held = pos;
        next = FRAMES + 20;     /* 0.4 s before repeating */
        return decode(pos, cs, ss);
    }
    if ((int16_t)(FRAMES - next) >= 0) {
        next = FRAMES + 2;
        return decode(pos, cs, ss);
    }
    return 0;
}

/* Keys pressed while the main loop is blocked (ESP commands can take seconds) are queued here. */
static uint8_t queue[8];
static uint8_t q_head, q_count;

void kbd_buffer(void)
{
    uint8_t k = event();
    if (k && q_count < sizeof queue) {
        queue[(uint8_t)(q_head + q_count) & 7] = k;
        ++q_count;
    }
}

uint8_t kbd_get(void)
{
    uint8_t k;
    if (q_count) {
        k = queue[q_head];
        q_head = (q_head + 1) & 7;
        --q_count;
        return k;
    }
    return event();
}
