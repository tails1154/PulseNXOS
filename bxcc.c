// bxcc.c  -- simple bxlang -> .bx compiler
// Build: gcc -std=c11 -O2 -o bxcc bxcc.c

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdint.h>
#include <ctype.h>

#define OPCODE_PUTCHAR 0x01
#define OPCODE_PRINT   0x02
#define OPCODE_EXIT    0xFF

// read whole file into memory
static char *read_file(const char *path, size_t *out_len) {
    FILE *f = fopen(path, "rb");
    if (!f) return NULL;
    fseek(f, 0, SEEK_END);
    long sz = ftell(f);
    fseek(f, 0, SEEK_SET);
    char *buf = malloc(sz + 1);
    if (!buf) { fclose(f); return NULL; }
    if (fread(buf, 1, sz, f) != (size_t)sz) { free(buf); fclose(f); return NULL; }
    buf[sz] = '\0';
    if (out_len) *out_len = (size_t)sz;
    fclose(f);
    return buf;
}

// write a 32-bit little-endian integer
static void write_u32_le(FILE *f, uint32_t v) {
    unsigned char b[4];
    b[0] = v & 0xFF;
    b[1] = (v >> 8) & 0xFF;
    b[2] = (v >> 16) & 0xFF;
    b[3] = (v >> 24) & 0xFF;
    fwrite(b,1,4,f);
}

// helper: skip whitespace and comments
static char *skip_ws_and_comments(char *p) {
    while (*p) {
        // whitespace
        if (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') { p++; continue; }
        // line comment
        if (p[0] == '/' && p[1] == '/') {
            p += 2;
            while (*p && *p != '\n') p++;
            continue;
        }
        break;
    }
    return p;
}

// parse an identifier (e.g., print, putchar, exit)
// returns pointer after id, writes id to buf (null terminated)
static char* parse_ident(char *p, char *buf, size_t bufsize) {
    p = skip_ws_and_comments(p);
    size_t i = 0;
    while (*p && (isalpha((unsigned char)*p) || *p == '_')) {
        if (i + 1 < bufsize) buf[i++] = *p;
        p++;
    }
    buf[i] = '\0';
    return p;
}

// parse a double-quoted string with escapes, output bytes into out vector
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
            else if (*p == '\\') ch = '\\';
            else if (*p == '"') ch = '"';
            else if (*p == 'r') ch = '\r';
            else {
                // unknown escape -> take literal
                ch = (unsigned char)*p;
            }
            if (*p) p++;
        } else {
            ch = (unsigned char)*p;
            p++;
        }
        if (len + 1 > cap) { cap *= 2; buf = realloc(buf, cap); if (!buf) return NULL; }
        buf[len++] = ch;
    }

    if (*p != '"') { free(buf); return NULL; } // unterminated
    p++; // skip closing "
    // return buffer (not null-terminated, out_len gives length)
    *out = buf;
    *out_len = len;
    return p;
}

// parse single-quoted char: 'A' or '\n'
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
        else if (*p == '\\') ch = '\\';
        else if (*p == '\'') ch = '\'';
        else ch = (unsigned char)*p;
        if (*p) p++;
    } else {
        ch = (unsigned char)*p;
        p++;
    }
    if (*p != '\'') return NULL; // require closing quote
    p++;
    *out_ch = ch;
    return p;
}

// expect a specific character after skipping whitespace/comments
static char* expect_char(char *p, char ch) {
    p = skip_ws_and_comments(p);
    if (*p != ch) return NULL;
    return p + 1;
}

// compiler main: generate code bytes in memory (vector)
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

// compile source into buffer, return 0 on success, non-zero error
static int compile_source(const char *src, Buffer *out, char *errbuf, size_t errlen) {
    char *p = (char*)src;
    buf_init(out);

    while (1) {
        p = skip_ws_and_comments(p);
        if (!*p) break;

        // parse identifier
        char ident[64];
        char *np = parse_ident(p, ident, sizeof(ident));
        if (ident[0] == '\0') {
            snprintf(errbuf, errlen, "Expected identifier at: %.20s", p);
            buf_free(out);
            return 1;
        }
        p = np;
        if (strcmp(ident, "print") == 0) {
            // parse string literal
            unsigned char *str = NULL;
            size_t str_len = 0;
            p = parse_string_literal(p, &str, &str_len);
            if (!p) { snprintf(errbuf, errlen, "Invalid string literal"); buf_free(out); return 2; }
            // expect ;
            p = skip_ws_and_comments(p);
            if (*p != ';') { free(str); snprintf(errbuf, errlen, "Expected ';' after print"); buf_free(out); return 3; }
            p++; // consume ;
            // emit opcode 0x02, bytes, 0x00 terminator
            if (!buf_push(out, OPCODE_PRINT)) { free(str); snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push_bytes(out, str, str_len)) { free(str); snprintf(errbuf, errlen, "OOM2"); buf_free(out); return 99; }
            if (!buf_push(out, 0x00)) { free(str); snprintf(errbuf, errlen, "OOM3"); buf_free(out); return 99; }
            free(str);
            continue;
        } else if (strcmp(ident, "putchar") == 0) {
            unsigned char ch;
            p = parse_char_literal(p, &ch);
            if (!p) { snprintf(errbuf, errlen, "Invalid char literal"); buf_free(out); return 4; }
            p = skip_ws_and_comments(p);
            if (*p != ';') { snprintf(errbuf, errlen, "Expected ';' after putchar"); buf_free(out); return 5; }
            p++; // consume ;
            if (!buf_push(out, OPCODE_PUTCHAR)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            if (!buf_push(out, ch)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            continue;
        } else if (strcmp(ident, "exit") == 0) {
            p = skip_ws_and_comments(p);
            if (*p != ';') { snprintf(errbuf, errlen, "Expected ';' after exit"); buf_free(out); return 6; }
            p++; // consume ;
            if (!buf_push(out, OPCODE_EXIT)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
            continue;
        } else {
            snprintf(errbuf, errlen, "Unknown identifier: %s", ident);
            buf_free(out);
            return 7;
        }
    }

    // ensure final instruction: exit; if not present, we can append exit.
    if (out->len == 0 || out->data[out->len - 1] != OPCODE_EXIT) {
        if (!buf_push(out, OPCODE_EXIT)) { snprintf(errbuf, errlen, "OOM"); buf_free(out); return 99; }
    }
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
    int rc = compile_source(src, &code, err, sizeof(err));
    if (rc != 0) {
        fprintf(stderr, "Compile error: %s\n", err);
        free(src);
        return 3;
    }

    // write .bx file
    FILE *fo = fopen(outpath, "wb");
    if (!fo) { fprintf(stderr, "Failed to open output: %s\n", outpath); free(src); buf_free(&code); return 4; }

    // header: magic 'BEXE' (0x42 0x45 0x58 0x45), version 1, reserved 0,
    // 4-byte code length little-endian, then 6 bytes padding to reach 16 bytes header.
    unsigned char magic[4] = { 'B', 'E', 'X', 'E' };
    fwrite(magic,1,4,fo);
    fputc(1, fo); // version
    fputc(0, fo); // reserved
    write_u32_le(fo, (uint32_t)code.len);
    unsigned char pad[6] = {0,0,0,0,0,0};
    fwrite(pad,1,6,fo);

    // code
    if (fwrite(code.data,1,code.len,fo) != code.len) { fprintf(stderr, "Write error\n"); fclose(fo); free(src); buf_free(&code); return 5; }
    fclose(fo);

    printf("Wrote %s (code bytes: %zu)\n", outpath, code.len);

    free(src);
    buf_free(&code);
    return 0;
}
