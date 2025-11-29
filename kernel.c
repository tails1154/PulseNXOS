void kmain() {
    char *video = (char *)0xB8000;
    const char *msg = "Welcome to TailsNetOS!";

    int i = 0;
    while (msg[i]) {
        video[i * 2] = msg[i];
        video[i * 2 + 1] = 0x0F; // white on black
        i++;
    }

    for(;;);
}
