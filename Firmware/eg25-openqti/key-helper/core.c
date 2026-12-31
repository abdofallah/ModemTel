#include "core.h"

#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define INDICATION 4
#define RECEIVED_START 8
#define STATE_ORIGINATING 1
#define STATE_RINGING 2
#define STATE_ESTABLISHED 3
#define STATE_ON_HOLD 6
#define STATE_DISCONNECTING 8
#define STATE_HANGUP 9

struct text {
    char *to;
    size_t size;
    size_t used;
};

__attribute__((format(printf, 2, 3))) static void append(struct text *t, const char *format, ...)
{
    if (t->used + 1 >= t->size) return;
    va_list arguments;
    va_start(arguments, format);
    int n = vsnprintf(t->to + t->used, t->size - t->used, format, arguments);
    va_end(arguments);
    if (n > 0) t->used = t->used + (size_t)n < t->size ? t->used + (size_t)n : t->size - 1;
}

static void wipe(void *data, size_t length)
{
    volatile uint8_t *p = data;
    while (length-- > 0) *p++ = 0;
}

static unsigned int read16(const uint8_t *p) { return (unsigned int)(p[0] | p[1] << 8); }

unsigned int message_id(const uint8_t *m, size_t length) { return length >= 7 ? read16(m + 3) : 0; }

static const uint8_t *find_value(const uint8_t *m, size_t length, unsigned int wanted, size_t *size)
{
    size_t at = 7;
    while (at + 3 <= length) {
        *size = read16(m + at + 1);
        if (at + 3 + *size > length) return NULL;
        if (m[at] == wanted) return m + at + 3;
        at += 3 + *size;
    }
    return NULL;
}

int read_result(const uint8_t *m, size_t length)
{
    size_t size;
    const uint8_t *value = find_value(m, length, 0x02, &size);
    if (!value || size < 4) return -1;
    return read16(value) == 0 ? 0 : (int)read16(value + 2) + 1;
}

int read_imei(const uint8_t *m, size_t length, char imei[17])
{
    size_t size;
    const uint8_t *value = find_value(m, length, 0x11, &size);
    if (read_result(m, length) != 0 || !value || size < 14 || size > 16) return -1;
    for (size_t i = 0; i < size; i++)
        if (value[i] < '0' || value[i] > '9') return -1;
    memcpy(imei, value, size);
    imei[size] = 0;
    return 0;
}

void keys_init(struct keys *k, uint64_t run)
{
    memset(k, 0, sizeof(*k));
    snprintf(k->run, sizeof(k->run), "%016llx", (unsigned long long)run);
    k->last_other = -1;
}

void keys_forget(struct keys *k)
{
    if (k->key_count > 0) k->overflow = k->last_number;
    wipe(k->calls, sizeof(k->calls));
    wipe(k->keys, sizeof(k->keys));
    k->call_count = k->key_count = 0;
}

static void remove_call(struct keys *k, int index)
{
    uint32_t serial = k->calls[index].serial;
    int kept = 0;
    for (int i = 0; i < k->key_count; i++)
        if (k->keys[i].serial != serial) k->keys[kept++] = k->keys[i];
    wipe(k->keys + kept, (size_t)(k->key_count - kept) * sizeof(k->keys[0]));
    k->key_count = kept;
    memmove(k->calls + index, k->calls + index + 1, (size_t)(k->call_count - index - 1) * sizeof(k->calls[0]));
    k->call_count--;
}

void keys_expire(struct keys *k, int64_t now)
{
    for (int i = k->call_count - 1; i >= 0; i--)
        if (k->calls[i].ended_at >= 0 && now - k->calls[i].ended_at >= KEEP_ENDED_MS) remove_call(k, i);
}

static struct call *find_call(struct keys *k, int id)
{
    for (int i = k->call_count - 1; i >= 0; i--)
        if (k->calls[i].id == id) return &k->calls[i];
    return NULL;
}

static struct call *add_call(struct keys *k, int id, int state, int is_known)
{
    if (k->call_count == MAX_CALLS) {
        int oldest = 0;
        for (int i = MAX_CALLS - 1; i >= 0; i--)
            if (k->calls[i].ended_at >= 0) oldest = i;
        remove_call(k, oldest);
    }
    struct call *c = &k->calls[k->call_count++];
    *c = (struct call){++k->last_serial, id, state, is_known, -1, -1};
    return c;
}

static int is_running(int state) { return state == STATE_ESTABLISHED || state == STATE_ON_HOLD; }

static int is_new(int state) { return state == STATE_ORIGINATING || state == STATE_RINGING; }

static int is_over(int state) { return state == STATE_DISCONNECTING || state == STATE_HANGUP; }

static void change_call(struct keys *k, int id, int state, int64_t now)
{
    struct call *c = find_call(k, id);
    if (is_over(state)) {
        if (!c) return;
        c->state = state;
        if (c->ended_at < 0) c->ended_at = now;
        return;
    }
    if (!c || c->ended_at >= 0 || (is_new(state) && (c->answered_at >= 0 || !c->is_known))) {
        if (c && c->ended_at < 0) c->ended_at = now;
        c = add_call(k, id, state, !is_running(state));
    }
    c->state = state;
    if (is_running(state) && c->answered_at < 0) c->answered_at = now;
}

static void count_other(struct keys *k, int event)
{
    k->others++;
    k->last_other = event;
}

static void read_calls(struct keys *k, const uint8_t *m, size_t length, int64_t now)
{
    size_t size;
    const uint8_t *value = find_value(m, length, 0x01, &size);
    if (!value || size < 1 || size != 1 + (size_t)value[0] * 7) {
        count_other(k, -2);
        return;
    }
    if (value[0] == 0) {
        for (int i = 0; i < k->call_count; i++)
            if (k->calls[i].ended_at < 0) k->calls[i].ended_at = now;
    }
    for (int i = 0; i < value[0]; i++) change_call(k, value[1 + i * 7], value[2 + i * 7], now);
}

static char read_digit(uint8_t value)
{
    if (value >= '0' && value <= '9') return (char)value;
    if (value == '*' || value == '#' || (value >= 'A' && value <= 'D')) return (char)value;
    return value >= 'a' && value <= 'd' ? (char)(value - 'a' + 'A') : 0;
}

static void read_key(struct keys *k, const uint8_t *m, size_t length, int64_t now)
{
    size_t size;
    const uint8_t *value = find_value(m, length, 0x01, &size);
    if (!value || size < 3 || size != 3 + (size_t)value[2]) {
        count_other(k, -1);
        return;
    }
    int event = value[1];
    if (event == 1 || event == 3 || event == 9) return;
    char digit = event == RECEIVED_START && value[2] == 1 ? read_digit(value[3]) : 0;
    if (!digit) {
        count_other(k, event);
        return;
    }

    struct call *c = find_call(k, value[0]);
    if (!c) c = add_call(k, value[0], STATE_ESTABLISHED, 0);
    uint32_t serial = c->serial;
    if (k->key_count == MAX_KEYS) {
        k->overflow = k->keys[0].number;
        memmove(k->keys, k->keys + 1, (MAX_KEYS - 1) * sizeof(k->keys[0]));
        k->key_count--;
    }
    k->keys[k->key_count++] = (struct key){++k->last_number, serial, now, digit};
}

void keys_message(struct keys *k, const uint8_t *m, size_t length, int64_t now)
{
    keys_expire(k, now);
    unsigned int id = message_id(m, length);
    if (id == 0 || m[0] != INDICATION) return;
    if (id == KEY_EVENT) read_key(k, m, length, now);
    if (id == CALL_EVENT) read_calls(k, m, length, now);
}

int keys_has_new(const struct keys *k, const struct request *r)
{
    if (strcmp(r->run, k->run) != 0) return 1;
    return k->key_count > 0 && k->keys[k->key_count - 1].number > r->after;
}

static long long ago(int64_t at, int64_t now) { return at < 0 ? -1 : (long long)(now - at); }

size_t keys_reply(struct keys *k, const struct request *r, int64_t now, int64_t waited, char *to, size_t size)
{
    struct text t = {to, size, 0};
    keys_expire(k, now);
    uint32_t after = strcmp(r->run, k->run) == 0 ? r->after : 0;
    append(&t, "keys version=" VERSION " run=%s service=%d step=%d problem=%d code=%d tries=%u imei=%s waited=%lld last=%u overflow=%u others=%u other=%d\n", k->run, k->is_registered,
        k->step, k->problem, k->code, k->tries, k->imei[0] ? k->imei : "none", (long long)waited, k->last_number, k->overflow, k->others, k->last_other);
    for (int i = 0; i < k->call_count; i++) {
        const struct call *c = &k->calls[i];
        append(&t, "call=%u known=%d answered=%lld ended=%lld\n", c->serial, c->is_known, ago(c->answered_at, now), ago(c->ended_at, now));
    }
    for (int i = 0; r->with_keys && i < k->key_count; i++) {
        const struct key *key = &k->keys[i];
        if (key->number > after) append(&t, "key=%u call=%u age=%lld digit=%c\n", key->number, key->serial, (long long)(now - key->at), key->digit);
    }
    append(&t, "end\n");
    return t.used;
}

int parse_request(const char *text, struct request *r)
{
    int read = 0;
    memset(r, 0, sizeof(*r));
    if (strcmp(text, "info") == 0) return 0;
    r->with_keys = 1;
    if (sscanf(text, "read run=%16[0-9a-f] after=%u wait=%d%n", r->run, &r->after, &r->wait_ms, &read) != 3 || text[read] != 0) return -1;
    return r->wait_ms >= 0 && r->wait_ms <= 20000 ? 0 : -1;
}
