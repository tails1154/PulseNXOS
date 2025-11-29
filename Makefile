CC = i386-elf-gcc
LD = i386-elf-ld
AS = nasm

CFLAGS = -m32 -ffreestanding -O2 -fno-pie -fno-stack-protector -nostdlib

all: os.img

boot.bin: boot.asm
	$(AS) -f bin boot.asm -o boot.bin

kernel.o: kernel.c
	$(CC) $(CFLAGS) -c kernel.c -o kernel.o

kernel.bin: kernel.o linker.ld
	$(LD) -m elf_i386 -T linker.ld kernel.o -o kernel.bin

os.img: boot.bin kernel.bin
	dd if=/dev/zero of=os.img bs=512 count=2880
	dd if=boot.bin   of=os.img bs=512 seek=0 conv=notrunc
	dd if=kernel.bin of=os.img bs=512 seek=1 conv=notrunc

run: os.img
	qemu-system-x86_64 -drive file=os.img,format=raw

clean:
	rm -f *.o *.bin os.img
