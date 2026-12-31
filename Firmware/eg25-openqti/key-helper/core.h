#ifndef CORE_H
#define CORE_H

#include <stddef.h>
#include <stdint.h>

#define VERSION "1.0.1"

#define REGISTER 0x0003
#define GET_IDS 0x0025
#define KEY_EVENT 0x002B
#define CALL_EVENT 0x002E

#define MAX_CALLS 8
#define MAX_KEYS 256
#define KEEP_ENDED_MS 3000
#define MAX_REPLY 16384

enum { STEP_SEARCH, STEP_SENT, STEP_REGISTERED };
enum { PROBLEM_NONE, PROBLEM_SOCKET, PROBLEM_NOT_FOUND, PROBLEM_SEND, PROBLEM_REFUSED, PROBLEM_NO_ANSWER, PROBLEM_RECEIVE, PROBLEM_CLOSED, PROBLEM_MOVED };

struct call {
    uint32_t serial;
    int id;
    int state;
    int is_known;
    int64_t answered_at;
    int64_t ended_at;
};

struct key {
    uint32_t number;
    uint32_t serial;
    int64_t at;
    char digit;
};

struct keys {
    char run[17];
    char imei[17];
    int is_registered;
    int step;
    int problem;
    int code;
    uint32_t tries;
    uint32_t last_number;
    uint32_t last_serial;
    uint32_t overflow;
    uint32_t others;
    int last_other;
    int call_count;
    int key_count;
    struct call calls[MAX_CALLS];
    struct key keys[MAX_KEYS];
};

struct request {
    char run[17];
    uint32_t after;
    int wait_ms;
    int with_keys;
};

void keys_init(struct keys *k, uint64_t run);
void keys_forget(struct keys *k);
void keys_expire(struct keys *k, int64_t now);
void keys_message(struct keys *k, const uint8_t *m, size_t length, int64_t now);
int keys_has_new(const struct keys *k, const struct request *r);
size_t keys_reply(struct keys *k, const struct request *r, int64_t now, int64_t waited, char *to, size_t size);

int parse_request(const char *text, struct request *r);
int read_result(const uint8_t *m, size_t length);
int read_imei(const uint8_t *m, size_t length, char imei[17]);
unsigned int message_id(const uint8_t *m, size_t length);

#endif
