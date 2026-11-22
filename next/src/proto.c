/*
 * NXFT - frame layer (protocol section 2).
 * Frame: SOF | type | seq | len u16 | payload[len] | crc u16, CRC-16/CCITT-FALSE over type..payload.
 * A request is received whole into rx_frame before anything else happens (protocol section 2.1).
 * tx_frame keeps the last reply, so a retried request (same seq) is answered without re-executing it.
 */
#include "nxft.h"

/* rx_frame lives at RX_FRAME in the work page (slot 3), tx_frame at TX_FRAME in bank 5. */

static uint16_t tx_wire_len;

/* Waits for a frame. RX_NONE: nothing arrived; RX_BAD: corrupt or truncated frame. */
uint8_t proto_poll(void)
{
    int16_t c;
    uint16_t len, crc;

    /* A DOS call or the pane store must never leave another page in slot 3; repair and count it. */
    if (reg_read(0x53) != work_page) {
        MAP_WORK();
        ++stats.mmu_fixes;
    }

    /* Hunt for SOF; stray bytes are dropped silently. */
    for (;;) {
        c = uart_getc();
        if (c < 0)
            return RX_NONE;
        if (c == SOF)
            break;
    }

    uart_gap = 25;    /* 0.5 s between bytes inside a frame */
    if (uart_read(rx_frame, 4) != 4)
        return RX_BAD;
    len = RX_LEN;
    if (len > MAX_PAYLOAD)
        return RX_BAD;
    if (uart_read(RX_PAYLOAD, len + 2) != len + 2)
        return RX_BAD;

    crc = crc16(0xFFFF, rx_frame, 4 + len);
    if (crc != *(uint16_t *)&rx_frame[4 + len])
        return RX_BAD;

    stats.bytes_in += 7 + len;
    return RX_OK;
}

void proto_send(uint8_t type, uint8_t seq, uint16_t len)
{
    uint16_t crc;

    tx_frame[0] = SOF;
    tx_frame[1] = type;
    tx_frame[2] = seq;
    *(uint16_t *)&tx_frame[3] = len;
    crc = crc16(0xFFFF, &tx_frame[1], 4 + len);
    *(uint16_t *)&tx_frame[5 + len] = crc;
    tx_wire_len = 7 + len;
    uart_write(tx_frame, tx_wire_len);
    stats.bytes_out += tx_wire_len;
}

void proto_resend(void)
{
    uart_write(tx_frame, tx_wire_len);
    stats.bytes_out += tx_wire_len;
    ++stats.retries;
}

void proto_send_nak(void)
{
    /* SOF, NAK, seq 0, len 0, crc - built separately so the cached reply stays intact. */
    static uint8_t nak[7] = { SOF, MT_NAK, 0, 0, 0, 0, 0 };
    uint16_t crc = crc16(0xFFFF, &nak[1], 4);
    nak[5] = (uint8_t)crc;
    nak[6] = (uint8_t)(crc >> 8);
    uart_write(nak, 7);
}
