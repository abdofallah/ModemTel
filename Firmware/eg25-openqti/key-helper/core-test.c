#include "core.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <windows.h>

static int bad;
static struct keys k;
static char reply[MAX_REPLY];

static void check(int condition, const char *what)
{
    if (condition) return;
    bad++;
    printf("FAIL %s\n%s\n", what, reply);
}

static void key(int call, int event, const char *digits, int64_t now)
{
    uint8_t m[64] = {4, 0, 0, 0x2B, 0};
    size_t n = strlen(digits);
    const uint8_t head[] = {(uint8_t)(11 + n), 0, 1, (uint8_t)(3 + n), 0, (uint8_t)call, (uint8_t)event, (uint8_t)n};
    memcpy(m + 5, head, sizeof(head));
    memcpy(m + 13, digits, n);
    const uint8_t rest[] = {0x12, 2, 0, 9, 0};
    memcpy(m + 13 + n, rest, sizeof(rest));
    keys_message(&k, m, 18 + n, now);
}

static void call(int id, int state, int64_t now)
{
    const uint8_t m[] = {4, 0, 0, 0x2E, 0, 11, 0, 1, 8, 0, 1, (uint8_t)id, (uint8_t)state, 2, 2, 4, 0, 0};
    keys_message(&k, m, sizeof(m), now);
}

static const char *digits(uint32_t after, uint32_t serial, int64_t now)
{
    static char found[MAX_KEYS + 1];
    struct request r = {.after = after, .with_keys = 1};
    strcpy(r.run, k.run);
    keys_reply(&k, &r, now, 0, reply, sizeof(reply));
    int count = 0;
    for (const char *line = reply; (line = strstr(line, "\nkey=")); line++) {
        unsigned int number, owner;
        long long age;
        char digit;
        if (sscanf(line, "\nkey=%u call=%u age=%lld digit=%c", &number, &owner, &age, &digit) == 4 && (serial == 0 || owner == serial)) found[count++] = digit;
    }
    found[count] = 0;
    check(strcmp(reply + strlen(reply) - 4, "end\n") == 0, "reply is complete");
    return found;
}

static void start_call(int64_t now)
{
    call(1, 2, now);
    call(1, 2, now + 5);
    call(1, 3, now + 1000);
}

static int run_tests(void)
{
    keys_init(&k, 0x1234);
    start_call(0);
    for (const char *d = "45655"; *d; d++) {
        const char one[] = {*d, 0};
        key(1, 8, one, 2000 + (d - "") % 7);
        key(1, 9, one, 2050);
    }
    check(strcmp(digits(0, 1, 3000), "45655") == 0, "every key once, the same digit twice");
    check(strcmp(digits(3, 1, 3000), "55") == 0, "read on from a number");
    check(strstr(reply, "call=1 known=1 answered=2000 ended=-1\n") != NULL, "call line");
    check(strstr(reply, " service=0 step=0 problem=0 code=0 tries=0 imei=none ") != NULL, "head line");
    key(1, 1, "1", 3100);
    key(1, 3, "1", 3200);
    check(strcmp(digits(5, 0, 3300), "") == 0 && k.others == 0, "own keys are not reported");
    for (int event = 0; event < 256; event++)
        if (event != 8 && event != 1 && event != 3 && event != 9) key(1, event, "7", 3300);
    check(strcmp(digits(5, 0, 3300), "") == 0 && k.others == 252 && k.last_other == 255, "unknown events are counted, not reported");
    key(1, 8, "78", 3300);
    key(1, 8, "", 3300);
    key(1, 8, "x", 3300);
    check(strcmp(digits(5, 0, 3300), "") == 0 && k.others == 255, "another number of digits is not guessed");
    key(1, 8, "*", 3300); key(1, 8, "#", 3300); key(1, 8, "a", 3300); key(1, 8, "D", 3300);
    check(strcmp(digits(5, 0, 3300), "*#AD") == 0, "all key names");

    call(1, 9, 4000);
    check(strcmp(digits(0, 1, 4100), "45655*#AD") == 0 && strstr(reply, "ended=100\n"), "just ended");
    call(1, 2, 4200);
    call(1, 3, 4300);
    key(1, 8, "9", 4400);
    check(strcmp(digits(0, 2, 4500), "9") == 0 && strcmp(digits(0, 1, 4500), "45655*#AD") == 0, "the same call id again is a new call");
    check(strcmp(digits(0, 0, 7001), "9") == 0 && strstr(reply, "call=1 ") == NULL, "keys of an ended call are gone");
    for (int i = k.key_count; i < MAX_KEYS; i++) check(k.keys[i].digit == 0, "removed keys are wiped");

    call(1, 2, 8000);
    call(1, 3, 8100);
    check(strstr((digits(0, 0, 8200), reply), "call=3 known=1") != NULL, "a new call without the end of the last one");
    call(1, 6, 8300);
    call(1, 3, 8400);
    call(1, 5, 8450);
    call(1, 3, 8460);
    check(k.last_serial == 3, "another state in the middle stays the same call");
    key(1, 8, "8", 8470);
    keys_forget(&k);
    check(strcmp(digits(0, 0, 8500), "") == 0 && k.call_count == 0 && k.overflow == k.last_number, "forget");
    key(1, 8, "2", 9000);
    check(strstr((digits(0, 0, 9100), reply), "call=4 known=0 answered=-1") != NULL, "a call that was already running");
    keys_forget(&k);
    call(1, 3, 9200);
    check(strstr((digits(0, 0, 9300), reply), "call=5 known=0") != NULL, "a call first seen after the answer");

    for (int i = 0; i < 300; i++) key(1, 8, "3", 9400);
    check(strlen(digits(0, 0, 9500)) == MAX_KEYS && k.overflow == k.last_number - MAX_KEYS, "the oldest keys are dropped and this is reported");
    check(strlen(reply) < MAX_REPLY - 100, "a full reply fits");
    for (int i = 0; i < 20; i++) call(10 + i, 3, 9600);
    check(k.call_count == MAX_CALLS, "number of calls is limited");
    const uint8_t none[] = {4, 0, 0, 0x2E, 0, 4, 0, 1, 1, 0, 0};
    keys_message(&k, none, sizeof(none), 9700);
    keys_expire(&k, 20000);
    check(k.call_count == 0 && k.key_count == 0, "no call left");

    struct request r;
    check(parse_request("info", &r) == 0 && !r.with_keys, "info");
    check(parse_request("read run=0 after=5 wait=8000", &r) == 0 && r.after == 5 && r.wait_ms == 8000, "read");
    check(parse_request("read run=0 after=5 wait=8000 x", &r) != 0 && parse_request("read run=0 after=5 wait=99999", &r) != 0 && parse_request("", &r) != 0, "bad requests");
    parse_request("read run=0 after=5 wait=1", &r);
    check(keys_has_new(&k, &r), "another run answers at once");

    char imei[17] = "";
    const uint8_t ids[] = {2, 1, 0, 0x25, 0, 28, 0, 2, 4, 0, 0, 0, 0, 0, 0x10, 1, 0, '0', 0x11, 15, 0, '1','2','3','4','5','6','7','8','9','0','1','2','3','4','5'};
    check(read_imei(ids, sizeof(ids), imei) == 0 && strcmp(imei, "123456789012345") == 0, "IMEI");
    check(read_imei(ids, sizeof(ids) - 1, imei) != 0, "short IMEI message");
    const uint8_t refused[] = {2, 1, 0, 3, 0, 7, 0, 2, 4, 0, 1, 0, 0x30, 0};
    check(read_result(refused, sizeof(refused)) == 0x31, "refused");

    srand(7);
    for (int i = 0; i < 1000000; i++) {
        uint8_t m[40] = {4, 0, 0, (uint8_t)(i % 2 ? 0x2B : 0x2E), 0, 0, 0, 1, (uint8_t)(i % 2 ? 4 : 8), 0};
        for (int n = 10; n < 40; n++) m[n] = (uint8_t)(rand() % (i % 3 ? 12 : 256));
        for (int n = 0; n < rand() % 3; n++) m[rand() % 40] = (uint8_t)rand();
        keys_message(&k, m, (size_t)rand() % 41, 20000 + i);
        read_imei(m, (size_t)rand() % 41, imei);
        if (i % 50 == 0) digits(0, 0, 20000 + i);
    }
    puts(bad ? "failed" : "core ok");
    return bad != 0;
}

static int serve(void)
{
    char line[256];
    LARGE_INTEGER frequency, count;
    QueryPerformanceFrequency(&frequency);
    QueryPerformanceCounter(&count);
    keys_init(&k, ((uint64_t)GetCurrentProcessId() << 32) ^ (uint64_t)count.QuadPart);
    k.is_registered = 1;
    setvbuf(stdout, NULL, _IONBF, 0);
    while (fgets(line, sizeof(line), stdin)) {
        line[strcspn(line, "\r\n")] = 0;
        QueryPerformanceCounter(&count);
        int64_t now = count.QuadPart * 1000 / frequency.QuadPart;
        struct request r;
        if (strncmp(line, "imei ", 5) == 0) snprintf(k.imei, sizeof(k.imei), "%s", line + 5);
        else if (strncmp(line, "service ", 8) == 0) k.is_registered = atoi(line + 8);
        else if (strncmp(line, "message ", 8) == 0) {
            uint8_t m[120];
            size_t n = 0;
            unsigned int value;
            for (const char *p = line + 8; n < sizeof(m) && sscanf(p, "%2x", &value) == 1; p += 2) m[n++] = (uint8_t)value;
            keys_message(&k, m, n, now);
        } else if (parse_request(line, &r) == 0) {
            if (r.wait_ms > 0 && !keys_has_new(&k, &r)) {
                puts("wait");
                continue;
            }
            size_t n = keys_reply(&k, &r, now, 0, reply, sizeof(reply));
            fwrite(reply, 1, n, stdout);
        } else return 1;
    }
    return 0;
}

int main(int argc, char **argv)
{
    return argc > 1 && strcmp(argv[1], "serve") == 0 ? serve() : run_tests();
}
