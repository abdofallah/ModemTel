#include "test_tools.h"

#include <process.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static int passed, failed, is_loud;
static struct session own_session;
static struct stand_in service_state;
#define FAR_DNS2 "100.64.0.2"
#define PUBLIC_DNS "1.1.1.1"

enum { DNS_NORMAL = -1, DNS_SILENT = -2 };
struct dns_server { socket_t fd; unsigned int port; volatile int mode; volatile int asked; };

static struct dns_server dns_servers[3];
static volatile int is_web_down;
static unsigned int web_port, echo_port, ready_port;
static uint8_t token[TOKEN_BYTES];
static uint64_t fake_sent = 0xFFFFFF00u, fake_received = 5;
static CRITICAL_SECTION say_lock;

void say(const char *format, ...)
{
    if (!is_loud) return;
    va_list arguments;
    va_start(arguments, format);
    EnterCriticalSection(&say_lock);
    vprintf(format, arguments);
    putchar('\n');
    fflush(stdout);
    LeaveCriticalSection(&say_lock);
    va_end(arguments);
}

static void check(int condition, const char *what)
{
    if (condition) passed++;
    else {
        failed++;
        printf("FAIL %s\n", what);
    }
}

static socket_t open_plain(int type)
{
    socket_t fd = socket(AF_INET, type, 0);
    if (fd != NO_SOCKET) set_nonblocking(fd);
    return fd;
}

static int is_own(struct in_addr address) { return address.s_addr == inet_addr(OWN_ADDRESS); }

static void read_fake_counters(uint64_t *sent, uint64_t *received)
{
    *sent = fake_sent;
    *received = fake_received;
}

static void to_loopback(struct sockaddr_in *to)
{
    static const char *const names[3] = {FAR_DNS, FAR_DNS2, PUBLIC_DNS};
    for (int i = 0; i < 3; i++)
        if (ntohs(to->sin_port) == 53 && to->sin_addr.s_addr == inet_addr(names[i])) to->sin_port = htons((uint16_t)dns_servers[i].port);
    if (ntohs(to->sin_port) == 80) to->sin_port = htons((uint16_t)web_port);
    if (ntohs(to->sin_port) == 7) to->sin_port = htons((uint16_t)echo_port);
    to->sin_addr.s_addr = htonl(INADDR_LOOPBACK);
}

static void note_ready(unsigned int port, const uint8_t *used)
{
    ready_port = port;
    if (is_loud) {
        EnterCriticalSection(&say_lock);
        printf("ready port=%u token=", port);
        for (int i = 0; i < TOKEN_BYTES; i++) printf("%02x", used[i]);
        putchar('\n');
        fflush(stdout);
        LeaveCriticalSection(&say_lock);
    }
}

static const struct platform windows_platform = {open_plain, is_own, read_fake_counters, to_loopback, note_ready};

static socket_t open_bound(int type, unsigned int *port)
{
    struct sockaddr_in own = {.sin_family = AF_INET, .sin_addr.s_addr = htonl(INADDR_LOOPBACK)};
    int size = sizeof(own);
    socket_t fd = socket(AF_INET, type, 0);
    bind(fd, (struct sockaddr *)&own, sizeof(own));
    getsockname(fd, (struct sockaddr *)&own, &size);
    *port = ntohs(own.sin_port);
    return fd;
}

static unsigned __stdcall serve_dns(void *argument)
{
    struct dns_server *server = argument;
    socket_t fd = server->fd;
    uint8_t query[600], reply[700];
    struct sockaddr_in from;
    while (1) {
        int size = sizeof(from);
        int n = recvfrom(fd, (char *)query, sizeof(query), 0, (struct sockaddr *)&from, &size);
        if (n <= 0) continue;
        server->asked++;
        if (server->mode == DNS_SILENT) continue;
        if (server->mode >= 0) {
            memcpy(reply, query, (size_t)n);
            reply[2] = 0x81;
            reply[3] = (uint8_t)(0x80 | server->mode);
        } else n = dns_answer(query, (size_t)n, reply, sizeof(reply));
        if (n > 0) sendto(fd, (char *)reply, n, 0, (struct sockaddr *)&from, size);
    }
}

static unsigned __stdcall serve_echo(void *argument)
{
    enum { MAX = 400, SIZE = 16384 };
    struct echo { socket_t fd; int start, end; char data[SIZE]; };
    socket_t listener = *(socket_t *)argument;
    struct echo *all = calloc(MAX, sizeof(*all));
    static struct pollfd wait[MAX + 1];
    int count = 0;
    while (all) {
        wait[0] = (struct pollfd){.fd = listener, .events = POLLIN};
        for (int i = 0; i < count; i++) wait[i + 1] = (struct pollfd){.fd = all[i].fd, .events = all[i].end ? POLLOUT : POLLIN};
        if (poll(wait, (unsigned int)count + 1, 1000) <= 0) continue;
        for (int i = count - 1; i >= 0; i--) {
            struct echo *e = &all[i];
            if (!wait[i + 1].revents) continue;
            int n = e->end ? send(e->fd, e->data + e->start, e->end - e->start, 0) : recv(e->fd, e->data, SIZE, 0);
            if (n < 0 && WSAGetLastError() == WSAEWOULDBLOCK) continue;
            if (n <= 0) {
                if (n == 0) shutdown(e->fd, SHUT_WR);
                close_socket(e->fd);
                *e = all[--count];
                continue;
            }
            if (!e->end) e->end = n;
            else if ((e->start += n) == e->end) e->start = e->end = 0;
        }
        if (wait[0].revents && count < MAX) {
            socket_t fd = accept(listener, NULL, NULL);
            if (fd == NO_SOCKET) continue;
            set_nonblocking(fd);
            all[count].fd = fd;
            all[count].start = all[count].end = 0;
            count++;
        }
    }
    return 0;
}

static unsigned __stdcall serve_web(void *argument)
{
    static const char page[] = "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
    socket_t listener = *(socket_t *)argument;
    char data[1024];
    while (1) {
        socket_t fd = accept(listener, NULL, NULL);
        if (fd == NO_SOCKET) continue;
        if (!is_web_down && recv(fd, data, sizeof(data), 0) > 0) send_all(fd, page, sizeof(page) - 1);
        shutdown(fd, SHUT_WR);
        close_socket(fd);
    }
}

static void set_dns(int first, int second, int third)
{
    const int modes[3] = {first, second, third};
    for (int i = 0; i < 3; i++) {
        dns_servers[i].mode = modes[i];
        dns_servers[i].asked = 0;
    }
}

static unsigned __stdcall serve_data(void *argument)
{
    socket_t fd = *(socket_t *)argument;
    struct message request, reply;
    struct sockaddr_in from = {0};
    int size = sizeof(from);
    while (1) {
        if (service_state.wants_loss && from.sin_port) {
            service_state.wants_loss = 0;
            stand_in_loss(&reply);
            sendto(fd, (char *)reply.bytes, (int)reply.length, 0, (struct sockaddr *)&from, size);
        }
        if (!wait_socket(fd, POLLIN, 50, 0)) continue;
        size = sizeof(from);
        int n = recvfrom(fd, (char *)request.bytes, sizeof(request.bytes), 0, (struct sockaddr *)&from, &size);
        if (n <= 0 || !is_complete(&request, (size_t)n)) continue;
        if (stand_in_answer(&service_state, &request, &reply)) sendto(fd, (char *)reply.bytes, (int)reply.length, 0, (struct sockaddr *)&from, size);
        else if (service_state.scenario == SERVICE_LATE_START) {
            Sleep(700);
            sendto(fd, (char *)service_state.late.bytes, (int)service_state.late.length, 0, (struct sockaddr *)&from, size);
        }
    }
}

static struct service open_service(unsigned int port)
{
    struct sockaddr_in to = {.sin_family = AF_INET, .sin_port = htons((uint16_t)port), .sin_addr.s_addr = htonl(INADDR_LOOPBACK)};
    struct service s = {0};
    unsigned int unused;
    s.fd = open_bound(SOCK_DGRAM, &unused);
    memcpy(s.address, &to, sizeof(to));
    s.address_length = sizeof(to);
    return s;
}

static void reset(int scenario)
{
    memset(&service_state, 0, sizeof(service_state));
    memset(&own_session, 0, sizeof(own_session));
    service_state.scenario = scenario;
    stopping = 0;
}

static int run_session(unsigned int port, const char *how, struct address_info *info)
{
    struct service s = open_service(port);
    int result = check_network(&s, 0) < 0 ? 1 : bind_data_port(&s, how) < 0 ? 2 : start_network(&s, NULL, 0) < 0 ? 3 : read_settings(&s, info) < 0 ? 4 : 0;
    if (result != 1) stop_network(&s);
    close_socket(s.fd);
    return result;
}

static void test_session(unsigned int port)
{
    static const struct { int scenario; const char *how; int result; int stops; const char *name; } cases[] = {
        {SERVICE_NORMAL, "auto", 0, 1, "normal session"},
        {SERVICE_MUX_REFUSED, "auto", 0, 1, "second way to bind"},
        {SERVICE_NORMAL, "port", 0, 1, "bind by port"},
        {SERVICE_MUX_REFUSED, "mux", 2, 0, "only mux, refused"},
        {SERVICE_BIND_REFUSED, "auto", 2, 0, "bind refused"},
        {SERVICE_START_REFUSED, "auto", 3, 0, "start refused"},
        {SERVICE_NO_ADDRESS, "auto", 4, 1, "no address"},
        {SERVICE_ROAMING, "auto", 1, 0, "roaming is refused"},
        {SERVICE_ROAMING_UNKNOWN, "auto", 1, 0, "unknown roaming is refused"},
        {SERVICE_NOT_REGISTERED, "auto", 1, 0, "not registered"},
        {SERVICE_SILENT, "auto", 1, 0, "silent service"},
        {SERVICE_LATE_START, "auto", 3, 1, "late start is stopped"},
    };
    for (size_t i = 0; i < sizeof(cases) / sizeof(cases[0]); i++) {
        struct address_info info = {0};
        reset(cases[i].scenario);
        int result = run_session(port, cases[i].how, &info);
        int is_ok = result == cases[i].result && service_state.stops == cases[i].stops && !service_state.is_started && !service_state.problems;
        if (result == 0) is_ok &= info.address.s_addr == inet_addr(OWN_ADDRESS) && info.dns_count == 1 && info.dns[0].s_addr == inet_addr(FAR_DNS) && info.mtu == 1410;
        if (!is_ok) printf("result %d, stops %d, started %d, problems %d\n", result, service_state.stops, service_state.is_started, service_state.problems);
        check(is_ok, cases[i].name);
    }
}

static void test_damaged(void)
{
    struct stand_in state = {.scenario = SERVICE_NORMAL};
    struct in_addr found;
    uint8_t query[] = {1, 2, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1, 'a', 4, 't', 'e', 's', 't', 0, 0, 1, 0, 1}, reply[200];
    int length = dns_answer(query, sizeof(query), reply, sizeof(reply));
    check(length > 0 && find_address(reply, (size_t)length, &found) == 0 && found.s_addr == inet_addr(FAR_ADDRESS), "name reply");
    for (int i = 0; i < 300000; i++) {
        struct message m, out;
        size_t size = (size_t)(rand() % 80);
        for (size_t b = 0; b < size; b++) m.bytes[b] = (uint8_t)rand();
        if (size >= 7 && rand() % 2) {
            m.bytes[0] = 0;
            m.bytes[3] = (uint8_t)(0x20 + rand() % 14);
            m.bytes[4] = 0;
            m.bytes[5] = (uint8_t)(size - 7);
            m.bytes[6] = 0;
        }
        if (is_complete(&m, size)) {
            for (int type = 0; type < 256; type += 15) find_value(&m, (uint8_t)type, 4);
            stand_in_answer(&state, &m, &out);
        }
        uint8_t copy[200];
        memcpy(copy, reply, (size_t)length);
        for (int b = 0; b < 3; b++) copy[rand() % length] = (uint8_t)rand();
        find_address(copy, (size_t)(rand() % (length + 1)), &found);
    }
    check(1, "damaged input");
}

struct relay_run {
    struct service data;
    struct address_info info;
    volatile int result;
    volatile int64_t returned_at;
};

static unsigned __stdcall empty_thread(void *argument)
{
    (void)argument;
    return 0;
}

static unsigned __stdcall relay_thread(void *argument)
{
    struct relay_run *r = argument;
    r->result = run_relay(&r->data, &r->info, token);
    r->returned_at = now_ms();
    return 0;
}

static HANDLE start_relay(struct relay_run *r, unsigned int port)
{
    reset(SERVICE_NORMAL);
    ready_port = 0;
    r->data = open_service(port);
    r->result = -100;
    r->returned_at = 0;
    bind_data_port(&r->data, "auto");
    start_network(&r->data, NULL, 0);
    read_settings(&r->data, &r->info);
    relay_end = now_ms() + 100000;
    HANDLE thread = (HANDLE)_beginthreadex(NULL, 0, relay_thread, r, 0, NULL);
    while (!ready_port) Sleep(5);
    return thread;
}

static int end_relay(HANDLE thread, struct relay_run *r)
{
    int is_ended = WaitForSingleObject(thread, 15000) == WAIT_OBJECT_0;
    CloseHandle(thread);
    if (is_ended) {
        stop_network(&r->data);
        close_socket(r->data.fd);
    }
    return is_ended;
}

static int is_closed_without_answer(socket_t fd)
{
    char byte;
    int n = fd == NO_SOCKET ? 0 : wait_socket(fd, POLLIN, 5000, 0) ? recv(fd, &byte, 1, 0) : 1;
    if (fd != NO_SOCKET) close_socket(fd);
    return n <= 0;
}

static unsigned __stdcall echo_worker(void *argument)
{
    socket_t link;
    int is_ok = relay_connect(ready_port, token, FAR_ADDRESS, 7, &link) == ANSWER_OK;
    if (is_ok) {
        is_ok = relay_echo(link, 300000) == 0;
        close_socket(link);
    }
    *(int *)argument = is_ok;
    return 0;
}

static void test_relay(unsigned int port)
{
    struct relay_run r;
    HANDLE thread = start_relay(&r, port);
    uint8_t wrong[TOKEN_BYTES], body[600] = {0};
    uint64_t sent, received;
    struct in_addr found;
    socket_t link;
    memcpy(wrong, token, TOKEN_BYTES);
    wrong[31] ^= 1;

    check(is_closed_without_answer(relay_client(ready_port, wrong, RELAY_STATUS, NULL, 0)), "wrong token");
    check(is_closed_without_answer(relay_client(ready_port, wrong, RELAY_STOP, NULL, 0)) && !stopping, "stop with a wrong token");
    check(is_closed_without_answer(relay_client(ready_port, token, 9, NULL, 0)), "unknown operation");
    check(is_closed_without_answer(relay_client(ready_port, token, RELAY_CONNECT, body, 5)), "short address");
    check(is_closed_without_answer(relay_client(ready_port, token, RELAY_LOOKUP, body, 600)), "long query");

    fake_sent += 0x200;
    fake_received += 77;
    check(relay_status(ready_port, token, &sent, &received) == ANSWER_OK && sent == 0x200 && received == 77, "counters across 32 bits");
    fake_sent = (uint32_t)fake_sent;
    check(relay_status(ready_port, token, &sent, &received) == ANSWER_OK && sent == 0x200, "counter that wrapped");

    check(relay_lookup(ready_port, token, "site.test", &found) == ANSWER_OK && found.s_addr == inet_addr(FAR_ADDRESS), "lookup");
    check(relay_lookup(ready_port, token, "missing.test", &found) == 103, "missing name");
    check(relay_connect(ready_port, token, "127.0.0.1", 7, NULL) == ANSWER_FORBIDDEN, "loopback is refused");
    check(relay_connect(ready_port, token, "0.0.0.0", 7, NULL) == ANSWER_FORBIDDEN, "any address is refused");
    check(relay_connect(ready_port, token, "224.0.0.1", 7, NULL) == ANSWER_FORBIDDEN, "multicast is refused");
    check(relay_connect(ready_port, token, OWN_ADDRESS, 7, NULL) == ANSWER_FORBIDDEN, "own address is refused");
    unsigned int closed_port;
    close_socket(open_bound(SOCK_STREAM, &closed_port));
    int result = relay_connect(ready_port, token, FAR_ADDRESS, closed_port, NULL);
    check(result == ANSWER_REFUSED || result == ANSWER_TIMEOUT, "closed port");

    check(relay_connect(ready_port, token, FAR_ADDRESS, 7, &link) == ANSWER_OK && relay_echo(link, 5000000) == 0, "5 MB both ways with a half close");
    close_socket(link);

    int results[40] = {0};
    HANDLE workers[40];
    for (int i = 0; i < 40; i++) workers[i] = (HANDLE)_beginthreadex(NULL, 0, echo_worker, &results[i], 0, NULL);
    WaitForMultipleObjects(40, workers, TRUE, 60000);
    int good = 0;
    for (int i = 0; i < 40; i++) {
        good += results[i];
        CloseHandle(workers[i]);
    }
    check(good == 40, "40 connections at once");

    socket_t open[MAX_LINKS + 5];
    for (int i = 0; i < MAX_LINKS + 5; i++) {
        struct sockaddr_in to = {.sin_family = AF_INET, .sin_port = htons((uint16_t)ready_port), .sin_addr.s_addr = htonl(INADDR_LOOPBACK)};
        open[i] = socket(AF_INET, SOCK_STREAM, 0);
        connect(open[i], (struct sockaddr *)&to, sizeof(to));
    }
    check(is_closed_without_answer(open[MAX_LINKS + 4]), "too many connections");
    for (int i = 0; i < MAX_LINKS + 4; i++) close_socket(open[i]);
    Sleep(300);
    check(relay_status(ready_port, token, &sent, &received) == ANSWER_OK, "works again after that");

    static const uint8_t silent[] = {1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 6, 's', 'i', 'l', 'e', 'n', 't', 0, 0, 1, 0, 1};
    FILETIME unused1, unused2, kernel[2], user[2];
    close_socket(relay_client(ready_port, token, RELAY_LOOKUP, silent, sizeof(silent)));
    Sleep(100);
    GetThreadTimes(thread, &unused1, &unused2, &kernel[0], &user[0]);
    Sleep(1000);
    GetThreadTimes(thread, &unused1, &unused2, &kernel[1], &user[1]);
    check(kernel[1].dwLowDateTime - kernel[0].dwLowDateTime + user[1].dwLowDateTime - user[0].dwLowDateTime < 2000000, "a dropped request uses no processor time");

    for (int i = 0; i < 300; i++) {
        uint8_t noise[200];
        for (size_t b = 0; b < sizeof(noise); b++) noise[b] = (uint8_t)rand();
        if (relay_connect(ready_port, token, FAR_ADDRESS, 7, &link) != ANSWER_OK) {
            check(0, "connect before noise");
            break;
        }
        noise[0] = (uint8_t)(rand() % 4);
        send_all(link, noise, (size_t)(rand() % 200));
        close_socket(link);
    }
    check(relay_status(ready_port, token, &sent, &received) == ANSWER_OK, "survives random frames");

    int64_t asked = now_ms();
    close_socket(relay_client(ready_port, token, RELAY_STOP, NULL, 0));
    check(end_relay(thread, &r) && r.result == 0 && !service_state.is_started && !service_state.problems, "stop by request");
    check(r.returned_at - asked < 2000, "the relay stops at once");

    thread = start_relay(&r, port);
    check(relay_connect(ready_port, token, FAR_ADDRESS, 7, &link) == ANSWER_OK, "connect before the loss");
    service_state.wants_loss = 1;
    check(end_relay(thread, &r) && r.result == -1, "lost data connection ends the relay");
    check(is_closed_without_answer(link), "lost data connection closes open links");

    int before = limits.pc_silence_ms;
    limits.pc_silence_ms = 700;
    thread = start_relay(&r, port);
    check(end_relay(thread, &r) && r.result == 0 && !stopping, "silent PC ends the relay");
    limits.pc_silence_ms = before;
}

static void test_probe(void)
{
    struct address_info info = {.dns_count = 2};
    struct in_addr found;
    stopping = 0;
    info.dns[0].s_addr = inet_addr(FAR_DNS);
    info.dns[1].s_addr = inet_addr(FAR_DNS2);

    set_dns(DNS_NORMAL, DNS_NORMAL, DNS_NORMAL);
    check(probe_data(&info) == 0 && dns_servers[1].asked == 0 && dns_servers[2].asked == 0, "probe with a good name server");
    static const int bad[] = {0, 2, 5, DNS_SILENT};
    for (int i = 0; i < 4; i++) {
        set_dns(bad[i], DNS_NORMAL, DNS_NORMAL);
        found.s_addr = 0;
        check(probe_lookup(&info, &found) == 0 && found.s_addr == inet_addr(FAR_ADDRESS) && dns_servers[1].asked == 1, "probe asks the second name server");
    }
    set_dns(5, 5, DNS_NORMAL);
    check(probe_data(&info) < 0 && dns_servers[0].asked == 1 && dns_servers[1].asked == 1 && dns_servers[2].asked == 1, "probe goes on when both name servers refuse");
    is_web_down = 1;
    check(probe_data(&info) < 0, "probe without web and names");
    is_web_down = 0;
    set_dns(DNS_NORMAL, DNS_NORMAL, DNS_NORMAL);
    info.dns_count = 0;
    check(probe_lookup(&info, &found) < 0, "probe without a name server");
}

static void test_relay_names(unsigned int port)
{
    struct relay_run r;
    struct in_addr found;
    HANDLE thread = start_relay(&r, port);
    r.info.dns[1].s_addr = inet_addr(FAR_DNS2);
    r.info.dns_count = 2;

    static const int bad[] = {5, 2, 0};
    for (int i = 0; i < 3; i++) {
        set_dns(bad[i], DNS_NORMAL, DNS_NORMAL);
        found.s_addr = 0;
        check(relay_lookup(ready_port, token, "site.test", &found) == ANSWER_OK && found.s_addr == inet_addr(FAR_ADDRESS), "relay asks the other name server");
    }
    check(dns_servers[0].asked == 0 && dns_servers[1].asked == 1, "relay remembers the name server that works");
    set_dns(DNS_NORMAL, 5, DNS_NORMAL);
    check(relay_lookup(ready_port, token, "site.test", &found) == ANSWER_OK && dns_servers[0].asked == 1, "relay goes back to the first one");
    set_dns(DNS_SILENT, DNS_NORMAL, DNS_NORMAL);
    check(relay_lookup(ready_port, token, "site.test", &found) == ANSWER_OK, "relay skips a silent name server");
    set_dns(5, 5, DNS_NORMAL);
    check(relay_lookup(ready_port, token, "site.test", &found) == 105 && dns_servers[0].asked == 1 && dns_servers[1].asked == 1, "relay passes on a refusal by both, asked once each");
    set_dns(0, 5, DNS_NORMAL);
    check(relay_lookup(ready_port, token, "site.test", &found) == 100, "an empty answer counts more than a refusal");
    set_dns(5, DNS_SILENT, DNS_NORMAL);
    check(relay_lookup(ready_port, token, "site.test", &found) == 105, "a refusal counts more than silence");
    set_dns(DNS_SILENT, DNS_SILENT, DNS_NORMAL);
    check(relay_lookup(ready_port, token, "site.test", &found) == ANSWER_TIMEOUT, "both silent is a timeout");
    set_dns(DNS_NORMAL, DNS_NORMAL, DNS_NORMAL);
    check(relay_lookup(ready_port, token, "missing.test", &found) == 103 && dns_servers[0].asked + dns_servers[1].asked == 1, "a missing name is final");
    check(dns_servers[2].asked == 0, "relay never asks a public name server by itself");
    close_socket(relay_client(ready_port, token, RELAY_STOP, NULL, 0));
    check(end_relay(thread, &r) && r.result == 0, "relay ends after the name tests");
}

int main(int argc, char **argv)
{
    WSADATA data;
    unsigned int data_port;
    setvbuf(stdout, NULL, _IONBF, 0);
    WSAStartup(MAKEWORD(2, 2), &data);
    InitializeCriticalSection(&say_lock);
    platform = &windows_platform;
    session = &own_session;
    socket_t web = open_bound(SOCK_STREAM, &web_port), echo = open_bound(SOCK_STREAM, &echo_port), service = open_bound(SOCK_DGRAM, &data_port);
    listen(echo, 200);
    listen(web, 20);
    CloseHandle((HANDLE)_beginthreadex(NULL, 0, serve_web, &web, 0, NULL));
    set_dns(DNS_NORMAL, DNS_NORMAL, DNS_NORMAL);
    for (int i = 0; i < 3; i++) {
        dns_servers[i].fd = open_bound(SOCK_DGRAM, &dns_servers[i].port);
        CloseHandle((HANDLE)_beginthreadex(NULL, 0, serve_dns, &dns_servers[i], 0, NULL));
    }
    CloseHandle((HANDLE)_beginthreadex(NULL, 0, serve_echo, &echo, 0, NULL));
    CloseHandle((HANDLE)_beginthreadex(NULL, 0, serve_data, &service, 0, NULL));
    for (int i = 0; i < TOKEN_BYTES; i++) {
        unsigned int value;
        rand_s(&value);
        token[i] = (uint8_t)value;
    }

    if (argc > 2 && strcmp(argv[1], "serve") == 0) {
        struct relay_run r;
        is_loud = 1;
        HANDLE thread = start_relay(&r, data_port);
        WaitForSingleObject(thread, (DWORD)atoi(argv[2]) * 1000);
        return 0;
    }

    if (argc > 1 && strcmp(argv[1], "threads") == 0) {
        int64_t start = now_ms();
        HANDLE all[60];
        for (int i = 0; i < 60; i++) all[i] = (HANDLE)_beginthreadex(NULL, 0, empty_thread, NULL, 0, NULL);
        WaitForMultipleObjects(60, all, TRUE, 60000);
        printf("60 empty threads start and end in %d ms\n", (int)(now_ms() - start));
        return 0;
    }

    limits.reply_ms = 400;
    limits.start_ms = 400;
    limits.late_start_ms = 3000;
    limits.lookup_ms = 700;
    int rounds = argc > 1 ? atoi(argv[1]) : 1;
    for (int i = 0; i < rounds; i++) {
        test_session(data_port);
        test_damaged();
        test_probe();
        test_relay(data_port);
        test_relay_names(data_port);
    }
    printf("%d passed, %d failed\n", passed, failed);
    return failed ? 1 : 0;
}
