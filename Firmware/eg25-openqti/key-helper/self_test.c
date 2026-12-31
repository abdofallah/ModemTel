#include "modem.h"

#include <errno.h>
#include <poll.h>
#include <pthread.h>
#include <signal.h>
#include <stdio.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <sys/wait.h>
#include <unistd.h>

static int passed, failed;
static char reply[MAX_REPLY];

static void check(int condition, const char *what)
{
    if (condition) passed++;
    else failed++;
    printf("%s %s\n", condition ? "ok  " : "FAIL", what);
}

static void address_of(uint32_t service, struct sockaddr_un *address)
{
    memset(address, 0, sizeof(*address));
    address->sun_family = AF_UNIX;
    snprintf(address->sun_path, sizeof(address->sun_path), "%s/service-%u", run_dir, service);
}

static int test_open(uint32_t service, struct server *server)
{
    struct sockaddr_un address;
    address_of(service, &address);
    int fd = socket(AF_UNIX, SOCK_SEQPACKET | SOCK_CLOEXEC, 0);
    if (fd < 0) return -1;
    if (connect(fd, (struct sockaddr *)&address, sizeof(address)) == 0) {
        *server = (struct server){3, service};
        return fd;
    }
    close(fd);
    return NOT_FOUND;
}

static int test_is_there(int fd, uint32_t service, const struct server *server)
{
    (void)fd;
    return server->port == service;
}

static int test_send(int fd, const struct server *server, const uint8_t *data, size_t length)
{
    (void)server;
    return send(fd, data, length, MSG_NOSIGNAL) < 0 ? -1 : 0;
}

static long test_receive(int fd, const struct server *server, uint8_t *data, size_t size)
{
    (void)server;
    ssize_t n = recv(fd, data, size, MSG_DONTWAIT);
    if (n < 0 && errno == EAGAIN) errno = ENOMSG;
    if (n < 0) return is_empty(errno) ? 0 : -1;
    return n == 0 ? -1 : (long)n;
}

static const struct transport test_transport = {test_open, test_is_there, test_send, test_receive};

static int open_service(uint32_t service)
{
    struct sockaddr_un address;
    address_of(service, &address);
    unlink(address.sun_path);
    int fd = socket(AF_UNIX, SOCK_SEQPACKET | SOCK_CLOEXEC, 0);
    if (fd < 0 || bind(fd, (struct sockaddr *)&address, sizeof(address)) < 0 || listen(fd, 4) < 0) return -1;
    return fd;
}

static int receive_within(int fd, uint8_t *data, size_t size, int limit)
{
    struct pollfd wait = {fd, POLLIN, 0};
    return poll(&wait, 1, limit) > 0 ? (int)recv(fd, data, size, 0) : -1;
}

static int accept_within(int fd, int limit)
{
    struct pollfd wait = {fd, POLLIN, 0};
    return poll(&wait, 1, limit) > 0 ? accept(fd, NULL, NULL) : -1;
}

static int accept_registration(int service, uint8_t result)
{
    static const uint8_t expected[] = {0, 1, 0, 3, 0, 8, 0, 0x10, 1, 0, 1, 0x13, 1, 0, 1};
    const uint8_t accepted[] = {2, 1, 0, 3, 0, 7, 0, 2, 4, 0, result != 0, 0, result, 0};
    uint8_t data[64];
    int fd = accept_within(service, 5000);
    int n = fd < 0 ? -1 : receive_within(fd, data, sizeof(data), 2000);
    if (n != (int)sizeof(expected) || memcmp(data, expected, sizeof(expected)) != 0) return -1;
    send(fd, accepted, sizeof(accepted), MSG_NOSIGNAL);
    return fd;
}

static void send_key(int fd, int event, char digit)
{
    const uint8_t m[] = {4, 1, 0, 0x2B, 0, 12, 0, 1, 4, 0, 1, (uint8_t)event, 1, (uint8_t)digit, 0x12, 2, 0, 9, 0};
    send(fd, m, sizeof(m), MSG_NOSIGNAL);
}

static void send_call(int fd, int state)
{
    const uint8_t m[] = {4, 1, 0, 0x2E, 0, 11, 0, 1, 8, 0, 1, 1, (uint8_t)state, 2, 2, 4, 0, 0};
    send(fd, m, sizeof(m), MSG_NOSIGNAL);
}

static int wait_for(const char *text)
{
    for (int i = 0; i < 50; i++) {
        if (ask("info", reply, sizeof(reply)) == 0 && strstr(reply, text)) return 1;
        usleep(100000);
    }
    return 0;
}

static void read_run(char run[17])
{
    const char *at = strstr(reply, " run=");
    run[0] = 0;
    if (at) sscanf(at, " run=%16[0-9a-f]", run);
}

static int read_keys(const char *run, unsigned int after, int wait_ms, char *digits)
{
    char request[128];
    snprintf(request, sizeof(request), "read run=%s after=%u wait=%d", run, after, wait_ms);
    if (ask(request, reply, sizeof(reply)) < 0) return -1;
    int count = 0;
    for (const char *line = reply; count < 300 && (line = strstr(line, " digit=")); line += 7) digits[count++] = line[7];
    digits[count] = 0;
    return count;
}

static void *send_later(void *data)
{
    usleep(700000);
    send_key(*(int *)data, 8, '7');
    return NULL;
}

int self_test(void)
{
    char run[17], other[17], digits[301];
    uint8_t data[64];
    struct stat info;
    snprintf(run_dir, sizeof(run_dir), "/run/modemtel-keys-test");
    retry_ms = 200;
    mkdir(run_dir, 0700);
    stop();

    int voice = open_service(SERVICE_VOICE), device = open_service(SERVICE_DEVICE);
    check(voice >= 0 && device >= 0, "stand-in for the modem services");
    check(start(&test_transport) == 0, "start");
    int line = accept_registration(voice, 0);
    check(line >= 0, "registers for key and call events");
    check(wait_for(" service=1 "), "registration accepted");
    check(strstr(reply, " imei=none ") != NULL, "IMEI is not known yet");
    usleep(700000);
    check(ask("info", reply, sizeof(reply)) == 0 && strstr(reply, " service=1 step=2 problem=0 code=0 tries=1 "), "stays registered when no message is waiting");

    int device_line = accept_within(device, 3000);
    static const uint8_t ids[] = {2, 1, 0, 0x25, 0, 25, 0, 2, 4, 0, 0, 0, 0, 0, 0x11, 15, 0, '0','0','0','0','0','0','0','0','0','0','0','0','0','0','0'};
    check(receive_within(device_line, data, sizeof(data), 2000) == 7 && data[3] == GET_IDS, "asks for the IMEI");
    send(device_line, ids, sizeof(ids), MSG_NOSIGNAL);
    check(wait_for(" imei=000000000000000 "), "IMEI is read");
    read_run(run);

    send_call(line, 2);
    send_call(line, 3);
    send_key(line, 8, '5');
    send_key(line, 9, '5');
    send_key(line, 8, '5');
    send_key(line, 1, '9');
    send_key(line, 8, '#');
    usleep(200000);
    check(read_keys(run, 0, 0, digits) == 3 && strcmp(digits, "55#") == 0, "received keys once, own key left out");
    check(read_keys(run, 2, 0, digits) == 1 && strcmp(digits, "#") == 0, "read on from the last number");

    int64_t from = now_ms();
    check(read_keys(run, 3, 1000, digits) == 0 && now_ms() - from >= 950 && now_ms() - from < 2500, "waits when there is no key");
    pthread_t thread;
    from = now_ms();
    pthread_create(&thread, NULL, send_later, &line);
    check(read_keys(run, 3, 10000, digits) == 1 && digits[0] == '7' && now_ms() - from < 3000, "a new key ends the wait");
    pthread_join(thread, NULL);

    pid_t waiting[12];
    for (int i = 0; i < 12; i++) {
        waiting[i] = fork();
        if (waiting[i] == 0) _exit(read_keys(run, 4, 20000, digits) == 1 ? 0 : 1);
    }
    usleep(500000);
    from = now_ms();
    check(read_keys(run, 0, 0, digits) == 4 && now_ms() - from < 1000, "answers while others wait");
    for (int i = 0; i < 12; i++) kill(waiting[i], SIGKILL);
    for (int i = 0; i < 12; i++) waitpid(waiting[i], NULL, 0);

    send_call(line, 9);
    send_call(line, 2);
    send_call(line, 3);
    send_key(line, 8, '1');
    usleep(200000);
    read_keys(run, 0, 0, digits);
    check(strstr(reply, "call=1 ") && strstr(reply, "call=2 ") && strstr(reply, " call=2 age="), "the next call has its own number");
    sleep(4);
    check(read_keys(run, 0, 0, digits) == 1 && digits[0] == '1' && !strstr(reply, "call=1 "), "keys of the ended call are gone");

    close(line);
    check(wait_for(" service=0 "), "loss of the voice service");
    line = accept_registration(voice, 0);
    check(line >= 0 && wait_for(" service=1 "), "registers again");
    check(read_keys(run, 0, 0, digits) == 0, "no old keys after the loss");

    check(stop() == 0, "stop");
    static const uint8_t off[] = {0, 2, 0, 3, 0, 8, 0, 0x10, 1, 0, 0, 0x13, 1, 0, 0};
    check(receive_within(line, data, sizeof(data), 1000) == (int)sizeof(off) && memcmp(data, off, sizeof(off)) == 0, "removes its registration");
    check(start(&test_transport) == 0, "start again");
    ask("info", reply, sizeof(reply));
    read_run(other);
    check(other[0] && strcmp(run, other) != 0, "another run number");
    line = accept_registration(voice, 48);
    check(line >= 0 && wait_for(" service=0 step=0 problem=4 code=48 tries=1 "), "a refused registration is shown with its code");
    check(stop() == 0, "stop again");

    char path[128];
    for (int i = 0; i < 2; i++) {
        snprintf(path, sizeof(path), "%s/service-%u", run_dir, i ? SERVICE_VOICE : SERVICE_DEVICE);
        unlink(path);
    }
    rmdir(run_dir);
    check(stat(run_dir, &info) != 0, "nothing is left in /run");
    printf("%d ok, %d failed\nresult: %s\n", passed, failed, failed ? "failed" : "ok");
    return failed != 0;
}
