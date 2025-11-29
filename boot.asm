; ======================================================
; 16-bit BIOS Bootloader → Protected mode → C Kernel
; Loads kernel (20 sectors) starting at sector 2
; Jumps to kernel at physical 0x00100000 (1MB)
; ======================================================

[org 0x7C00]
bits 16

start:
    cli
    xor ax, ax
    mov ds, ax
    mov es, ax

    ; Setup stack
    mov ax, 0x7000
    mov ss, ax
    mov sp, 0x0000

    ; Print message
    mov si, bootmsg
    call print_str

    ; Load kernel to 0x10000 (ES=0x1000)
    mov ax, 0x1000
    mov es, ax
    xor bx, bx

    mov ah, 0x02         ; read sectors
    mov al, 20           ; number of sectors
    mov ch, 0
    mov cl, 2            ; start at sector #2
    mov dh, 0
    mov dl, [BOOT_DRIVE]

    int 0x13
    jc disk_err

    mov si, okmsg
    call print_str

    ; Load GDT
    lgdt [gdt_desc]

    ; Enable A20
    in al, 0x92
    or al, 00000010b
    out 0x92, al

    ; Enter protected mode
    mov eax, cr0
    or eax, 1
    mov cr0, eax

    jmp 0x08:pmode_entry


; ======================================================
; Protected Mode Jump
; ======================================================

bits 32
pmode_entry:
    mov ax, 0x10
    mov ds, ax
    mov es, ax
    mov ss, ax

    mov esp, 0x9FC00

    jmp 0x00100000    ; go to C kernel


; ======================================================
; GDT
; ======================================================

bits 16

gdt_start:
    dq 0x0000000000000000    ; null
    dq 0x00CF9A000000FFFF    ; code
    dq 0x00CF92000000FFFF    ; data
gdt_end:

gdt_desc:
    dw gdt_end - gdt_start - 1
    dd gdt_start


; ======================================================
; Disk Error
; ======================================================

disk_err:
    mov si, errmsg
    call print_str
    hlt
    jmp $


; ======================================================
; BIOS Print
; ======================================================

print_str:
    mov ah, 0x0E
.print:
    lodsb
    or al, al
    jz .done
    int 0x10
    jmp .print
.done:
    ret

bootmsg db "Booting...", 0
okmsg   db " DING DING DING DING DING DING", 0
errmsg  db " uh oh", 0

BOOT_DRIVE db 0

times 510 - ($ - $$) db 0
dw 0xAA55
