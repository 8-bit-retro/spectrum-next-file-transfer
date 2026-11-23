; NXFT - ESP UART driver (ZX Spectrum Next).
;
; Ports: 0x133B  write = TX byte, read = status (bit 0 RX data available, bit 1 TX FIFO full)
;        0x143B  read  = RX byte, write = prescaler: bit 7 = 0 -> bits 6:0, bit 7 = 1 -> bits 13:7
;        0x153B  write = bit 6 UART select (0 = ESP), bit 4 = 1 latches prescaler bits 16:14 from bits 2:0
; Calling convention: sdcccall(0) - arguments on the stack, caller pops; results in L / HL / DEHL.
; IY is reserved (ROM IM1 handler); IX is preserved.

SECTION code_user

PUBLIC _uart_set_prescaler
PUBLIC _uart_putc
PUBLIC _uart_getc
PUBLIC _uart_write
PUBLIC _uart_read
PUBLIC _uart_flush
PUBLIC _uart_gap

; void uart_set_prescaler(uint16_t p) __z88dk_fastcall   (HL = prescaler, < 0x4000)
_uart_set_prescaler:
    ld bc,0x153B
    ld a,0x10               ; select ESP UART, prescaler bits 16:14 = 0
    out (c),a
    ld b,0x14               ; 0x143B
    ld a,l
    and 0x7F
    out (c),a               ; bits 6:0
    add hl,hl               ; H = bits 14:7
    ld a,h
    and 0x7F
    or 0x80
    out (c),a               ; bits 13:7
    ret

; void uart_putc(uint8_t c) __z88dk_fastcall   (L = byte)
_uart_putc:
    ld bc,0x133B
putc_wait:
    in a,(c)
    and 0x02
    jr nz,putc_wait
    out (c),l
    ret

; int16_t uart_getc(void)   HL = byte, or -1 if nothing waiting
_uart_getc:
    ld bc,0x133B
    in a,(c)
    rrca
    jr nc,getc_none
    inc b                   ; 0x143B
    in l,(c)
    ld h,0
    ret
getc_none:
    ld hl,-1
    ret

; void uart_write(const void *p, uint16_t n)
_uart_write:
    ld hl,2
    add hl,sp
    ld e,(hl)
    inc hl
    ld d,(hl)               ; DE = p
    inc hl
    ld a,(hl)
    inc hl
    ld h,(hl)
    ld l,a                  ; HL = n
    ex de,hl                ; HL = p, DE = n
    ld bc,0x133B
write_next:
    ld a,d
    or e
    ret z
write_wait:
    in a,(c)
    and 0x02
    jr nz,write_wait
    ld a,(hl)
    out (c),a
    inc hl
    dec de
    jr write_next

; uint16_t uart_read(void *p, uint16_t n)
; Reads up to n bytes. Gives up when no byte arrives for uart_gap frames (needs interrupts on).
; Returns the number of bytes stored.
; Fast path (data already waiting): in / rrca / jr / inc b / ini / dec de / ld a,d / or e / jp = ~67 T per
; byte, against 140 T per byte on the wire at 2 Mbaud and 28 MHz. HL = p, DE = remaining, BC = port.
; The FRAMES timeout lives in the slow path only: IXL = frames left, IXH = FRAMES low byte last seen.
_uart_read:
    ld hl,2
    add hl,sp
    ld e,(hl)
    inc hl
    ld d,(hl)               ; DE = p
    inc hl
    ld a,(hl)
    inc hl
    ld h,(hl)
    ld l,a                  ; HL = n
    push ix
    push hl                 ; n, for the result
    ex de,hl                ; HL = p, DE = n
    ld bc,0x133B
    ld a,d
    or e
    jr z,read_done
read_fast:
    in a,(c)
    rrca
    jr nc,read_slow
    inc b                   ; 0x143B
    ini                     ; (HL) <- in (BC); HL++; B-- -> back to 0x133B
    dec de
    ld a,d
    or e
    jp nz,read_fast
    jr read_done
read_slow:
    ld a,(_uart_gap)
    ld ixl,a                ; frames left before timeout
    ld a,(23672)
    ld ixh,a                ; FRAMES low byte last seen
read_wait:
    in a,(c)
    rrca
    jr c,read_fast
    ld a,(23672)
    cp ixh
    jr z,read_wait
    ld ixh,a
    dec ixl
    jr nz,read_wait         ; else timeout
read_done:
    pop hl                  ; HL = n
    or a
    sbc hl,de               ; bytes read
    pop ix
    ret

; void uart_flush(void)   discard everything in the RX FIFO
_uart_flush:
    ld bc,0x133B
flush_loop:
    in a,(c)
    rrca
    ret nc
    inc b
    in a,(c)
    dec b
    jr flush_loop

SECTION data_user

_uart_gap:
    defb 25                 ; 0.5 s at 50 Hz
