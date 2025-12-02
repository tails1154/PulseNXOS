// bxcc.c  -- bxlang -> .bx compiler (updated with syscalls)
// Build: gcc -std=c11 -O2 -o bxcc bxcc.c

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdint.h>
#include <ctype.h>

/* Opcodes */
#define OPCODE_PUTCHAR   0x01
#define OPCODE_PRINT     0x02
#define OPCODE_EXIT      0xFF

/* Syscall / console opcodes */
#define OPCODE_READFILE   0x10
#define OPCODE_WRITEFILE  0x11

#define OPCODE_READKEY    0x20
#define OPCODE_CLEAR      0x30
#define OPCODE_SETCURSOR  0x31

#define OPCODE_PRINTBUF   0x12
#define OPCODE_WRITEBUF   0x13
#define OPCODE_PRINTLAST  0x14

/* NOOP */
#define OPCODE_NOOP 0xF4

/* header flags */
#define FLAG_FILE_IO   0x01
#define FLAG_CONSOLE   0x02

/* Utility: read whole file */
static char *read_file(const char *path, size_t *out_len) {
    FILE *f = fopen(path, "rb");
    if (!f) return NULL;
    if (fseek(f, 0, SEEK_END) != 0) { fclose(f); return NULL; }
    long sz = ftell(f);
    if (sz < 0) sz = 0;
    fseek(f, 0, SEEK_SET);
    char *buf = malloc((size_t)sz + 1);
    if (!buf) { fclose(f); return NULL; }
    if (sz > 0 && fread(buf, 1, (size_t)sz, f) != (size_t)sz) { free(buf); fclose(f); return NULL; }
    buf[sz] = '\0';
    if (out_len) *out_len = (size_t)sz;
    fclose(f);
    return buf;
}

/* write 32-bit little-endian */
static void write_u32_le(FILE *f, uint32_t v) {
    unsigned char b[4];
    b[0] = v & 0xFF;
    b[1] = (v >> 8) & 0xFF;
    b[2] = (v >> 16) & 0xFF;
    b[3] = (v >> 24) & 0xFF;
    fwrite(b,1,4,f);
}

/* whitespace and // comments */
static char *skip_ws_and_comments(char *p) {
    while (*p) {
        if (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') { p++; continue; }
        if (p[0] == '/' && p[1] == '/') {
            p += 2;
            while (*p && *p != '\n') p++;
            continue;
        }
        break;
    }
    return p;
}

/* parse identifier into buf, return new pointer */
static char* parse_ident(char *p, char *buf, size_t bufsize) {
    p = skip_ws_and_comments(p);
    size_t i = 0;
    while (*p && (isalpha((unsigned char)*p) || *p == '_' || isdigit((unsigned char)*p))) {
        if (i + 1 < bufsize) buf[i++] = *p;
        p++;
    }
    buf[i] = '\0';
    return p;
}

/* parse double-quoted string with simple escapes. returns pointer after closing quote.
 *   fills *out with malloc'd buffer and *out_len with its length (NOT null-terminated). */
static char* parse_string_literal(char *p, unsigned char **out, size_t *out_len) {
    p = skip_ws_and_comments(p);
    if (*p != '"') return NULL;
    p++;
    size_t cap = 64, len = 0;
    unsigned char *buf = malloc(cap);
    if (!buf) return NULL;

    while (*p && *p != '"') {
        unsigned char ch;
        if (*p == '\\') {
            p++;
            if (*p == 'n') ch = '\n';
            else if (*p == 't') ch = '\t';
            else if (*p == 'r') ch = '\r';
            else if (*p == '\\') ch = '\\';
            else if (*p == '"') ch = '"';
            else if (*p == '0') ch = '\0';
            else ch = (unsigned char)*p;
            if (*p) p++;
        } else {
            ch = (unsigned char)*p;
            p++;
        }
        if (len + 1 > cap) {
            cap *= 2;
            unsigned char *n = realloc(buf, cap);
            if (!n) { free(buf); return NULL; }
            buf = n;
        }
        buf[len++] = ch;
    }

    if (*p != '"') { free(buf); return NULL; } /* unterminated */
        p++; /* skip closing quote */
        *out = buf;
        *out_len = len;
        return p;
}

/* parse single-quoted char like 'A' or '\n' */
static char* parse_char_literal(char *p, unsigned char *out_ch) {
    p = skip_ws_and_comments(p);
    if (*p != '\'') return NULL;
    p++;
    if (!*p) return NULL;
    unsigned char ch;
    if (*p == '\\') {
        p++;
        if (*p == 'n') ch = '\n';
        else if (*p == 't') ch = '\t';
        else if (*p == 'r') ch = '\r';
        else if (*p == '\\') ch = '\\';
        else if (*p == '\'') ch = '\'';
        else if (*p == '0') ch = '\0';
        else ch = (unsigned char)*p;
        if (*p) p++;
    } else {
        ch = (unsigned char)*p;
        p++;
    }
    if (*p != '\'') return NULL;
    p++;
    *out_ch = ch;
    return p;
}

/* parse integer literal (decimal) */
static char* parse_int_literal(char *p, int *out_val) {
    p = skip_ws_and_comments(p);
    if (!*p) return NULL;
    int sign = 1;
    if (*p == '-') { sign = -1; p++; }
    if (!isdigit((unsigned char)*p)) return NULL;
    long val = 0;
    while (isdigit((unsigned char)*p)) {
        val = val * 10 + (*p - '0');
        p++;
    }
    *out_val = (int)(val * sign);
    return p;
}

/* simple growable byte buffer */
typedef struct {
    unsigned char *data;
    size_t len;
    size_t cap;
} Buffer;

static void buf_init(Buffer *b) { b->data = NULL; b->len = b->cap = 0; }
static void buf_free(Buffer *b) { free(b->data); b->data = NULL; b->len = b->cap = 0; }
static int buf_push(Buffer *b, unsigned char x) {
    if (b->len + 1 > b->cap) {
        size_t ncap = b->cap ? b->cap * 2 : 256;
        unsigned char *n = realloc(b->data, ncap);
        if (!n) return 0;
        b->data = n; b->cap = ncap;
    }
    b->data[b->len++] = x;
    return 1;
}
static int buf_push_bytes(Buffer *b, const unsigned char *src, size_t n) {
    for (size_t i = 0; i < n; ++i) if (!buf_push(b, src[i])) return 0;
    return 1;
}

/* compile source into buffer; out_flags set to flags */
static int compile_source(const char *src, Buffer *out, char *errbuf, size_t errlen, unsigned char *out_flags) {
    char *p = (char*)src;
    buf_init(out);
    unsigned char flags = 0;

    while (1) {
        p = skip_ws_and_comments(p);
        if (!*p) break;

        char ident[64];
        p = parse_ident(p, ident, sizeof(ident));
        if (ident[0] == '\0') {
            snprintf(errbuf, errlen, "Expected identifier at: %.20s", p);
            buf_free(out);
            return 1;
        }

        /* core statements */
        if (strcmp(ident, "print") == 0) {
            unsigned char *str = NULL; size_t slen = 0;
            p = parse_string_literal(p, &str, &slen);
            if (!p) { snprintf(errbuf, errlen, "Invalid string literal"); buf_free(out); return 2; }
            p = skip_ws_and_comments(p);
            if (*p != ';') { free(str); snprintf(errbuf, errlen, "Expected ';' after print"); buf_free(out); return 3; }
            p++;
            if (!buf_push(out, OPCODE_PRINT)) { free(str); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push_bytes(out, str, slen)) { free(str); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push(out, 0x00)) { free(str); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            free(str);
            continue;
        } else if (strcmp(ident, "putchar") == 0) {
            unsigned char ch;
            p = parse_char_literal(p, &ch);
            if (!p) { snprintf(errbuf, errlen, "Invalid char literal"); buf_free(out); return 4; }
            p = skip_ws_and_comments(p);
            if (*p != ';') { snprintf(errbuf, errlen, "Expected ';' after putchar"); buf_free(out); return 5; }
            p++;
            if (!buf_push(out, OPCODE_PUTCHAR)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push(out, ch)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            continue;
        } else if (strcmp(ident, "exit") == 0) {
            p = skip_ws_and_comments(p);
            if (*p != ';') { snprintf(errbuf, errlen, "Expected ';' after exit"); buf_free(out); return 6; }
            p++;
            if (!buf_push(out, OPCODE_EXIT)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            continue;
        }

        /* console/syscall ops */
        else if (strcmp(ident, "clear") == 0) {
            p = skip_ws_and_comments(p);
            if (*p != ';') { snprintf(errbuf, errlen, "Expected ';' after clear"); buf_free(out); return 10; }
            p++;
            flags |= FLAG_CONSOLE;
            if (!buf_push(out, OPCODE_CLEAR)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            continue;
        } else if (strcmp(ident, "setcursor") == 0) {
            int x = 0, y = 0;
            p = parse_int_literal(p, &x);
            if (!p) { snprintf(errbuf, errlen, "Invalid X in setcursor"); buf_free(out); return 11; }
            p = skip_ws_and_comments(p);
            if (*p == ',') p++;
            p = parse_int_literal(p, &y);
            if (!p) { snprintf(errbuf, errlen, "Invalid Y in setcursor"); buf_free(out); return 12; }
            p = skip_ws_and_comments(p);
            if (*p != ';') { snprintf(errbuf, errlen, "Expected ';' after setcursor"); buf_free(out); return 13; }
            p++;
            flags |= FLAG_CONSOLE;
            if (!buf_push(out, OPCODE_SETCURSOR)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (x < 0) x = 0; if (x > 255) x = 255;
            if (y < 0) y = 0; if (y > 255) y = 255;
            if (!buf_push(out, (unsigned char)x)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push(out, (unsigned char)y)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            continue;
        } else if (strcmp(ident, "readkey") == 0) {
            p = skip_ws_and_comments(p);
            if (*p != ';') { snprintf(errbuf, errlen, "Expected ';' after readkey"); buf_free(out); return 14; }
            p++;
            flags |= FLAG_CONSOLE;
            if (!buf_push(out, OPCODE_READKEY)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            continue;
        } else if (strcmp(ident, "readfile") == 0) {
            unsigned char *path = NULL; size_t plen = 0;
            p = parse_string_literal(p, &path, &plen);
            if (!p) { snprintf(errbuf, errlen, "Invalid string for readfile"); buf_free(out); return 15; }
            p = skip_ws_and_comments(p);
            if (*p != ';') { free(path); snprintf(errbuf, errlen, "Expected ';' after readfile"); buf_free(out); return 16; }
            p++;
            flags |= FLAG_FILE_IO;
            if (!buf_push(out, OPCODE_READFILE)) { free(path); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push_bytes(out, path, plen)) { free(path); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push(out, 0x00)) { free(path); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            free(path);
            continue;
        } else if (strcmp(ident, "writefile") == 0) {
            unsigned char *path = NULL; size_t plen = 0;
            unsigned char *data = NULL; size_t dlen = 0;
            p = parse_string_literal(p, &path, &plen);
            if (!p) { snprintf(errbuf, errlen, "Invalid path string for writefile"); buf_free(out); return 17; }
            p = skip_ws_and_comments(p);
            if (*p != ',') { free(path); snprintf(errbuf, errlen, "Expected ',' after path in writefile"); buf_free(out); return 18; }
            p++;
            p = skip_ws_and_comments(p);
            p = parse_string_literal(p, &data, &dlen);
            if (!p) { free(path); free(data); snprintf(errbuf, errlen, "Invalid data string for writefile"); buf_free(out); return 19; }
            p = skip_ws_and_comments(p);
            if (*p != ';') { free(path); free(data); snprintf(errbuf, errlen, "Expected ';' after writefile"); buf_free(out); return 20; }
            p++;
            flags |= FLAG_FILE_IO;
            if (!buf_push(out, OPCODE_WRITEFILE)) { free(path); free(data); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push_bytes(out, path, plen)) { free(path); free(data); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push(out, 0x00)) { free(path); free(data); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push_bytes(out, data, dlen)) { free(path); free(data); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push(out, 0x00)) { free(path); free(data); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            free(path); free(data);
            continue;
        } else if (strcmp(ident, "printbuf") == 0) {
            p = skip_ws_and_comments(p);
            if (*p != ';') { snprintf(errbuf, errlen, "Expected ';' after printbuf"); buf_free(out); return 21; }
            p++;
            flags |= FLAG_CONSOLE;
            if (!buf_push(out, OPCODE_PRINTBUF)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            continue;
        } else if (strcmp(ident, "printlast") == 0) {
            p = skip_ws_and_comments(p);
            if (*p != ';') { snprintf(errbuf, errlen, "Expected ';' after printlast"); buf_free(out); return 22; }
            p++;
            flags |= FLAG_CONSOLE;
            if (!buf_push(out, OPCODE_PRINTLAST)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            continue;
        } else if (strcmp(ident, "writebuf") == 0) {
            unsigned char *path = NULL; size_t plen = 0;
            p = parse_string_literal(p, &path, &plen);
            if (!p) { snprintf(errbuf, errlen, "Invalid path string for writebuf"); buf_free(out); return 23; }
            p = skip_ws_and_comments(p);
            if (*p != ';') { free(path); snprintf(errbuf, errlen, "Expected ';' after writebuf"); buf_free(out); return 24; }
            p++;
            flags |= FLAG_FILE_IO;
            if (!buf_push(out, OPCODE_WRITEBUF)) { free(path); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push_bytes(out, path, plen)) { free(path); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push(out, 0x00)) { free(path); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            free(path);
            continue;
        } else {
            snprintf(errbuf, errlen, "Unknown identifier: %s", ident);
            buf_free(out);
            return 7;
        }
    }

    /* ensure final instruction exit */
    if (out->len == 0 || out->data[out->len - 1] != OPCODE_EXIT) {
        if (!buf_push(out, OPCODE_EXIT)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
    }

    *out_flags = flags;
    return 0;
}

int main(int argc, char **argv) {
    if (argc < 3) {
        fprintf(stderr, "Usage: %s <input.bxlang> <output.bx>\n", argv[0]);
        return 1;
    }
    const char *inpath = argv[1];
    const char *outpath = argv[2];

    size_t src_len;
    char *src = read_file(inpath, &src_len);
    if (!src) {
        fprintf(stderr, "Failed to read input file: %s\n", inpath);
        return 2;
    }

    Buffer code;
    char err[256];
    unsigned char flags = 0;
    int rc = compile_source(src, &code, err, sizeof(err), &flags);
    if (rc != 0) {
        fprintf(stderr, "Compile error: %s\n", err);
        free(src);
        return 3;
    }

    FILE *fo = fopen(outpath, "wb");
    if (!fo) { fprintf(stderr, "Failed to open output: %s\n", outpath); free(src); buf_free(&code); return 4; }

    /* header: magic 'BEXE', version=1, flags byte, codeLen (4 bytes LE), 6 bytes pad to 16 */
    unsigned char magic[4] = { 'B','E','X','E' };
    fwrite(magic,1,4,fo);
    fputc(1, fo);           /* version */
    fputc((int)flags, fo);  /* flags */
    write_u32_le(fo, (uint32_t)code.len);
    unsigned char pad[6] = {0,0,0,0,0,0};
    fwrite(pad,1,6,fo);

    if (fwrite(code.data,1,code.len,fo) != code.len) { fprintf(stderr, "Write error\n"); fclose(fo); free(src); buf_free(&code); return 5; }
    fclose(fo);

    printf("Wrote %s (code bytes: %zu) flags=0x%02X\n", outpath, code.len, flags);

    free(src);
    buf_free(&code);
    return 0;
}
