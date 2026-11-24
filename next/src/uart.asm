; NXFT - ESP UART driver (ZX Spectrum Next).
;
; Ports: 0x133B  write = TX byte, read = status: bit 0 RX data, 1 TX FIFO full, 2 RX overflow (clears on read),
;                3 RX 3/4 full, 4 TX empty, 5 RX byte after an error, 6 framing error (clears on read), 7 break
;        0x163B  frame: bit 7 reset Tx/Rx + empty FIFOs, bit 5 hardware flow control, bits 4:3 = 11 for 8 bits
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
PUBLIC _uart_set_frame
PUBLIC _uart_pace_n
PUBLIC _uart_pace_loops
PUBLIC _uart_tx_stuck
PUBLIC _uart_err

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
    in a,(c)
    and 0x02
    call nz,tx_wait
    ret c                   ; TX stuck: byte dropped
    out (c),l
    ret

; void uart_set_frame(uint8_t f) __z88dk_fastcall   (L = value for 0x163B)
_uart_set_frame:
    ld bc,0x163B
    out (c),l
    ret

; Wait (BC = 0x133B) until the TX FIFO has room. NC = ready; C = gave up after uart_gap frames (sets
; uart_tx_stuck): with flow control on, a CTS that is never asserted would otherwise hang the Next.
; Preserves BC, DE, HL.
tx_wait:
    push hl
    ld a,(_uart_gap)
    ld l,a                  ; frames left
    ld a,(23672)
    ld h,a                  ; FRAMES low byte last seen
txw_loop:
    in a,(c)
    and 0x02
    jr z,txw_ok
    ld a,(23672)
    cp h
    jr z,txw_loop
    ld h,a
    dec l
    jr nz,txw_loop
txw_stuck:
    ld a,1
    ld (_uart_tx_stuck),a
    pop hl
    scf
    ret
txw_ok:
    pop hl                  ; carry is clear after AND
    ret

; As tx_wait, but until the TX FIFO is empty (bit 4), so a following pause is a gap on the wire.
tx_drain:
    push hl
    ld a,(_uart_gap)
    ld l,a
    ld a,(23672)
    ld h,a
txd_loop:
    in a,(c)
    and 0x10
    jr nz,txw_ok_clc
    ld a,(23672)
    cp h
    jr z,txd_loop
    ld h,a
    dec l
    jr nz,txd_loop
    jr txw_stuck
txw_ok_clc:
    or a
    jr txw_ok

; int16_t uart_getc(void)   HL = byte, or -1 if nothing waiting
_uart_getc:
    ld bc,0x133B
    in a,(c)
    ld l,a
    and 0x64                ; overflow, after-error, framing
    jr z,getc_clean
    ld h,a
    ld a,(_uart_err)
    or h
    ld (_uart_err),a
getc_clean:
    ld a,l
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
; With uart_pace_n != 0 the data goes out in blocks of uart_pace_n bytes; after each block (if more follows)
; it waits for the TX FIFO to empty, then spins uart_pace_loops x 26 T (~0.93 us at 28 MHz): a gap on the wire
; that lets the ESP drain its own small RX FIFO. Gives up (uart_tx_stuck) if the FIFO never frees.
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
    push ix
    ld ix,(_uart_pace_n)
    ld a,ixh
    or ixl
    jr nz,write_paced
write_next:
    ld a,d
    or e
    jr z,write_done
    in a,(c)
    and 0x02
    call nz,tx_wait
    jr c,write_done
    ld a,(hl)
    out (c),a
    inc hl
    dec de
    jr write_next
write_paced:
    ld a,d
    or e
    jr z,write_done
    in a,(c)
    and 0x02
    call nz,tx_wait
    jr c,write_done
    ld a,(hl)
    out (c),a
    inc hl
    dec de
    dec ix
    ld a,ixh
    or ixl
    jr nz,write_paced
    ld a,d                  ; block done: pause only if more follows
    or e
    jr z,write_done
    call tx_drain
    jr c,write_done
    push de
    ld de,(_uart_pace_loops)
    ld a,d
    or e
    jr z,gap_done
gap_loop:
    dec de                  ; 6
    ld a,d                  ; 4
    or e                    ; 4
    jr nz,gap_loop          ; 12
gap_done:
    pop de
    ld ix,(_uart_pace_n)
    jr write_paced
write_done:
    pop ix
    ret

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
    push af
    and 0x64                ; overflow, after-error, framing: kept in uart_err
    jr z,read_clean
    push hl
    ld hl,_uart_err
    or (hl)
    ld (hl),a
    pop hl
read_clean:
    pop af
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
_uart_pace_n:
    defw 0                  ; bytes per paced block, 0 = no pacing
_uart_pace_loops:
    defw 0                  ; 26-T loops per gap
_uart_tx_stuck:
    defb 0
_uart_err:
    defb 0                  ; OR of status bits 2/5/6 seen outside the fast read path
