/* aavm: plays Å-machine stories (.aastory), the Dialog compiler's own
   target, over Glk. Written for Intfic from the Å-machine 1.1
   specification, and checked against its reference engine, both at
   github.com/Dialog-IF/aamachine; the details the specification leaves out
   are the engine's. See LICENSE for whose that is.

   Where the two differ this follows the specification: the last object can
   be detached from its parent, and a digit in a split dictionary word is a
   character.

   The memory areas are always a full 65536 words, however few the story asks
   for, so that no 16-bit index can leave them, whatever a damaged story or
   saved game holds. Reads of the story's chunks are checked. */

#include <setjmp.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include "glk.h"
#include "glkstart.h"

typedef uint8_t u8;
typedef uint16_t u16;
typedef uint32_t u32;

enum { AUTO, NOSPACE, NBSP, PENDING, SPACE, LINE, PAR };
enum { HEAPFULL = 0x4001, AUXFULL, EXPECTOBJ, EXPECTBOUND, LTSFULL = 0x4006, IOSTATE };

#define NIL 0x3f00
#define UNUSED 0x3f3f
#define WORDS 0x10000
#define SLACK 1024
#define MAXDIVS 1024
#define MAXUNDO 200
#define MAXINPUT 256

#define TAG(v) ((v) & 0xe000)
#define IS_REF(v) (TAG(v) == 0x8000)
#define IS_PAIR(v) (TAG(v) == 0xc000)
#define IS_EXT(v) ((v) >= 0xe000)
#define IS_NUM(v) ((v) >= 0x4000 && (v) < 0x8000)
#define IS_CHAR(v) (((v) & 0xff00) == 0x3e00)
#define IS_DICT(v) ((v) >= 0x2000 && (v) < 0x3e00)
#define HEAD_OF(v) ((u16)(0x8000 | ((v) & 0x1fff)))
#define TAIL_OF(v) ((u16)(0x8000 | (((v) + 1) & 0x1fff)))

/* ---- The story ---- */

typedef struct { const u8 *p; u32 n; } chunk;

static u8 *story;
static u32 storylen;
static char *starterror;
static u32 seed;
static chunk head, code, dict, init, lang, look, maps, tags, urls, writ;

static u32 b8(const chunk *c, u32 at) { return at < c->n ? c->p[at] : 0; }
static u32 b16(const chunk *c, u32 at) { return b8(c, at) << 8 | b8(c, at + 1); }
static u32 b24(const chunk *c, u32 at) { return b16(c, at) << 8 | b8(c, at + 2); }
static u32 b32(const chunk *c, u32 at) { return b16(c, at) << 16 | b16(c, at + 2); }

static int find_chunk(const u8 *data, u32 len, const char *name, chunk *out)
{
    chunk all = { data, len };
    u32 pos = 12;
    while (pos + 8 <= len) {
        u32 size = b32(&all, pos + 4);
        if (size > len - pos - 8) return 0;
        if (!memcmp(data + pos, name, 4)) {
            out->p = data + pos + 8;
            out->n = size;
            return 1;
        }
        pos += 8 + size + (size & 1);
    }
    return 0;
}

static int version(int major, int minor)
{
    return head.p[0] > major || (head.p[0] == major && head.p[1] >= minor);
}

/* ---- The machine ---- */

static u16 *heap, *aux, *ram;
static u32 heapsz, auxsz, ramsz;
static u16 reg[64];
static u32 inst, cont;
static u32 top, env, cho, sim, auxp, trl, sta, stc;
static u32 nob, ltb, ltt, tmp;
static u8 cwl, spc;
static u16 divs[MAXDIVS];
static int ndivs, nspan, nlink, instatus, upper, tracing;
static u32 extchars, escboundary, escbits, stopchars, nobefore, noafter;
static u32 rng;
static jmp_buf restart;

static void out_fatal(const char *format, ...);

static void runtime_error(int error) { longjmp(restart, error); }

static u32 fetch(void)
{
    if (inst >= code.n) out_fatal("The story ran off the end of its code.");
    return code.p[inst++];
}

static u32 fword(void) { u32 v = fetch(); return v << 8 | fetch(); }

static u16 *envslot(u32 n) { return &heap[(u16)(env + 4 + (n & 0x3f))]; }

static u32 fvalue(void)
{
    u32 v = fetch();
    if (v >= 0xc0) return *envslot(v);
    if (v >= 0x80) return reg[v & 0x3f];
    return v << 8 | fetch();
}

static u32 findex(void)
{
    u32 v = fetch();
    return v >= 0xc0 ? (v & 0x3f) << 8 | fetch() : v;
}

static u32 fcode(void)
{
    u32 v = fetch();
    if (v == 0) return 0;
    if (v < 0x40) return inst + v;
    if (v < 0x80) {
        v = (v & 0x3f) << 8 | fetch();
        return v & 0x2000 ? inst + v - 0x4000 : inst + v;
    }
    v = (v & 0x7f) << 8 | fetch();
    return v << 8 | fetch();
}

static u32 fstring(void)
{
    u32 v = fetch();
    if (v < 0x80) return v << 1;
    if (v < 0xc0) return ((v & 0x3f) << 8 | fetch()) << head.p[3];
    v = (v & 0x3f) << 8 | fetch();
    v = v << 8 | fetch();
    return v << head.p[3];
}

static u32 deref(u32 v)
{
    while (IS_REF(v)) {
        u32 t = heap[v & 0x1fff];
        if (!t) return v;
        v = t;
    }
    return v;
}

static void fail(void)
{
    inst = (u32)heap[(u16)(cho + 4)] << 16 | heap[(u16)(cho + 5)];
}

/* Room for n more words on the heap; where they start. */
static u32 claim(int n)
{
    u32 at = top;
    top += n;
    if (top > env || top > cho) runtime_error(HEAPFULL);
    return at;
}

static u32 pair(u32 first, u32 rest)
{
    u32 at = claim(2);
    heap[at] = first;
    heap[at + 1] = rest;
    return 0xc000 | at;
}

static void bind(u32 ref, u32 v)
{
    aux[--trl] = ref & 0x1fff;
    heap[ref & 0x1fff] = v;
}

static int unify(u32 a, u32 b)
{
    for (;;) {
        a = deref(a);
        b = deref(b);
        if (IS_REF(a) || IS_REF(b)) {
            if (trl <= auxp) runtime_error(AUXFULL);
            if (IS_REF(a) && IS_REF(b)) {
                if (a < b) bind(b, a);
                else if (a > b) bind(a, b);
            }
            else if (IS_REF(a)) bind(a, b);
            else bind(b, a);
            return 1;
        }
        if (IS_EXT(a) || IS_EXT(b)) {
            if (IS_EXT(a)) a = heap[a & 0x1fff];
            if (IS_EXT(b)) b = heap[b & 0x1fff];
        }
        else if (a == b) return 1;
        else if (IS_PAIR(a) && IS_PAIR(b)) {
            if (!unify(HEAD_OF(a), HEAD_OF(b))) return 0;
            a = TAIL_OF(a);
            b = TAIL_OF(b);
        }
        else return 0;
    }
}

static int would_unify(u32 a, u32 b)
{
    for (;;) {
        a = deref(a);
        b = deref(b);
        if (IS_REF(a) || IS_REF(b)) return 1;
        if (IS_EXT(a) || IS_EXT(b)) {
            if (IS_EXT(a)) a = heap[a & 0x1fff];
            if (IS_EXT(b)) b = heap[b & 0x1fff];
        }
        else if (a == b) return 1;
        else if (IS_PAIR(a) && IS_PAIR(b)) {
            if (!would_unify(HEAD_OF(a), HEAD_OF(b))) return 0;
            a = TAIL_OF(a);
            b = TAIL_OF(b);
        }
        else return 0;
    }
}

static u16 *destination(u32 dest) { return dest & 0x40 ? envslot(dest) : &reg[dest & 0x3f]; }

static void store(u32 dest, u32 v)
{
    if (dest & 0x80) { if (!unify(*destination(dest), v)) fail(); }
    else *destination(dest) = v;
}

static void push_choice(u32 narg, u32 next)
{
    int at = (int)(env < cho ? env : cho) - 9 - (int)narg;
    if (at < (int)top) runtime_error(HEAPFULL);
    heap[at] = env;
    heap[at + 1] = sim;
    heap[at + 2] = cont >> 16;
    heap[at + 3] = cont;
    heap[at + 4] = next >> 16;
    heap[at + 5] = next;
    heap[at + 6] = cho;
    heap[at + 7] = top;
    heap[at + 8] = trl;
    for (u32 i = 0; i < narg; i++) heap[at + 9 + i] = reg[i & 0x3f];
    cho = at;
}

/* Everything back to how the choice frame has it, but for CHO. */
static void retry(u32 narg)
{
    for (u32 i = 0; i < narg; i++) reg[i & 0x3f] = heap[(u16)(cho + 9 + i)];
    while (trl < heap[(u16)(cho + 8)]) heap[aux[trl++]] = 0;
    top = heap[(u16)(cho + 7)];
    cont = (u32)heap[(u16)(cho + 2)] << 16 | heap[(u16)(cho + 3)];
    sim = heap[(u16)(cho + 1)];
    env = heap[cho];
}

static void make_part(int literal, u32 arg, u32 at)
{
    if (literal) heap[at] = arg;
    else if (arg & 0x80) heap[at] = *destination(arg);
    else {
        heap[at] = 0;
        store(arg, 0x8000 | at);
    }
}

static void make_pair(int literal, u32 a1, u32 a2, u32 a3)
{
    u32 at, whole = 0;
    if (a3 & 0x80) {
        whole = deref(*destination(a3));
        if (IS_PAIR(whole)) {
            if (!literal) store(a1, HEAD_OF(whole));
            else if (!unify(a1, HEAD_OF(whole))) fail();
            store(a2, TAIL_OF(whole));
            return;
        }
        if (!IS_REF(whole)) { fail(); return; }
    }
    at = claim(2);
    make_part(literal, a1, at);
    make_part(0, a2, at + 1);
    if (a3 & 0x80) unify(whole, 0xc000 | at);
    else store(a3, 0xc000 | at);
}

/* A value is laid out flat, last part first, on the aux heap and in
   long-term storage alike; put is where a word of it goes. */
static void put_aux(u32 v)
{
    if (auxp >= trl) runtime_error(AUXFULL);
    aux[auxp++] = v;
}

static void put_longterm(u32 v)
{
    if (tmp >= ramsz) runtime_error(LTSFULL);
    ram[tmp++] = v;
}

static void flatten(u32 v, void (*put)(u32), int bound)
{
    v = deref(v);
    if (IS_EXT(v)) {
        flatten(heap[(v & 0x1fff) + 1], put, bound);
        flatten(heap[v & 0x1fff], put, bound);
        v = 0x8100;
    }
    else if (IS_PAIR(v)) {
        u32 count = 0;
        for (;;) {
            flatten(HEAD_OF(v), put, bound);
            count++;
            v = deref(TAIL_OF(v));
            if (v == NIL) { v = 0xc000 | count; break; }
            if (!IS_PAIR(v)) {
                flatten(v, put, bound);
                v = 0xe000 | count;
                break;
            }
        }
    }
    else if (IS_REF(v)) {
        if (bound) runtime_error(EXPECTBOUND);
        v = 0x8000;
    }
    put(v);
}

/* And back, reading down from *at. */
static u32 rebuild(const u16 *from, u32 *at)
{
    u32 v, where;
    *at = (u16)(*at - 1);
    v = from[*at];
    if (v == 0x8000) {
        where = claim(1);
        heap[where] = 0;
        return 0x8000 | where;
    }
    if (v == 0x8100) {
        where = claim(2);
        heap[where] = rebuild(from, at);
        heap[where + 1] = rebuild(from, at);
        return 0xe000 | where;
    }
    if (v >= 0xc000) {
        u32 count = v & 0x1fff;
        v = v & 0x2000 ? rebuild(from, at) : NIL;
        while (count--) {
            where = claim(2);
            heap[where] = rebuild(from, at);
            heap[where + 1] = v;
            v = 0xc000 | where;
        }
    }
    return v;
}

static u32 pop_list(void)
{
    u32 list = NIL, v;
    while ((v = rebuild(aux, &auxp))) list = pair(v, list);
    return list;
}

static u32 field_at(u32 field, u32 obj)
{
    obj = deref(obj);
    if (obj > nob) runtime_error(EXPECTOBJ);
    return (u16)(ram[obj] + field);
}

static u32 read_field(u32 field, u32 obj)
{
    obj = deref(obj);
    return obj > nob ? 0 : ram[(u16)(ram[obj] + field)];
}

static void unlink_object(u32 at, u32 next, u32 key)
{
    u32 tail;
    if (!key || key >= 0x2000) return;
    tail = ram[field_at(next, key)];
    while (ram[at]) {
        if (ram[at] == key) { ram[at] = tail; return; }
        at = field_at(next, ram[at]);
    }
}

static void set_parent(u32 obj, u32 parent)
{
    u32 old;
    if (parent && (!obj || obj >= 0x2000 || parent >= 0x2000)) runtime_error(EXPECTOBJ);
    if (!obj || obj >= 0x2000) return;
    if ((old = ram[field_at(0, obj)])) unlink_object(field_at(1, old), 2, obj);
    ram[field_at(0, obj)] = parent;
    if (parent) {
        ram[field_at(2, obj)] = ram[field_at(1, parent)];
        ram[field_at(1, parent)] = obj;
    }
}

static void clear_longterm(u32 at)
{
    u32 v = ram[at], size;
    if (!(v & 0x8000)) return;
    ram[at] = 0;
    v &= 0x7fff;
    size = ram[v];
    if (size > ltt) return;
    for (u32 i = v; i < ltt - size; i++) ram[i] = ram[(u16)(i + size)];
    ltt -= size;
    while (v < ltt && ram[v]) {
        ram[ram[v + 1]] -= size;
        v += ram[v];
    }
}

static void store_longterm(u32 at, u32 v)
{
    clear_longterm(at);
    v = deref(v);
    if (v < 0x8000) { ram[at] = v; return; }
    tmp = ltt + 2;
    if (tmp > ramsz) runtime_error(LTSFULL);
    flatten(v, put_longterm, 1);
    ram[at] = 0x8000 | ltt;
    ram[ltt] = tmp - ltt;
    ram[ltt + 1] = at;
    ltt = tmp;
}

/* The reference engine's generator, so that a seed plays the same here. */
static u32 dice(void)
{
    u32 high = rng >> 16, low = rng & 0xffff;
    rng = ((0x15a * low + 0x4e35 * high) << 16) + 0x4e35 * low + 1;
    return rng >> 16 & 0x7fff;
}

/* ---- Text ---- */

typedef struct { u32 *p; int n, room; } text;

static void add(text *t, u32 c)
{
    if (t->n == t->room) {
        t->room = t->room ? t->room * 2 : 256;
        t->p = realloc(t->p, t->room * sizeof(u32));
        if (!t->p) out_fatal("Out of memory.");
    }
    t->p[t->n++] = c;
}

static void add_ascii(text *t, const char *s) { while (*s) add(t, (u8)*s++); }

/* A character of the story's own set, as Unicode. */
static void add_char(text *t, u32 c)
{
    if (upper) {
        if (c >= 'a' && c <= 'z') c ^= 0x20;
        else if (c >= 0x80) c = b8(&lang, extchars + 1 + (c & 0x7f) * 5 + 1);
        upper = 0;
    }
    if (c >= 0x80) {
        c &= 0x7f;
        if (c >= b8(&lang, extchars)) { add_ascii(t, "??"); return; }
        c = b24(&lang, extchars + 1 + c * 5 + 2);
        if (c >= 0x110000 || (c >= 0xd800 && c < 0xe000)) c = '?';
    }
    add(t, c);
}

static void add_dict(text *t, u32 word)
{
    u32 entry = 2 + word * 3, n = b8(&dict, entry), at = b16(&dict, entry + 1);
    for (u32 i = 0; i < n; i++) add_char(t, b8(&dict, at + i));
}

static int next_bit(u32 *at, u32 *bits, int *left)
{
    if (!*left) {
        if (*at >= writ.n) return -1;
        *bits = writ.p[(*at)++];
        *left = 8;
    }
    return *bits >> --*left & 1;
}

static void add_string(text *t, u32 at)
{
    u32 table = b16(&lang, 0), state = 0, bits = 0, c;
    int left = 0, bit;
    while ((bit = next_bit(&at, &bits, &left)) >= 0) {
        c = b8(&lang, table + state * 2 + bit);
        if (c == 0x80) return;
        if (c > 0x80) { state = c & 0x7f; continue; }
        state = 0;
        if (c != 0x5f) { add_char(t, c + 0x20); continue; }
        c = 0;
        for (u32 i = 0; i < escbits; i++) {
            if ((bit = next_bit(&at, &bits, &left)) < 0) return;
            c = c << 1 | bit;
        }
        if (!version(0, 4)) add_char(t, 0x80 + c);
        else if (c < escboundary) add_char(t, 0xa0 + c);
        else {
            add(t, ' ');
            add_dict(t, c - escboundary);
        }
    }
}

static void add_number(text *t, u32 n)
{
    char digits[12];
    snprintf(digits, sizeof digits, "%u", n);
    add_ascii(t, digits);
}

static void add_value(text *t, u32 v)
{
    v = deref(v);
    if (IS_EXT(v)) {
        for (int i = 0; i < 2; i++) {
            u32 part = heap[(v & 0x1fff) + i];
            if (part < NIL) { add_value(t, part); continue; }
            while (IS_PAIR(part)) {
                add_value(t, heap[part & 0x1fff]);
                part = heap[(part & 0x1fff) + 1];
            }
        }
        return;
    }
    if (IS_DICT(v)) { add_dict(t, v & 0x1fff); return; }
    if (IS_CHAR(v)) { add_char(t, v & 0xff); return; }
    upper = 0;
    if (IS_PAIR(v)) {
        const char *between = "[";
        while (IS_PAIR(v)) {
            add_ascii(t, between);
            add_value(t, HEAD_OF(v));
            between = " ";
            v = deref(TAIL_OF(v));
        }
        if (v != NIL) {
            add_ascii(t, " | ");
            add_value(t, v);
        }
        add(t, ']');
    }
    else if (IS_REF(v)) add(t, '$');
    else if (IS_NUM(v)) add_number(t, v & 0x3fff);
    else if (v >= NIL) add_ascii(t, "[]");
    else if (v) {
        add(t, '#');
        if (tags.n && v <= b16(&tags, 0))
            for (u32 at = b16(&tags, v * 2), c; (c = b8(&tags, at)); at++) add_char(t, c);
    }
}

/* ---- Output ---- */

/* The main window is a stream of text that Glk lays out. The top status area
   is laid out here into a grid of characters, in the boxes its divs make:
   one that floats takes a side of its parent, and the rest flows past it.
   An inline status area is not supported, which the story is told, and what
   is written to one is dropped. */

#define ROWS 24
#define COLUMNS 200

typedef struct { int bold, italic, fixed; } face;
typedef struct { int left, width, x, y, sideleft, sideright, sidebottom; } box;

static winid_t mainwin, statuswin;
static strid_t mainstr;
static frefid_t scriptref;
static strid_t scriptstr;
static int newlines, xpos, spaces;
static u32 cells[ROWS][COLUMNS];
static int columns, statusheight, nboxes;
static box boxes[32];
static face faces[256];
static int nfaces, oldstyle, glkstyle;

/* A property of a style class, in a buffer that the next call reuses, or
   null. Later ones override. */
static const char *property(u32 class, const char *key)
{
    static char value[128];
    const char *found = NULL;
    size_t keylen = strlen(key);
    u32 at;
    if (class >= b16(&look, 0)) return NULL;
    at = b16(&look, 2 + class * 2);
    while (b8(&look, at)) {
        size_t i = 0, n = 0;
        while (i < keylen && (b8(&look, at + i) | 0x20) == (u8)(key[i] | 0x20)) i++;
        if (i == keylen) {
            while (b8(&look, at + i) == ' ') i++;
            if (b8(&look, at + i) == ':') {
                i++;
                while (b8(&look, at + i) == ' ') i++;
                for (; b8(&look, at + i) && n < sizeof value - 1; i++) {
                    char c = b8(&look, at + i);
                    value[n++] = c >= 'A' && c <= 'Z' ? c | 0x20 : c;
                }
                value[n] = 0;
                found = value;
            }
        }
        while (b8(&look, at)) at++;
        at++;
    }
    return found;
}

/* A length in characters or lines: em and ch are one each. */
static int length(u32 class, const char *key, int whole, int otherwise)
{
    const char *s = property(class, key);
    char *end;
    double n;
    if (!s) return otherwise;
    n = strtod(s, &end);
    if (end == s || !(n >= 0)) return otherwise;
    while (*end == ' ') end++;
    if (*end == '%') n = n * whole / 100;
    else if (strncmp(end, "em", 2) && strncmp(end, "ch", 2)) return otherwise;
    return n > 1000 ? 1000 : (int)n;
}

static void restyle(void)
{
    face f = nfaces ? faces[nfaces - 1] : (face){ 0 };
    int style;
    f.bold |= oldstyle & 2;
    f.italic |= oldstyle & 4;
    f.fixed |= oldstyle & 8;
    style = f.fixed ? style_Preformatted : f.bold ? style_Subheader : f.italic ? style_Emphasized : style_Normal;
    if (style != glkstyle) glk_set_style_stream(mainstr, glkstyle = style);
}

static void enter_face(u32 class)
{
    face f = nfaces ? faces[nfaces - 1] : (face){ 0 };
    const char *s;
    if ((s = property(class, "font-weight"))) f.bold = !strncmp(s, "bold", 4) || atoi(s) >= 600;
    if ((s = property(class, "font-style"))) f.italic = !strncmp(s, "italic", 6) || !strncmp(s, "oblique", 7);
    if ((s = property(class, "font-family"))) f.fixed = strstr(s, "monospace") || strstr(s, "courier");
    oldstyle = 0;
    if (nfaces < 256) faces[nfaces++] = f;
    restyle();
}

static void leave_face(void)
{
    if (nfaces) nfaces--;
    oldstyle = 0;
    restyle();
}

/* The columns a box has on its current row. */
static void row_span(const box *b, int *from, int *to)
{
    int beside = b->y <= b->sidebottom;
    *from = beside ? b->sideleft : b->left;
    *to = beside ? b->sideright : b->left + b->width;
}

static void status_line(void)
{
    box *b = &boxes[nboxes - 1];
    if (b->x) { b->y++; b->x = 0; }
}

static void status_char(u32 c)
{
    box *b = &boxes[nboxes - 1];
    int from, to;
    row_span(b, &from, &to);
    if (from + b->x >= to) {
        /* Take the word that did not fit to the next row. */
        int row = b->y, start = to;
        if (c == ' ') { status_line(); return; }
        while (start > from && row < ROWS && cells[row][start - 1] != ' ') start--;
        if (start == from) start = to;
        b->y++;
        b->x = 0;
        for (; start < to && row < ROWS; start++) {
            u32 moved = cells[row][start];
            cells[row][start] = ' ';
            status_char(moved);
        }
        row_span(b, &from, &to);
        if (from + b->x >= to) return;
    }
    if (b->y < ROWS) cells[b->y][from + b->x] = c;
    b->x++;
}

static void raw(u32 c) { glk_put_char_stream_uni(mainstr, c); }

/* Bring the text to a new line with n blank ones before it. */
static void blank_lines(int n)
{
    while (newlines < n + 1) {
        raw('\n');
        newlines++;
    }
    xpos = spaces = 0;
}

static void out_char(u32 c)
{
    if (instatus) { if (instatus == 1) status_char(c); return; }
    if (c == ' ') { spaces++; return; }
    for (; spaces; spaces--) if (xpos) { raw(' '); xpos++; }
    raw(c);
    xpos++;
    newlines = 0;
}

static void out_flush(void)
{
    for (; spaces; spaces--) if (xpos) { raw(' '); xpos++; newlines = 0; }
}

static void out_text(text *t)
{
    for (int i = 0; i < t->n; i++) out_char(t->p[i]);
    free(t->p);
}

static void out_ascii(const char *s) { while (*s) out_char((u8)*s++); }

static void out_spaces(int n)
{
    int most = columns - 1;
    if (n > most) n = most;
    if (instatus) { while (n-- > 0) out_char(' '); return; }
    out_flush();
    while (n-- > 0) { raw(' '); xpos++; newlines = 0; }
}

static void out_line(int blank)
{
    if (instatus == 1) status_line();
    else if (!instatus) blank_lines(blank);
}

static void out_enter_div(u32 class)
{
    if (instatus == 1) {
        box *parent = &boxes[nboxes - 1], *b = parent + 1;
        const char *side;
        int from, to, width;
        if (nboxes == 32) out_fatal("The story's status area has too many boxes inside each other.");
        side = property(class, "float");
        side = !side ? "" : !strncmp(side, "right", 5) ? "right" : !strncmp(side, "left", 4) ? "left" : "";
        if (!*side) status_line();
        row_span(parent, &from, &to);
        width = length(class, "width", parent->width, *side ? 20 : to - from);
        if (width > to - from) width = to - from;
        if (*side) {
            int rows = length(class, "height", ROWS, 1);
            if (parent->y > parent->sidebottom) {
                parent->sideleft = parent->left;
                parent->sideright = parent->left + parent->width;
            }
            *b = (box){ *side == 'r' ? to - width : from, width, 0, parent->y, 0, 0, -1 };
            if (*side == 'r') parent->sideright = to - width;
            else parent->sideleft = from + width;
            if (parent->y + rows - 1 > parent->sidebottom) parent->sidebottom = parent->y + rows - 1;
        }
        else *b = (box){ from, width, 0, parent->y, 0, 0, -1 };
        nboxes++;
        return;
    }
    if (instatus) return;
    blank_lines(length(class, "margin-top", 0, 0));
    enter_face(class);
}

static void out_leave_div(u32 class)
{
    if (instatus == 1) {
        const char *side = property(class, "float");
        if (nboxes < 2) return;
        status_line();
        nboxes--;
        if (!side || (strncmp(side, "right", 5) && strncmp(side, "left", 4))) {
            boxes[nboxes - 1].y = boxes[nboxes].y;
            boxes[nboxes - 1].x = 0;
        }
        return;
    }
    if (instatus) return;
    blank_lines(length(class, "margin-bottom", 0, 0));
    leave_face();
}

static void out_enter_status(u32 area, u32 class)
{
    out_line(0);
    instatus = area == 0 ? 1 : 2;
    if (instatus != 1) return;
    for (int y = 0; y < ROWS; y++) for (int x = 0; x < COLUMNS; x++) cells[y][x] = ' ';
    statusheight = length(class, "height", ROWS, 0);
    boxes[0] = (box){ 0, columns, 0, 0, 0, 0, -1 };
    nboxes = 1;
}

static void clear_status(void)
{
    if (statuswin) glk_window_close(statuswin, NULL);
    statuswin = NULL;
}

static void out_leave_status(void)
{
    int was = instatus, rows = 0;
    instatus = 0;
    if (was != 1) return;
    for (int y = 0; y < ROWS; y++)
        for (int x = 0; x < columns; x++) if (cells[y][x] != ' ') rows = y + 1;
    if (statusheight > rows) rows = statusheight;
    if (rows > ROWS) rows = ROWS;
    if (!rows) { clear_status(); return; }
    if (statuswin) glk_window_set_arrangement(glk_window_get_parent(statuswin), winmethod_Above | winmethod_Fixed, rows, statuswin);
    else statuswin = glk_window_open(mainwin, winmethod_Above | winmethod_Fixed, rows, wintype_TextGrid, 2);
    if (!statuswin) return;
    glk_window_clear(statuswin);
    for (int y = 0; y < rows; y++) {
        int n = columns;
        while (n && cells[y][n - 1] == ' ') n--;
        glk_window_move_cursor(statuswin, 0, y);
        glk_put_buffer_stream_uni(glk_window_get_stream(statuswin), cells[y], n);
    }
}

static void out_leave_all(void)
{
    instatus = 0;
    out_line(0);
    nfaces = oldstyle = 0;
    restyle();
    nspan = nlink = ndivs = 0;
}

static void out_clear(int everything)
{
    glk_window_clear(mainwin);
    newlines = 1;
    xpos = spaces = 0;
    if (everything) clear_status();
}

/* The end of the story: said in its window, where it will be read. */
static void out_fatal(const char *format, ...)
{
    char message[300];
    va_list args;
    va_start(args, format);
    vsnprintf(message, sizeof message, format, args);
    va_end(args);
    if (!mainwin) {
        mainwin = glk_window_open(0, 0, 0, wintype_TextBuffer, 1);
        mainstr = glk_window_get_stream(mainwin);
    }
    instatus = 0;
    blank_lines(0);
    out_ascii(message);
    glk_exit();
}

static int script_on(void)
{
    if (scriptstr) return 1;
    scriptref = glk_fileref_create_by_prompt(fileusage_Transcript | fileusage_TextMode, filemode_WriteAppend, 0);
    if (!scriptref) return 0;
    scriptstr = glk_stream_open_file_uni(scriptref, filemode_WriteAppend, 0);
    glk_fileref_destroy(scriptref);
    if (!scriptstr) return 0;
    glk_window_set_echo_stream(mainwin, scriptstr);
    return 1;
}

static void script_off(void)
{
    if (scriptstr) glk_stream_close(scriptstr, NULL);
    scriptstr = NULL;
}

/* What a resource says in place of the picture or sound that it is. */
static void out_resource(u32 id)
{
    text t = { 0 };
    if (id >= b16(&urls, 0)) return;
    add(&t, '[');
    add_string(&t, b24(&urls, b16(&urls, 2 + id * 2)) << head.p[3]);
    add(&t, ']');
    if (t.n > 2) out_text(&t);
    else free(t.p);
}

/* The space that is due before something is printed. */
static void space_before(int automatic)
{
    if (spc == PENDING || spc == NBSP || (automatic && spc == AUTO)) out_char(' ');
}

static void print_string(int before, int after)
{
    text t = { 0 };
    u32 at = fstring();
    space_before(before);
    add_string(&t, at);
    out_text(&t);
    spc = after;
}

static int listed(u32 at, u32 c)
{
    for (u32 v; at && (v = b8(&lang, at)); at++) if (v == c) return 1;
    return 0;
}

static void print_value(u32 v)
{
    text t = { 0 };
    int quiet = IS_CHAR(v) && listed(nobefore, v & 0xff);
    space_before(!quiet);
    add_value(&t, v);
    out_text(&t);
    spc = IS_CHAR(v) && listed(noafter, v & 0xff) ? NOSPACE : AUTO;
}

static void trace(void)
{
    text t = { 0 }, args = { 0 };
    u32 name = fstring(), pattern = fstring(), file = fstring(), line = fword();
    int next = 0, was = upper;
    if (!tracing || instatus) return;
    upper = 0;
    add_string(&t, name);
    add(&t, '(');
    add_string(&args, pattern);
    for (int i = 0; i < args.n; i++) {
        if (args.p[i] == '$') add_value(&t, reg[next++ & 0x3f]);
        else add(&t, args.p[i]);
    }
    free(args.p);
    add_ascii(&t, ") ");
    add_string(&t, file);
    add(&t, ':');
    add_number(&t, line);
    blank_lines(0);
    out_text(&t);
    blank_lines(0);
    upper = was;
}

/* ---- Words ---- */

static u32 find_word(const u8 *chars, u32 n)
{
    u32 start = 0, end = b16(&dict, 0);
    while (start < end) {
        u32 mid = (start + end) / 2, length = b8(&dict, 2 + mid * 3), at = b16(&dict, 3 + mid * 3), i = 0;
        int diff = 0;
        while (i < n && i < length && !(diff = (int)chars[i] - (int)b8(&dict, at + i))) i++;
        if (!diff) diff = (int)n - (int)length;
        if (!diff) return 0x2000 | mid;
        if (diff < 0) end = mid;
        else start = mid + 1;
    }
    return 0;
}

static u32 letter(u32 c) { return c >= '0' && c <= '9' ? 0x4000 | (c - '0') : 0x3e00 | c; }

static u32 parse_word(const u8 *chars, u32 n)
{
    u32 decoder = b16(&lang, 4), state = 0, v, i, all = n, ending = NIL;
    if (n > 1 && (v = find_word(chars, n))) return v;
    for (i = v = 0; i < n && chars[i] >= '0' && chars[i] <= '9'; i++) {
        v = v * 10 + chars[i] - '0';
        if (v > 0x3fff) break;
    }
    if (i == n) return 0x4000 | v;
    if (n == 1) return 0x3e00 | chars[0];
    for (;;) {
        u32 step = b8(&lang, decoder + state++);
        if (step == 0) {
            for (n = all, v = NIL; n; ) v = pair(letter(chars[--n]), v);
            return (pair(v, NIL) & 0x1fff) | 0xe000;
        }
        if (step == 1) {
            if (!(v = find_word(chars, n))) continue;
            for (i = all; i > n; ) ending = pair(letter(chars[--i]), ending);
            return (pair(v, ending) & 0x1fff) | 0xe000;
        }
        v = b8(&lang, decoder + state++);
        if (n > 2 && chars[n - 1] == step) { n--; state = v; }
    }
}

/* The letters of a list of words run together, or -1 where they can't be. */
static int join(u32 list, u8 *out, int n)
{
    do {
        u32 v = deref(heap[list & 0x1fff]);
        if (IS_EXT(v)) {
            u32 part = heap[v & 0x1fff];
            n = join(IS_PAIR(part) ? part : v, out, n);
            if (n < 0) return -1;
        }
        else if (IS_NUM(v)) {
            char digits[8];
            snprintf(digits, sizeof digits, "%u", v & 0x3fff);
            for (char *s = digits; *s; s++) { if (n == MAXINPUT) return -1; out[n++] = *s; }
        }
        else if (IS_CHAR(v)) {
            v &= 0xff;
            if (v <= 0x20 || listed(stopchars, v) || n == MAXINPUT) return -1;
            out[n++] = v;
        }
        else if (IS_DICT(v)) {
            u32 entry = 2 + (v & 0x1fff) * 3, count = b8(&dict, entry), at = b16(&dict, entry + 1);
            for (u32 i = 0; i < count; i++) { if (n == MAXINPUT) return -1; out[n++] = b8(&dict, at + i); }
        }
        else return -1;
        list = deref(heap[(list & 0x1fff) + 1]);
    } while (IS_PAIR(list));
    return list == NIL ? n : -1;
}

static u32 split_dict(u32 word, u32 list)
{
    u32 entry = 2 + (word & 0x1fff) * 3, n = b8(&dict, entry), at = b16(&dict, entry + 1);
    while (n--) list = pair(0x3e00 | b8(&dict, at + n), list);
    return list;
}

/* Puts the objects a word may mean on the aux heap. False when it may mean
   any, which is when the story has to look at them all. */
static int word_map(u32 number, u32 word)
{
    u32 map = b16(&maps, 2 + number * 2), start = 0, end = b16(&maps, map);
    while (start < end) {
        u32 mid = (start + end) / 2, key = b16(&maps, map + 2 + mid * 4), at, o;
        if (key > word) { end = mid; continue; }
        if (key < word) { start = mid + 1; continue; }
        at = b16(&maps, map + 4 + mid * 4);
        if (!at) return 0;
        if (at >= 0xe000) { put_aux(at & 0x1fff); return 1; }
        while ((o = b8(&maps, at++))) {
            if (o >= 0xe0) o = (o & 0x1f) << 8 | b8(&maps, at++);
            put_aux(o);
        }
        return 1;
    }
    return 1;
}

/* ---- Input ---- */

/* A typed character in the story's own set, in lower case; 0 for one that is
   not in it. */
static u32 typed(u32 c)
{
    if (c >= 'A' && c <= 'Z') return c ^ 0x20;
    if (c < 0x80) return c;
    for (u32 i = 0; i < b8(&lang, extchars); i++)
        if (b24(&lang, extchars + 1 + i * 5 + 2) == c) return b8(&lang, extchars + 1 + i * 5);
    return 0;
}

static u32 read_line(void)
{
    u32 typedin[MAXINPUT], n, list = NIL;
    u8 chars[MAXINPUT];
    event_t event;
    space_before(1);
    out_flush();
    glk_request_line_event_uni(mainwin, typedin, MAXINPUT, 0);
    do glk_select(&event); while (event.type != evtype_LineInput);
    n = event.val1;
    newlines = 1;
    xpos = spaces = 0;
    spc = LINE;
    for (u32 i = 0; i < n; i++) if (!(chars[i] = typed(typedin[i]))) chars[i] = '?';
    /* From the end, since the list is built from there. */
    while (n) {
        u32 end = n;
        if (chars[n - 1] == ' ') { n--; continue; }
        if (listed(stopchars, chars[n - 1])) n--;
        else while (n && chars[n - 1] != ' ' && !listed(stopchars, chars[n - 1])) n--;
        list = pair(parse_word(chars + n, end - n), list);
    }
    return list;
}

static u32 read_key(void)
{
    space_before(1);
    out_flush();
    for (;;) {
        event_t event;
        u32 c;
        glk_request_char_event_uni(mainwin);
        do glk_select(&event); while (event.type != evtype_CharInput);
        switch (event.val1) {
        case keycode_Return: c = 13; break;
        case keycode_Delete: c = 8; break;
        case keycode_Up: c = 16; break;
        case keycode_Down: c = 17; break;
        case keycode_Left: c = 18; break;
        case keycode_Right: c = 19; break;
        default: c = event.val1 >= 0x20 && event.val1 < 0x110000 ? typed(event.val1) : 0;
        }
        if (!c || c == 0x7f) continue;
        spc = SPACE;
        return letter(c);
    }
}

/* ---- State ---- */

/* All of memory as a saved game lays it out, with what is not in use marked
   so, and then as the difference from how it began, with runs of nothing
   counted. */
typedef struct { u8 *data; u32 n; u8 *regs; u32 nregs; } state;

static u8 *beginning, *scratch;
static u32 memorysize;
static state undos[MAXUNDO];
static int nundos, pruned;

static u8 *put16(u8 *p, u32 v) { p[0] = v >> 8; p[1] = v; return p + 2; }
static u8 *put32(u8 *p, u32 v) { return put16(put16(p, v >> 16), v); }

static void memory_out(u8 *p)
{
    p = put16(put16(put16(p, nob), ltb), ltt);
    for (u32 i = 0; i < ramsz; i++) p = put16(p, i < ltt ? ram[i] : UNUSED);
    for (u32 i = 0; i < auxsz; i++) p = put16(p, i < auxp || i >= trl ? aux[i] : UNUSED);
    for (u32 i = 0; i < heapsz; i++) p = put16(p, i < top || i >= env || i >= cho ? heap[i] : UNUSED);
}

static void memory_in(const u8 *p)
{
#define NEXT (p += 2, (u32)p[-2] << 8 | p[-1])
    nob = NEXT;
    ltb = NEXT;
    ltt = NEXT;
    for (u32 i = 0; i < ramsz; i++) ram[i] = NEXT;
    for (u32 i = 0; i < auxsz; i++) aux[i] = NEXT;
    for (u32 i = 0; i < heapsz; i++) heap[i] = NEXT;
#undef NEXT
}

static void drop(state *s)
{
    free(s->data);
    free(s->regs);
    memset(s, 0, sizeof *s);
}

static state capture(u32 resume)
{
    state s = { malloc(memorysize * 2), 0, malloc(156 + ndivs * 2), 156 + ndivs * 2 };
    u8 *p = s.regs;
    if (!s.data || !s.regs) out_fatal("Out of memory.");
    memory_out(scratch);
    for (u32 i = 0; i < memorysize; ) {
        u32 run = 0;
        if (scratch[i] != beginning[i]) { s.data[s.n++] = scratch[i] ^ beginning[i]; i++; continue; }
        while (run < 256 && i < memorysize && scratch[i] == beginning[i]) { run++; i++; }
        s.data[s.n++] = 0;
        s.data[s.n++] = run - 1;
    }
    s.data = realloc(s.data, s.n);
    for (int i = 0; i < 64; i++) p = put16(p, reg[i]);
    p = put32(put32(p, resume), cont);
    p = put16(put16(put16(put16(p, top), env), cho), sim);
    p = put16(put16(put16(put16(p, auxp), trl), sta), stc);
    *p++ = cwl;
    *p++ = spc;
    p = put16(p, ndivs);
    for (int i = 0; i < ndivs; i++) p = put16(p, divs[i]);
    return s;
}

/* False, with nothing changed, when it is not a whole state. */
static int resume(const u8 *data, u32 n, const u8 *regs, u32 nregs)
{
    chunk r = { regs, nregs };
    u32 at = 0, count = b16(&r, 154);
    if (nregs < 156 || count > MAXDIVS || nregs < 156 + count * 2) return 0;
    for (u32 i = 0; i < n; i++) {
        u32 run = 1;
        if (!data[i]) {
            if (++i == n) return 0;
            run = data[i] + 1;
            if (run > memorysize - at) return 0;
            memcpy(scratch + at, beginning + at, run);
        }
        else if (at == memorysize) return 0;
        else scratch[at] = beginning[at] ^ data[i];
        at += run;
    }
    if (at != memorysize) return 0;
    out_leave_all();
    memory_in(scratch);
    for (int i = 0; i < 64; i++) reg[i] = b16(&r, i * 2);
    inst = b32(&r, 128);
    cont = b32(&r, 132);
    top = b16(&r, 136);
    env = b16(&r, 138);
    cho = b16(&r, 140);
    sim = b16(&r, 142);
    auxp = b16(&r, 144);
    trl = b16(&r, 146);
    sta = b16(&r, 148);
    stc = b16(&r, 150);
    cwl = b8(&r, 152);
    spc = b8(&r, 153);
    upper = 0;
    for (u32 i = 0; i < count; i++) out_enter_div(divs[ndivs++] = b16(&r, 156 + i * 2));
    return 1;
}

static void forget_undo(void)
{
    while (nundos) drop(&undos[--nundos]);
    pruned = 0;
}

static void save_undo(u32 at)
{
    if (nundos == MAXUNDO) {
        drop(&undos[0]);
        memmove(undos, undos + 1, --nundos * sizeof *undos);
        pruned = 1;
    }
    undos[nundos++] = capture(at);
}

static void undo(void)
{
    if (nundos) {
        state s = undos[--nundos];
        resume(s.data, s.n, s.regs, s.nregs);
        drop(&s);
    }
    /* None were ever kept, or the oldest has been let go: the story tells
       these apart by whether this fails. */
    else if (!pruned) fail();
}

static void put_chunk(strid_t file, const char *name, const u8 *data, u32 n)
{
    u8 header[8];
    memcpy(header, name, 4);
    put32(header + 4, n);
    glk_put_buffer_stream(file, (char *)header, 8);
    glk_put_buffer_stream(file, (char *)data, n);
    if (n & 1) glk_put_char_stream(file, 0);
}

static int save(u32 at)
{
    frefid_t ref = glk_fileref_create_by_prompt(fileusage_SavedGame | fileusage_BinaryMode, filemode_Write, 0);
    strid_t file;
    state s;
    u8 header[12];
    if (!ref) return 0;
    file = glk_stream_open_file(ref, filemode_Write, 0);
    glk_fileref_destroy(ref);
    if (!file) return 0;
    s = capture(at);
#define PADDED(n) (8 + (n) + ((n) & 1))
    memcpy(header, "FORM", 4);
    put32(header + 4, 4 + PADDED(head.n) + PADDED(s.n) + PADDED(s.nregs));
    memcpy(header + 8, "AASV", 4);
#undef PADDED
    glk_put_buffer_stream(file, (char *)header, 12);
    put_chunk(file, "HEAD", head.p, head.n);
    put_chunk(file, "DATA", s.data, s.n);
    put_chunk(file, "REGS", s.regs, s.nregs);
    glk_stream_close(file, NULL);
    drop(&s);
    return 1;
}

static u8 *read_all(strid_t file, u32 *n)
{
    u8 *data;
    glk_stream_set_position(file, 0, seekmode_End);
    *n = glk_stream_get_position(file);
    glk_stream_set_position(file, 0, seekmode_Start);
    data = malloc(*n + 1);
    if (data) *n = glk_get_buffer_stream(file, (char *)data, *n);
    return data;
}

static void restore(void)
{
    frefid_t ref = glk_fileref_create_by_prompt(fileusage_SavedGame | fileusage_BinaryMode, filemode_Read, 0);
    strid_t file = ref ? glk_stream_open_file(ref, filemode_Read, 0) : NULL;
    const char *wrong = NULL;
    if (ref) glk_fileref_destroy(ref);
    if (file) {
        chunk h, d, r;
        u32 n;
        u8 *data = read_all(file, &n);
        glk_stream_close(file, NULL);
        if (!data || n < 12 || memcmp(data, "FORM", 4) || memcmp(data + 8, "AASV", 4))
            wrong = "That file is not a saved game.";
        else if (!find_chunk(data, n, "HEAD", &h) || !find_chunk(data, n, "DATA", &d) || !find_chunk(data, n, "REGS", &r))
            wrong = "The saved game is damaged.";
        else if (h.n != head.n || memcmp(h.p, head.p, h.n))
            wrong = "The saved game is from another story, or another version of this one.";
        else if (!resume(d.p, d.n, r.p, r.n)) wrong = "The saved game is damaged.";
        else forget_undo();
        free(data);
    }
    if (wrong) {
        out_ascii(wrong);
        blank_lines(0);
    }
    /* What follows starts a line, whether or not it is what was saved. */
    spc = LINE;
}

static void clear_registers(u32 error)
{
    memset(reg, 0, sizeof reg);
    reg[0] = error;
    inst = 1;
    cont = top = auxp = sta = stc = 0;
    env = cho = heapsz;
    trl = auxsz;
    sim = 0xffff;
    cwl = 0;
    spc = LINE;
    upper = 0;
    rng = seed ? seed : (u32)time(NULL) * 2654435761u ^ (u32)clock();
}

static void begin_again(void)
{
    memory_in(beginning);
    clear_registers(0);
    forget_undo();
}

/* ---- The loop ---- */

static u32 vm_info(u32 what)
{
    u32 n = 0;
    switch (what) {
    case 0x00: for (u32 i = 0; i < heapsz; i++) n += heap[i] != UNUSED; break;
    case 0x01: for (u32 i = 0; i < auxsz; i++) n += aux[i] != UNUSED; break;
    case 0x02: for (u32 i = ltb; i < ramsz; i++) n += ram[i] != UNUSED; break;
    case 0x20: n = instatus == 1 ? boxes[nboxes - 1].width : columns; break;
    case 0x40: case 0x41: case 0x43: case 0x60: return 1;
    case 0x50: return scriptstr != NULL;
    /* Not links, styles, colour, alignment, or an inline status area. Bold
       and italic do go to Glk, but Lightspeed speaks them like the rest, and a
       story that asks may have a way of putting it in words. */
    default: break;
    }
    if (what > 0x7f) out_fatal("The story asked for %02x, which this interpreter doesn't know.", what);
    return what < 0x40 ? 0x4000 | (n > 0x3fff ? 0x3fff : n) : 0;
}

static void need_plain(void)
{
    if (instatus || nspan) runtime_error(IOSTATE);
}

static void extended(u32 op)
{
    switch (op) {
    case 0x00: out_flush(); glk_exit(); break;
    case 0x01: out_leave_all(); begin_again(); break;
    case 0x02: restore(); break;
    case 0x03: undo(); break;
    case 0x04: if (!cwl) { oldstyle = 0; restyle(); } break;
    case 0x05:
        if (cwl) break;
        space_before(1);
        for (int i = 0; i < 6; i++) out_char(head.p[6 + i]);
        spc = AUTO;
        break;
    case 0x06: case 0x07:
        if (cwl) break;
        need_plain();
        out_clear(op == 0x07);
        break;
    case 0x08: if (!script_on()) fail(); break;
    case 0x09: script_off(); break;
    case 0x0a: tracing = 1; break;
    case 0x0b: tracing = 0; break;
    case 0x0c: cwl++; break;
    case 0x0d: cwl--; break;
    case 0x0e: if (!cwl) upper = 1; break;
    case 0x0f: break;                                   /* clear_links */
    case 0x10: if (nspan) runtime_error(IOSTATE); break; /* clear_old */
    case 0x11: break;                                   /* clear_div */
    case 0x12:
        if (cwl) break;
        need_plain();
        clear_status();
        break;
    case 0x13: if (!cwl && spc < NBSP) spc = NBSP; break;
    default: out_fatal("The story uses instruction 70 %02x, which this interpreter doesn't know.", op);
    }
}

/* A link is only text here, but the machine counts how deep in them it is. */
static void enter_link(void)
{
    if (cwl) return;
    if (!nlink) {
        space_before(1);
        spc = NOSPACE;
    }
    nlink++;
    nspan++;
}

static void step(void)
{
    u32 op = fetch(), a1, a2, a3, v;
    int yes;

/* The tests: 3x jumps when it holds, 4x when it doesn't. */
#define BRANCH(condition) do { yes = (condition); if (yes == !(op & 0x40)) inst = v; } while (0)
#define FIRST ((op & 0x80) ? 0 : fvalue())
#define LITERAL ((op & 0x80) ? fetch() : fword())

    switch (op) {
    case 0x00: break;
    case 0x01: fail(); break;
    case 0x02: cont = fcode(); break;
    case 0x03: if (sim < 0x8000) cho = sim; inst = cont; break;
    case 0x04: inst = fcode(); break;
    case 0x05: sim = 0xffff; inst = fcode(); break;
    case 0x85: v = fcode(); cont = inst; sim = 0xffff; inst = v; break;
    case 0x06: sim = cho; inst = fcode(); break;
    case 0x86: v = fcode(); cont = inst; sim = cho; inst = v; break;
    case 0x07: if (sim >= 0x8000) sim = cho; inst = fcode(); break;
    case 0x87: if (sim >= 0x8000) sim = cho; break;
    case 0x08: case 0x88: {
        int at = (int)(env < cho ? env : cho) - 4 - (int)(op & 0x80 ? 0 : fetch());
        if (at < (int)top) runtime_error(HEAPFULL);
        heap[at] = env;
        heap[at + 1] = sim;
        heap[at + 2] = cont >> 16;
        heap[at + 3] = cont;
        env = at;
        break;
    }
    case 0x09:
        cont = (u32)heap[(u16)(env + 2)] << 16 | heap[(u16)(env + 3)];
        sim = heap[(u16)(env + 1)];
        env = heap[env];
        break;
    case 0x89:
        inst = (u32)heap[(u16)(env + 2)] << 16 | heap[(u16)(env + 3)];
        if (heap[(u16)(env + 1)] < 0x8000) cho = heap[(u16)(env + 1)];
        env = heap[env];
        break;
    case 0x0a: case 0x8a: a1 = op & 0x80 ? 0 : fetch(); push_choice(a1, fcode()); break;
    case 0x0b: case 0x8b:
        retry(op & 0x80 ? 0 : fetch());
        cho = heap[(u16)(cho + 6)];
        break;
    case 0x0c: case 0x8c:
        a1 = op & 0x80 ? 0 : fetch();
        v = fcode();
        heap[(u16)(cho + 4)] = v >> 16;
        heap[(u16)(cho + 5)] = v;
        retry(a1);
        break;
    case 0x0d: cho = heap[(u16)(cho + 6)]; break;
    case 0x0e: store(fetch(), cho); break;
    case 0x0f: cho = fvalue(); break;
    case 0x10: case 0x90: a1 = op & 0x80 ? fetch() : fvalue(); store(fetch(), a1); break;
    case 0x11:
        v = claim(1);
        heap[v] = 0;
        store(fetch(), 0x8000 | v);
        break;
    case 0x12: a1 = fetch(); a2 = fetch(); make_pair(0, a1, a2, fetch()); break;
    case 0x13: case 0x93: a1 = LITERAL; a2 = fetch(); make_pair(1, a1, a2, fetch()); break;
    case 0x14: flatten(fvalue(), put_aux, 0); break;
    case 0x94: put_aux(0); break;
    case 0x15: case 0x95: put_aux(LITERAL); break;
    case 0x16: v = rebuild(aux, &auxp); store(fetch(), v); break;
    case 0x17: v = pop_list(); store(fetch(), v); break;
    case 0x18:
        a1 = deref(fvalue());
        yes = 0;
        while (auxp && (v = aux[--auxp])) if (v == a1) yes = 1;
        if (!yes) fail();
        break;
    case 0x19:
        a2 = top;
        a1 = deref(fvalue());
        v = pop_list();
        for (; IS_PAIR(a1); a1 = deref(TAIL_OF(a1))) {
            u32 each = v;
            while (IS_PAIR(each) && !would_unify(HEAD_OF(each), HEAD_OF(a1))) each = deref(TAIL_OF(each));
            if (!IS_PAIR(each)) { fail(); break; }
        }
        top = a2;
        break;
    case 0x1b: {
        u32 end, at;
        a1 = deref(fvalue());
        end = deref(fvalue());
        v = NIL;
        if (a1 != end && IS_PAIR(a1)) {
            at = claim(2);
            v = 0xc000 | at;
            for (;;) {
                heap[at] = heap[a1 & 0x1fff];
                a1 = deref(TAIL_OF(a1));
                if (a1 == end || !IS_PAIR(a1)) break;
                a2 = claim(2);
                heap[at + 1] = 0xc000 | a2;
                at = a2;
            }
            heap[at + 1] = NIL;
        }
        store(fetch(), v);
        break;
    }
    case 0x1c: cho = stc; fail(); break;
    case 0x1d:
        if (auxp + 2 > trl) runtime_error(AUXFULL);
        aux[auxp++] = stc;
        aux[auxp++] = sta;
        sta = auxp;
        push_choice(0, fcode());
        stc = cho;
        break;
    case 0x1e:
        if (sta < 2) out_fatal("The story left something it was never in.");
        auxp = sta;
        sta = aux[--auxp];
        stc = aux[--auxp];
        break;
    case 0x1f:
        a1 = deref(fvalue());
        if (IS_DICT(a1)) v = split_dict(a1, NIL);
        else if (IS_CHAR(a1)) v = pair(a1, NIL);
        else if (IS_NUM(a1)) {
            a1 &= 0x3fff;
            v = NIL;
            do v = pair(0x4000 | a1 % 10, v); while (a1 /= 10);
        }
        else if (IS_EXT(a1)) {
            v = heap[a1 & 0x1fff];
            if (!IS_PAIR(v)) v = split_dict(v, heap[(a1 & 0x1fff) + 1]);
        }
        else { fail(); break; }
        store(fetch(), v);
        break;
    case 0x9f: {
        u8 chars[MAXINPUT];
        int n;
        a1 = deref(fvalue());
        if (!IS_PAIR(a1)) { fail(); break; }
        v = deref(HEAD_OF(a1));
        if (!IS_CHAR(v) || deref(TAIL_OF(a1)) != NIL) {
            if ((n = join(a1, chars, 0)) < 0) { fail(); break; }
            v = parse_word(chars, n);
        }
        store(fetch(), v);
        break;
    }

    case 0x20: case 0xa0: a1 = FIRST; v = read_field(findex(), a1); store(fetch(), v); break;
    case 0x21: case 0xa1:
        a1 = FIRST;
        a2 = findex();
        v = read_field(a2 >> 1, a1);
        store(fetch(), a2 & 1 ? v & 0xff : v >> 8);
        break;
    case 0x22: case 0xa2:
        a1 = FIRST;
        v = read_field(findex(), a1);
        if (v & 0x8000) {
            v &= 0x7fff;
            v += ram[v];
            v = rebuild(ram, &v);
        }
        if (v) store(fetch(), v);
        else fail();
        break;
    case 0x24: case 0xa4: a1 = FIRST; a2 = findex(); v = fvalue(); ram[field_at(a2, a1)] = v; break;
    case 0x25: case 0xa5:
        a1 = FIRST;
        a2 = findex();
        v = fvalue() & 0xff;
        a3 = field_at(a2 >> 1, a1);
        ram[a3] = a2 & 1 ? (ram[a3] & 0xff00) | v : (ram[a3] & 0xff) | v << 8;
        break;
    case 0x26: case 0xa6:
        a1 = deref(FIRST);
        a2 = findex();
        v = fvalue();
        if (a1 <= nob || v) store_longterm(field_at(a2, a1), v);
        break;
    case 0x28: case 0xa8: a1 = FIRST; a2 = findex(); ram[field_at(a2 >> 4, a1)] |= 0x8000 >> (a2 & 15); break;
    case 0x29: case 0xa9:
        a1 = deref(FIRST);
        a2 = findex();
        if (a1 <= nob) ram[field_at(a2 >> 4, a1)] &= ~(0x8000 >> (a2 & 15));
        break;
    case 0x2d: case 0xad:
        a1 = FIRST;
        a2 = findex();
        a3 = findex();
        v = deref(fvalue());
        unlink_object(field_at(a2, a1), a3, v);
        break;
    case 0x2e: case 0x2f: case 0xae: case 0xaf:
        a1 = op & 0x80 ? fetch() : deref(fvalue());
        a2 = op & 1 ? fetch() : deref(fvalue());
        set_parent(a1, a2);
        break;

    case 0x30: case 0xb0: case 0x40: case 0xc0:
        a1 = op & 0x80 ? 0 : fword();
        a2 = fvalue();
        v = fcode();
        BRANCH(a1 == a2);
        break;
    case 0x31: case 0x41: a1 = deref(fvalue()); v = fcode(); BRANCH(!IS_REF(a1)); break;
    case 0x32: case 0x42: a1 = deref(fvalue()); v = fcode(); BRANCH(a1 == NIL); break;
    case 0x33: case 0x43: a1 = deref(fvalue()); v = fcode(); BRANCH(IS_NUM(a1)); break;
    case 0x34: case 0x44: a1 = deref(fvalue()); v = fcode(); BRANCH(IS_PAIR(a1)); break;
    case 0x35: case 0x45: a1 = deref(fvalue()); v = fcode(); BRANCH(a1 < 0x2000); break;
    case 0x36: case 0x46: a1 = deref(fvalue()); v = fcode(); BRANCH(IS_EXT(a1) || (a1 >= 0x2000 && a1 < NIL)); break;
    case 0xb6: case 0xc6: a1 = deref(fvalue()); v = fcode(); BRANCH(IS_EXT(a1) && IS_PAIR(heap[a1 & 0x1fff])); break;
    case 0x37: case 0x47: a1 = fvalue(); a2 = fvalue(); v = fcode(); BRANCH(would_unify(a1, a2)); break;
    case 0x38: case 0x48:
        a1 = deref(fvalue());
        a2 = deref(fvalue());
        v = fcode();
        BRANCH(IS_NUM(a1) && IS_NUM(a2) && a1 > a2);
        break;
    case 0x39: case 0xb9: case 0x49: case 0xc9:
        a1 = LITERAL;
        a2 = deref(fvalue());
        v = fcode();
        BRANCH(a1 == a2);
        break;
    case 0x3a: case 0xba: case 0x4a: case 0xca: case 0x3d: case 0xbd: case 0x4d: case 0xcd:
        a1 = FIRST;
        a2 = findex();
        a3 = op & 1 ? fetch() : fvalue();
        v = fcode();
        BRANCH(read_field(a2, a1) == a3);
        break;
    case 0x3b: case 0xbb: case 0x4b: case 0xcb:
        a1 = FIRST;
        a2 = findex();
        v = fcode();
        BRANCH((read_field(a2 >> 4, a1) & 0x8000 >> (a2 & 15)) != 0);
        break;
    case 0x3c: case 0x4c: v = fcode(); BRANCH(cwl != 0); break;

    case 0x50: a1 = deref(fvalue()); a2 = deref(fvalue()); store(fetch(), (a1 + a2) & 0xffff); break;
    case 0xd0: a1 = deref(fvalue()); store(fetch(), (a1 + 1) & 0xffff); break;
    case 0x51: a1 = deref(fvalue()); a2 = deref(fvalue()); store(fetch(), (a1 - a2) & 0xffff); break;
    case 0xd1: a1 = deref(fvalue()); store(fetch(), (a1 - 1) & 0xffff); break;
    case 0x52: a1 = fetch(); store(fetch(), dice() % (a1 + 1)); break;
    case 0x58: case 0x59: case 0x5a: case 0x5b: case 0x5c: case 0x5d: case 0xd8: case 0xd9: {
        int x, y, r = -1;
        a1 = deref(fvalue());
        a2 = op & 0x80 ? 0x4001 : deref(fvalue());
        if (!IS_NUM(a1) || !IS_NUM(a2)) { fail(); break; }
        x = a1 & 0x3fff;
        y = a2 & 0x3fff;
        switch (op & 0x7f) {
        case 0x58: r = x + y; break;
        case 0x59: r = x - y; break;
        case 0x5a: if (y >= x) r = x + dice() % (y - x + 1); break;
        case 0x5b: r = x * y; break;
        case 0x5c: if (y) r = x / y; break;
        case 0x5d: if (y) r = x % y; break;
        }
        if (r < 0 || r > 0x3fff) fail();
        else store(fetch(), 0x4000 | r);
        break;
    }

    case 0x60: print_string(1, AUTO); break;
    case 0xe0: print_string(0, AUTO); break;
    case 0x61: print_string(1, NOSPACE); break;
    case 0xe1: print_string(0, NOSPACE); break;
    case 0x62: if (!cwl && spc < NOSPACE) spc = NOSPACE; break;
    case 0xe2: if (!cwl && spc < PENDING) spc = PENDING; break;
    case 0x63: if (!cwl && spc < LINE) { out_line(0); spc = LINE; } break;
    case 0xe3: if (!cwl && spc < PAR) { out_line(1); spc = PAR; } break;
    case 0x64:
        a1 = deref(fvalue());
        if (!cwl && IS_NUM(a1)) { out_spaces(a1 & 0x3fff); spc = SPACE; }
        break;
    case 0x65:
        a1 = deref(fvalue());
        if (cwl) flatten(a1, put_aux, 0);
        else print_value(a1);
        break;
    case 0x66:
        a1 = findex();
        if (cwl) break;
        if (nspan) runtime_error(IOSTATE);
        if (ndivs == MAXDIVS) out_fatal("The story has too many divs inside each other.");
        out_enter_div(a1);
        divs[ndivs++] = a1;
        spc = PAR;
        break;
    case 0xe6:
        if (cwl) break;
        if (!ndivs) out_fatal("The story left a div it was never in.");
        out_leave_div(divs[--ndivs]);
        spc = LINE;
        break;
    case 0x6f: case 0x67:
        a1 = op == 0x6f ? fetch() : 0;
        a2 = findex();
        if (op == 0x67 && version(1, 0)) { need_plain(); break; } /* set_body */
        if (cwl) break;
        need_plain();
        out_enter_status(a1, a2);
        spc = PAR;
        break;
    case 0xef: case 0xe7:
        if (cwl) break;
        out_leave_status();
        spc = PAR;
        break;
    case 0x68: case 0x69: fvalue(); enter_link(); break;
    case 0x6a: enter_link(); break;
    case 0xe8: case 0xe9: case 0xea: if (!cwl) { nlink--; nspan--; } break;
    case 0x6b:
        a1 = fetch();
        if (cwl) break;
        space_before(1);
        if (!instatus) { oldstyle |= a1; restyle(); }
        spc = SPACE;
        break;
    case 0xeb: a1 = fetch(); if (!cwl && !instatus) { oldstyle &= ~a1; restyle(); } break;
    case 0x6c:
        a1 = deref(fvalue());
        if (cwl) break;
        space_before(1);
        out_resource(a1 & 0x1fff);
        spc = AUTO;
        break;
    case 0xec: fvalue(); store(fetch(), 0); break;
    case 0x6d:
        a1 = deref(fvalue());
        a2 = deref(fvalue());
        /* A bar of characters would be read out one by one. */
        if (!cwl && IS_NUM(a1) && IS_NUM(a2)) {
            char bar[40];
            out_line(0);
            snprintf(bar, sizeof bar, "[%u of %u]", a1 & 0x3fff, a2 & 0x3fff);
            out_ascii(bar);
            out_line(0);
        }
        break;
    case 0x6e:
        a1 = findex();
        if (cwl) break;
        space_before(1);
        out_flush();
        if (!instatus) enter_face(a1);
        nspan++;
        spc = NOSPACE;
        break;
    case 0xee:
        if (cwl) break;
        if (!instatus) leave_face();
        nspan--;
        spc = AUTO;
        break;

    case 0x70: extended(fetch()); break;
    case 0x72: v = fcode(); need_plain(); if (!save(v)) fail(); break;
    case 0xf2: v = fcode(); need_plain(); save_undo(v); break;
    case 0x73: v = read_line(); store(fetch(), v); break;
    case 0xf3: v = read_key(); store(fetch(), v); break;
    case 0x74: v = vm_info(fetch()); store(fetch(), v); break;
    case 0x78: v = deref(fvalue()); reg[0x3f] = IS_EXT(v) ? heap[v & 0x1fff] : v; break;
    case 0x79: case 0xf9: a1 = LITERAL; v = fcode(); if (reg[0x3f] == a1) inst = v; break;
    case 0x7a: case 0xfa:
        a1 = LITERAL;
        a2 = fcode();
        a3 = fcode();
        if (reg[0x3f] > a1) inst = a2;
        else if (reg[0x3f] == a1) inst = a3;
        break;
    case 0x7b: case 0xfb: a1 = op & 0x80 ? fetch() : fvalue(); v = fcode(); if (reg[0x3f] > a1) inst = v; break;
    case 0x7c: a1 = findex(); v = fcode(); if (word_map(a1, reg[0x3f])) inst = v; break;
    case 0x7d: case 0xfd: a1 = LITERAL; a2 = LITERAL; v = fcode(); if (reg[0x3f] == a1 || reg[0x3f] == a2) inst = v; break;
    case 0x7f: trace(); break;
    default: out_fatal("The story uses instruction %02x, which this interpreter doesn't know.", op);
    }
}

/* ---- Starting ---- */

glkunix_argumentlist_t glkunix_arguments[] = {
    { "--seed", glkunix_arg_ValueFollows, "--seed N: draw the same random numbers every time." },
    { "", glkunix_arg_ValueFollows, "filename: The story to play." },
    { NULL, glkunix_arg_End, NULL }
};

int glkunix_startup_code(glkunix_startup_t *data)
{
    char *name = NULL;
    strid_t file;
    for (int i = 1; i < data->argc; i++) {
        if (!strcmp(data->argv[i], "--seed") && i + 1 < data->argc) seed = strtoul(data->argv[++i], NULL, 10);
        else name = data->argv[i];
    }
    if (!name) { starterror = "No story was named."; return TRUE; }
    file = glkunix_stream_open_pathname(name, FALSE, 0);
    if (!file) { starterror = "The story could not be opened."; return TRUE; }
    glkunix_set_base_file(name);
    story = read_all(file, &storylen);
    glk_stream_close(file, NULL);
    return TRUE;
}

static u16 *area(void)
{
    u16 *p = calloc(WORDS + SLACK, sizeof(u16));
    if (!p) out_fatal("Out of memory.");
    return p;
}

static void prepare(void)
{
    static const struct { const char *name; chunk *into; int needed; } chunks[] = {
        { "HEAD", &head, 1 }, { "CODE", &code, 1 }, { "DICT", &dict, 1 }, { "INIT", &init, 1 }, { "LANG", &lang, 1 },
        { "LOOK", &look, 1 }, { "MAPS", &maps, 1 }, { "WRIT", &writ, 1 }, { "TAGS", &tags, 0 }, { "URLS", &urls, 0 },
    };
    u32 last;
    u8 *p;
    if (starterror) out_fatal("%s", starterror);
    if (!story || storylen < 12 || memcmp(story, "FORM", 4) || memcmp(story + 8, "AAVM", 4))
        out_fatal("This is not an aastory file.");
    for (size_t i = 0; i < sizeof chunks / sizeof *chunks; i++)
        if (!find_chunk(story, storylen, chunks[i].name, chunks[i].into) && chunks[i].needed)
            out_fatal("The story is damaged: its %s chunk is missing.", chunks[i].name);
    if (head.n < 22 || head.p[2] != 2 || head.p[3] > 8) out_fatal("The story is damaged, or of a kind this interpreter can't play.");
    if (version(1, 2)) out_fatal("The story needs version %d.%d of the machine. This interpreter goes up to 1.1.", head.p[0], head.p[1]);

    heapsz = b16(&head, 16);
    auxsz = b16(&head, 18);
    ramsz = b16(&head, 20);
    heap = area();
    aux = area();
    ram = area();
    extchars = b16(&lang, 2);
    escbits = 7;
    stopchars = b16(&lang, 6);
    if (version(0, 4)) {
        u32 more = b8(&lang, extchars);
        escboundary = more > 32 ? more - 32 : 0;
        escbits = 0;
        last = escboundary + b16(&dict, 0);
        for (last = last ? last - 1 : 0; last; last >>= 1) escbits++;
        for (nobefore = stopchars; b8(&lang, nobefore); ) nobefore++;
        for (noafter = ++nobefore; b8(&lang, noafter); ) noafter++;
        noafter++;
    }

    /* How it begins: the INIT chunk, and the rest unused. */
    memorysize = (3 + ramsz + auxsz + heapsz) * 2;
    beginning = malloc(memorysize);
    scratch = malloc(memorysize);
    if (!beginning || !scratch) out_fatal("Out of memory.");
    for (p = beginning; p < beginning + memorysize; p++) *p = UNUSED & 0xff;
    memcpy(beginning, init.p, init.n < (3 + ramsz) * 2 ? init.n : (3 + ramsz) * 2);
    begin_again();
}

void glk_main(void)
{
    volatile int error;
    glui32 width = 80;
    mainwin = glk_window_open(0, 0, 0, wintype_TextBuffer, 1);
    if (!mainwin) return;
    mainstr = glk_window_get_stream(mainwin);
    newlines = 1;
    prepare();
    /* The main window may count its width another way than a grid does. */
    statuswin = glk_window_open(mainwin, winmethod_Above | winmethod_Fixed, 1, wintype_TextGrid, 2);
    if (statuswin) glk_window_get_size(statuswin, &width, NULL);
    clear_status();
    columns = width < 20 ? 20 : width > COLUMNS ? COLUMNS : (int)width;

    /* A runtime error starts the story again, with what went wrong for it
       to see. Memory is left as it was, and so is undo. */
    error = setjmp(restart);
    if (error) {
        if (instatus) out_leave_status();
        out_leave_all();
        clear_registers(error);
    }
    for (;;) step();
}
