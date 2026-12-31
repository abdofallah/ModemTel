#include "core.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#define FRAME_MAX 16384
#define REFUSAL_AT 1024

volatile sig_atomic_t stopping;
struct session *session;
const struct platform *platform;
int64_t relay_end;
struct limits limits = {
    .reply_ms = 5000,
    .start_ms = 45000,
    .late_start_ms = 20000,
    .connect_ms = 15000,
    .lookup_ms = 2500,
    .request_ms = 10000,
    .pc_silence_ms = 120000,
};

#ifdef _WIN32

int64_t now_ms(void) { return (int64_t)GetTickCount64(); }
int last_error(void) { return WSAGetLastError(); }
void close_socket(socket_t fd) { closesocket(fd); }

const char *error_text(int error)
{
    static char text[32];
    snprintf(text, sizeof(text), "error %d", error);
    return text;
}

int set_nonblocking(socket_t fd)
{
    u_long on = 1;
    return ioctlsocket(fd, FIONBIO, &on);
}

#else

int64_t now_ms(void)
{
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (int64_t)t.tv_sec * 1000 + t.tv_nsec / 1000000;
}

int last_error(void) { return errno; }
void close_socket(socket_t fd) { close(fd); }
const char *error_text(int error) { return strerror(error); }
int set_nonblocking(socket_t fd) { return fcntl(fd, F_SETFL, fcntl(fd, F_GETFL) | O_NONBLOCK); }

#endif

int set_option(socket_t fd, int level, int name, const void *value, size_t length)
{
    return setsockopt(fd, level, name, value, (socklen_t)length);
}

int net_send(socket_t fd, const void *data, size_t length)
{
    return (int)send(fd, data, length, MSG_NOSIGNAL);
}

int net_receive(socket_t fd, void *data, size_t length, int flags)
{
    return (int)recv(fd, data, length, flags);
}

static int is_again(int error)
{
#ifndef _WIN32
    if (error == EAGAIN || error == ENOMSG || error == EINTR) return 1;
#endif
    return error == NET_ERROR(EWOULDBLOCK);
}

int wait_socket(socket_t fd, short events, int timeout_ms, int can_stop)
{
    int64_t end = now_ms() + timeout_ms;
    while (!(can_stop && stopping)) {
        struct pollfd wait = {.fd = fd, .events = events};
        int64_t left = end - now_ms();
        if (left <= 0) return 0;
        if (poll(&wait, 1, left > 200 ? 200 : (int)left) > 0) return 1;
    }
    return 0;
}

uint16_t get16(const uint8_t *p) { return (uint16_t)(p[0] | p[1] << 8); }
uint32_t get32(const uint8_t *p) { return (uint32_t)get16(p) | (uint32_t)get16(p + 2) << 16; }

static void put16(uint8_t *p, size_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
}

void begin_message(struct message *m, uint8_t kind, uint16_t transaction, uint16_t id)
{
    m->bytes[0] = kind;
    put16(m->bytes + 1, transaction);
    put16(m->bytes + 3, id);
    put16(m->bytes + 5, 0);
    m->length = 7;
}

void add_value(struct message *m, uint8_t type, const void *data, size_t length)
{
    if (m->length + 3 + length > sizeof(m->bytes)) return;
    m->bytes[m->length] = type;
    put16(m->bytes + m->length + 1, length);
    memcpy(m->bytes + m->length + 3, data, length);
    m->length += 3 + length;
}

void end_message(struct message *m)
{
    put16(m->bytes + 5, m->length - 7);
}

const uint8_t *find_value(const struct message *m, uint8_t type, size_t minimum)
{
    size_t at = 7;
    while (at + 3 <= m->length) {
        size_t size = get16(m->bytes + at + 1);
        if (at + 3 + size > m->length) return NULL;
        if (m->bytes[at] == type) return size >= minimum ? m->bytes + at + 3 : NULL;
        at += 3 + size;
    }
    return NULL;
}

int is_complete(struct message *m, size_t received)
{
    if (received < 7) return 0;
    m->length = 7u + get16(m->bytes + 5);
    return m->length <= received;
}

static const char *error_name(uint16_t code)
{
    switch (code) {
    case 0x03: return "internal";
    case 0x0E: return "call failed";
    case 0x0F: return "out of call";
    case 0x11: return "missing argument";
    case 0x17: return "device in use";
    case 0x1A: return "no effect";
    case 0x30: return "invalid argument";
    case 0x34: return "device not ready";
    case 0x35: return "network not ready";
    case 0x46: return "invalid operation";
    case 0x47: return "unknown command";
    case 0x4A: return "information unavailable";
    case 0x52: return "access denied";
    case 0x5E: return "not supported";
    default: return "see qmi.h of openqti";
    }
}

static void read_indication(const struct message *m)
{
    if (get16(m->bytes + 3) != DATA_STATUS) return;
    const uint8_t *state = find_value(m, 0x01, 1);
    const uint8_t *reason = find_value(m, 0x10, 2);
    if (!state) return;
    say("data service: connection state %u%s", state[0], state[0] == 2 ? " (connected)" : state[0] == 1 ? " (disconnected)" : "");
    if (reason) say("data service: call end reason %u", get16(reason));
    if (state[0] == 1 && session->has_handle) session->is_lost = 1;
}

static int receive_message(struct service *s, struct message *m, int timeout_ms)
{
    struct pollfd wait = {.fd = s->fd, .events = POLLIN};
    if (poll(&wait, 1, timeout_ms) <= 0) return 0;
    if (!(wait.revents & POLLIN)) return -1;
    int n = net_receive(s->fd, m->bytes, sizeof(m->bytes), MSG_DONTWAIT);
    if (n < 0) return is_again(last_error()) ? 0 : -1;
    return is_complete(m, (size_t)n);
}

static int wait_reply(struct service *s, uint16_t transaction, struct message *reply, int timeout_ms, int can_stop)
{
    int64_t end = now_ms() + timeout_ms;
    while (now_ms() < end && !(can_stop && stopping)) {
        int result = receive_message(s, reply, 100);
        if (result < 0) return 0;
        if (result == 0) continue;
        if (reply->bytes[0] == 4) read_indication(reply);
        else if (reply->bytes[0] == 2 && get16(reply->bytes + 1) == transaction) return 1;
    }
    return 0;
}

static void begin_request(struct service *s, struct message *m, uint16_t id)
{
    if (++s->transaction == 0) s->transaction = 1;
    begin_message(m, 0, s->transaction, id);
}

static int ask(struct service *s, struct message *m, struct message *reply, const char *what, int timeout_ms, int can_stop)
{
    end_message(m);
    const struct sockaddr *to = s->address_length ? (const struct sockaddr *)s->address : NULL;
    if (sendto(s->fd, (const void *)m->bytes, m->length, 0, to, (socklen_t)s->address_length) < 0) {
        say("%s: could not be sent: %s", what, error_text(last_error()));
        return -1;
    }
    if (!wait_reply(s, get16(m->bytes + 1), reply, timeout_ms, can_stop)) {
        say("%s: no answer", what);
        return -1;
    }
    const uint8_t *result = find_value(reply, 0x02, 4);
    if (!result) {
        say("%s: the answer has no result", what);
        return -1;
    }
    if (get16(result) == 0) {
        say("%s: ok", what);
        return 0;
    }
    uint16_t code = get16(result + 2);
    say("%s: refused with error 0x%04x (%s)", what, code, error_name(code));
    return code ? code : -1;
}

int ask_state(struct service *s)
{
    struct message m, reply;
    begin_request(s, &m, DATA_STATUS);
    if (ask(s, &m, &reply, "read connection state", limits.reply_ms, 0) != 0) return -1;
    const uint8_t *state = find_value(&reply, 0x01, 1);
    if (!state) return -1;
    say("connection state %u%s", state[0], state[0] == 1 ? " (disconnected)" : state[0] == 2 ? " (connected)" : "");
    return state[0];
}

int check_network(struct service *s, int allow_roaming)
{
    struct message m, reply;
    begin_request(s, &m, NETWORK_SERVING);
    if (ask(s, &m, &reply, "network state", limits.reply_ms, 1) != 0) return -1;

    const uint8_t *serving = find_value(&reply, 0x01, 1);
    const uint8_t *roaming = find_value(&reply, 0x10, 1);
    int is_registered = serving && serving[0] == 1;
    say("network: %s, %s", is_registered ? "registered" : "not registered", !roaming ? "roaming unknown" : roaming[0] == 1 ? "at home" : "ROAMING");
    if (!is_registered) return -1;
    if (allow_roaming || (roaming && roaming[0] == 1)) return 0;
    say("stopped: data abroad can be expensive. Add roaming=yes only if the owner agrees");
    return -1;
}

int bind_data_port(struct service *s, const char *how)
{
    struct message m, reply;
    if (strcmp(how, "none") == 0) return 0;
    if (strcmp(how, "port") != 0) {
        const uint8_t endpoint[8] = {5};
        const uint8_t mux = 0;
        begin_request(s, &m, DATA_BIND_MUX);
        add_value(&m, 0x10, endpoint, sizeof(endpoint));
        add_value(&m, 0x11, &mux, 1);
        if (ask(s, &m, &reply, "bind to the data channel (mux)", limits.reply_ms, 1) == 0) return 0;
    }
    if (strcmp(how, "mux") != 0) {
        const uint8_t port[2] = {0x04, 0x0E};
        begin_request(s, &m, DATA_BIND_PORT);
        add_value(&m, 0x01, port, sizeof(port));
        if (ask(s, &m, &reply, "bind to the data channel (port)", limits.reply_ms, 1) == 0) return 0;
    }
    return -1;
}

int start_network(struct service *s, const char *apn, int allow_roaming)
{
    struct message m, reply;
    const uint8_t family = 4, embedded = 1, block_roaming = allow_roaming ? 0 : 1;
    begin_request(s, &m, DATA_START);
    if (apn) add_value(&m, 0x14, apn, strlen(apn));
    add_value(&m, 0x19, &family, 1);
    add_value(&m, 0x35, &embedded, 1);
    add_value(&m, 0x39, &block_roaming, 1);

    session->start_transaction = get16(m.bytes + 1);
    int result = ask(s, &m, &reply, "start data connection", limits.start_ms, 1);
    if (result >= 0) session->start_transaction = 0;
    if (result != 0) {
        const uint8_t *reason = result > 0 ? find_value(&reply, 0x10, 2) : NULL;
        const uint8_t *detail = result > 0 ? find_value(&reply, 0x11, 4) : NULL;
        if (reason) say("call end reason %u", get16(reason));
        if (detail) say("call end detail type %u reason %d", get16(detail), (int16_t)get16(detail + 2));
        return -1;
    }
    const uint8_t *handle = find_value(&reply, 0x01, 4);
    if (!handle) {
        say("start data connection: the answer has no handle");
        return -1;
    }
    session->handle = get32(handle);
    session->has_handle = 1;
    return 0;
}

int read_settings(struct service *s, struct address_info *info)
{
    struct message m, reply;
    const uint8_t wanted[4] = {0x18, 0x23, 0, 0};
    begin_request(s, &m, DATA_SETTINGS);
    add_value(&m, 0x10, wanted, sizeof(wanted));
    if (ask(s, &m, &reply, "read address", limits.reply_ms, 1) != 0) return -1;

    const uint8_t *address = find_value(&reply, 0x1E, 4);
    const uint8_t *mtu = find_value(&reply, 0x29, 4);
    if (!address || get32(address) == 0) {
        say("read address: the network gave no IPv4 address");
        return -1;
    }
    memset(info, 0, sizeof(*info));
    info->address.s_addr = htonl(get32(address));
    info->mtu = mtu ? get32(mtu) : 0;
    if (info->mtu < 576 || info->mtu > 2000) info->mtu = 1400;
    for (uint8_t type = 0x15; type <= 0x16; type++) {
        const uint8_t *dns = find_value(&reply, type, 4);
        if (dns && get32(dns)) info->dns[info->dns_count++].s_addr = htonl(get32(dns));
    }
    const uint8_t *apn = find_value(&reply, 0x14, 1);
    if (apn) say("access point: %.*s", (int)get16(apn - 2), (const char *)apn);
    say("address received, mtu %u, %d name servers", info->mtu, info->dns_count);
    return 0;
}

void stop_network(struct service *s)
{
    struct message m, reply;
    s->transaction = (uint16_t)(s->transaction + 1000);
    if (!session->has_handle && session->start_transaction) {
        say("waiting for the late answer to the start request");
        if (wait_reply(s, (uint16_t)session->start_transaction, &reply, limits.late_start_ms, 0)) {
            const uint8_t *result = find_value(&reply, 0x02, 4), *handle = find_value(&reply, 0x01, 4);
            if (result && get16(result) == 0 && handle) {
                session->handle = get32(handle);
                session->has_handle = 1;
            }
        }
        session->start_transaction = 0;
    }
    if (session->has_handle) {
        uint8_t handle[4];
        put16(handle, session->handle);
        put16(handle + 2, session->handle >> 16);
        session->has_handle = 0;
        begin_request(s, &m, DATA_STOP);
        add_value(&m, 0x01, handle, sizeof(handle));
        ask(s, &m, &reply, "stop data connection", limits.reply_ms * 3, 0);
    }
    ask_state(s);
}

static size_t skip_name(const uint8_t *m, size_t length, size_t at)
{
    while (at < length) {
        if (m[at] == 0) return at + 1;
        if ((m[at] & 0xC0) == 0xC0) return at + 2;
        at += m[at] + 1u;
    }
    return length;
}

int find_address(const uint8_t *reply, size_t length, struct in_addr *found)
{
    if (length < 12) return -1;
    size_t at = skip_name(reply, length, 12) + 4;
    int answers = reply[6] << 8 | reply[7];
    for (int i = 0; i < answers; i++) {
        at = skip_name(reply, length, at);
        if (at + 10 > length) return -1;
        int type = reply[at] << 8 | reply[at + 1];
        size_t size = (size_t)(reply[at + 8] << 8 | reply[at + 9]);
        at += 10;
        if (at + size > length) return -1;
        if (type == 1 && size == 4) {
            memcpy(found, reply + at, 4);
            return 0;
        }
        at += size;
    }
    return -1;
}

static int connect_to(socket_t fd, struct sockaddr_in *to)
{
    if (platform->redirect) platform->redirect(to);
    if (connect(fd, (struct sockaddr *)to, sizeof(*to)) == 0) return 0;
    return last_error();
}

static const char *name_code(int code)
{
    static const char *const names[] = {"no error", "format error", "server failure", "no such name", "not implemented", "refused"};
    return code < 6 ? names[code] : "other";
}

static int ask_name_server(const char *what, struct in_addr server, struct in_addr *found)
{
    uint8_t query[] = {0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 10, 'c', 'l', 'o', 'u', 'd', 'f', 'l', 'a', 'r', 'e', 3, 'c', 'o', 'm', 0, 0, 1, 0, 1};
    char address[INET_ADDRSTRLEN] = "";
    inet_ntop(AF_INET, &server, address, sizeof(address));
    for (int attempt = 1; attempt <= 2 && !stopping; attempt++) {
        struct sockaddr_in to = {.sin_family = AF_INET, .sin_port = htons(53), .sin_addr = server};
        uint8_t reply[1500];
        int n = -1;
        int64_t start = now_ms();
        socket_t fd = platform->open_socket(SOCK_DGRAM);
        if (fd == NO_SOCKET) return -1;
        query[0] = (uint8_t)rand();
        query[1] = (uint8_t)rand();
        if (connect_to(fd, &to) == 0 && net_send(fd, query, sizeof(query)) > 0 && wait_socket(fd, POLLIN, limits.lookup_ms, 1))
            n = net_receive(fd, reply, sizeof(reply), 0);
        close_socket(fd);
        if (n < 12 || reply[0] != query[0] || reply[1] != query[1]) {
            say("%s %s, try %d: no answer", what, address, attempt);
            continue;
        }
        int is_found = find_address(reply, (size_t)n, found) == 0;
        say("%s %s: code %d (%s), flags 0x%02x%02x, %d answers, %d bytes in %d ms", what, address, reply[3] & 15, name_code(reply[3] & 15),
            reply[2], reply[3], reply[6] << 8 | reply[7], n, (int)(now_ms() - start));
        if (!is_found) return -1;
        inet_ntop(AF_INET, found, address, sizeof(address));
        say("%s: cloudflare.com is %s", what, address);
        return 0;
    }
    return -1;
}

int probe_lookup(const struct address_info *info, struct in_addr *found)
{
    for (int i = 0; i < info->dns_count && !stopping; i++)
        if (ask_name_server(i ? "name server 2" : "name server 1", info->dns[i], found) == 0) return 0;
    return -1;
}

static int finish_connect(socket_t fd)
{
    int error = 0;
    socklen_t size = sizeof(error);
    getsockopt(fd, SOL_SOCKET, SO_ERROR, (void *)&error, &size);
    return error;
}

static int probe_request(const char *what, const char *host, struct in_addr address)
{
    struct sockaddr_in to = {.sin_family = AF_INET, .sin_port = htons(80), .sin_addr = address};
    char request[160], text[1024] = "";
    int length = snprintf(request, sizeof(request), "GET /cdn-cgi/trace HTTP/1.1\r\nHost: %s\r\nConnection: close\r\n\r\n", host);
    int64_t start = now_ms();
    socket_t fd = platform->open_socket(SOCK_STREAM);
    if (fd == NO_SOCKET) return -1;
    int error = connect_to(fd, &to);
    if (error == CONNECT_PENDING) error = wait_socket(fd, POLLOUT, limits.connect_ms, 1) ? finish_connect(fd) : NET_ERROR(ETIMEDOUT);
    if (error) {
        say("%s: could not connect: %s", what, error_text(error));
        close_socket(fd);
        return -1;
    }
    say("%s: connected in %d ms", what, (int)(now_ms() - start));
    int n = net_send(fd, request, (size_t)length);
    if (n > 0) n = wait_socket(fd, POLLIN, limits.connect_ms, 1) ? net_receive(fd, text, sizeof(text) - 1, 0) : -1;
    close_socket(fd);
    text[n > 0 ? n : 0] = 0;
    const char *location = strstr(text, "\r\nLocation: ");
    if (location) say("%s: sent on to %.*s", what, (int)strcspn(location + 12, "\r\n"), location + 12);
    text[strcspn(text, "\r\n")] = 0;
    say("%s: %s", what, text[0] ? text : "no answer");
    return strncmp(text, "HTTP/1.", 7) == 0 ? 0 : -1;
}

int probe_data(const struct address_info *info)
{
    struct in_addr found, fixed;
    if (probe_lookup(info, &found) == 0) return probe_request("web request", "cloudflare.com", found);
    if (stopping) return -1;

    say("name lookup: failed with every name server. Next: is it only the name lookup?");
    fixed.s_addr = htonl(0x01010101);
    int has_web = probe_request("web request to 1.1.1.1, no name needed", "1.1.1.1", fixed) == 0;
    int has_names = ask_name_server("public name server", fixed, &found) == 0;
    if (has_names && probe_request("web request with that name", "cloudflare.com", found) == 0) has_web = 1;
    if (has_web && has_names) say("conclusion: data works, only the name servers of the operator do not. dns=1.1.1.1 avoids them");
    else if (has_web) say("conclusion: data works, but no name server gives an address");
    else say("conclusion: web requests fail too, so it is not only the name lookup");
    return -1;
}

enum { LINK_FREE, LINK_REQUEST, LINK_CONNECTING, LINK_LOOKUP, LINK_OPEN, LINK_CLOSING };

struct link {
    int state;
    socket_t pc;
    socket_t net;
    int64_t deadline;
    int attempt;
    uint8_t in[FRAME_MAX + 512];
    size_t in_start, in_end;
    uint8_t out[FRAME_MAX + 64];
    size_t out_start, out_end;
    size_t frame_left;
    int is_upload_done;
    int is_download_done;
    size_t query_length;
    int first_server;
    int refused;
    int refused_by;
    size_t refusal_length;
};

static struct link *links;
static const struct address_info *relay_info;
static const uint8_t *relay_token;
static uint64_t last_sent, last_received, total_sent, total_received;
static int64_t last_status_at;
static int last_good_server;

static void update_counters(void)
{
    uint64_t sent, received;
    platform->read_counters(&sent, &received);
    total_sent += (uint32_t)(sent - last_sent);
    total_received += (uint32_t)(received - last_received);
    last_sent = sent;
    last_received = received;
}

static void close_now(socket_t fd)
{
    struct linger now = {.l_onoff = 1, .l_linger = 0};
    set_option(fd, SOL_SOCKET, SO_LINGER, &now, sizeof(now));
    close_socket(fd);
}

static void close_link(struct link *l, int is_reset)
{
    if (l->net != NO_SOCKET) {
        if (is_reset) close_now(l->net);
        else close_socket(l->net);
    }
    if (l->pc != NO_SOCKET) close_socket(l->pc);
    l->net = l->pc = NO_SOCKET;
    l->state = LINK_FREE;
}

static void queue_bytes(struct link *l, const void *data, size_t length)
{
    if (l->out_end + length > sizeof(l->out)) return;
    memcpy(l->out + l->out_end, data, length);
    l->out_end += length;
}

static void finish_link(struct link *l)
{
    if (l->net != NO_SOCKET) close_socket(l->net);
    l->net = NO_SOCKET;
    l->state = LINK_CLOSING;
    l->deadline = now_ms() + limits.request_ms;
}

static void answer(struct link *l, uint8_t code)
{
    queue_bytes(l, &code, 1);
    finish_link(l);
}

static int flush_to_pc(struct link *l)
{
    while (l->out_start < l->out_end) {
        int n = net_send(l->pc, l->out + l->out_start, l->out_end - l->out_start);
        if (n < 0) return is_again(last_error()) ? 0 : -1;
        l->out_start += (size_t)n;
    }
    l->out_start = l->out_end = 0;
    return 0;
}

static int is_forbidden(struct in_addr address)
{
    uint8_t first = (uint8_t)(ntohl(address.s_addr) >> 24);
    return first == 0 || first == 127 || first >= 224 || platform->is_own_address(address);
}

static uint8_t to_answer(int error)
{
    if (error == NET_ERROR(ECONNREFUSED)) return ANSWER_REFUSED;
    if (error == NET_ERROR(ETIMEDOUT)) return ANSWER_TIMEOUT;
    if (error == NET_ERROR(ENETUNREACH) || error == NET_ERROR(EHOSTUNREACH) || error == NET_ERROR(ENETDOWN)) return ANSWER_UNREACHABLE;
    return ANSWER_FAILED;
}

static void start_connection(struct link *l, const uint8_t *body)
{
    struct sockaddr_in to = {.sin_family = AF_INET};
    int on = 1;
    memcpy(&to.sin_addr, body, 4);
    memcpy(&to.sin_port, body + 4, 2);
    if (to.sin_port == 0 || is_forbidden(to.sin_addr)) {
        answer(l, ANSWER_FORBIDDEN);
        return;
    }
    l->net = platform->open_socket(SOCK_STREAM);
    if (l->net == NO_SOCKET) {
        answer(l, ANSWER_FAILED);
        return;
    }
    set_option(l->net, IPPROTO_TCP, TCP_NODELAY, &on, sizeof(on));
    int error = connect_to(l->net, &to);
    if (error && error != CONNECT_PENDING) {
        answer(l, to_answer(error));
        return;
    }
    l->state = LINK_CONNECTING;
    l->deadline = now_ms() + limits.connect_ms;
}

static void answer_lookup(struct link *l, int server, const uint8_t *reply, size_t length)
{
    uint8_t head[7] = {ANSWER_OK};
    memcpy(head + 1, &relay_info->dns[server], 4);
    head[5] = (uint8_t)(length >> 8);
    head[6] = (uint8_t)length;
    queue_bytes(l, head, sizeof(head));
    queue_bytes(l, reply, length);
    finish_link(l);
}

static int current_server(const struct link *l)
{
    return (l->first_server + l->attempt) % relay_info->dns_count;
}

static void send_query(struct link *l)
{
    if (l->net != NO_SOCKET) close_socket(l->net);
    l->net = NO_SOCKET;
    while (l->attempt < 4 && relay_info->dns_count > 0 && (l->refused & 1 << current_server(l))) l->attempt++;
    if (l->attempt >= 4 || relay_info->dns_count == 0) {
        if (l->refusal_length) answer_lookup(l, l->refused_by, l->in + REFUSAL_AT, l->refusal_length);
        else answer(l, ANSWER_TIMEOUT);
        return;
    }
    struct sockaddr_in to = {.sin_family = AF_INET, .sin_port = htons(53), .sin_addr = relay_info->dns[current_server(l)]};
    l->net = platform->open_socket(SOCK_DGRAM);
    if (l->net == NO_SOCKET || connect_to(l->net, &to) != 0 || net_send(l->net, l->in, l->query_length) < 0) {
        answer(l, ANSWER_FAILED);
        return;
    }
    l->state = LINK_LOOKUP;
    l->deadline = now_ms() + limits.lookup_ms;
}

static void try_next_server(struct link *l)
{
    l->attempt++;
    send_query(l);
}

static void answer_status(struct link *l)
{
    int64_t now = now_ms();
    uint8_t reply[23] = {ANSWER_OK};
    uint32_t left = relay_end > now ? (uint32_t)((relay_end - now) / 1000) : 0;
    int open = 0;
    update_counters();
    for (int i = 0; i < MAX_LINKS; i++) open += links[i].state == LINK_OPEN;
    for (int i = 0; i < 8; i++) {
        reply[1 + i] = (uint8_t)(total_sent >> (56 - 8 * i));
        reply[9 + i] = (uint8_t)(total_received >> (56 - 8 * i));
    }
    for (int i = 0; i < 4; i++) reply[17 + i] = (uint8_t)(left >> (24 - 8 * i));
    reply[21] = (uint8_t)(open >> 8);
    reply[22] = (uint8_t)open;
    last_status_at = now;
    queue_bytes(l, reply, sizeof(reply));
    finish_link(l);
}

static void read_request(struct link *l)
{
    int n = net_receive(l->pc, l->in + l->in_end, sizeof(l->in) - l->in_end, 0);
    if (n < 0 && is_again(last_error())) return;
    if (n <= 0) {
        close_link(l, 0);
        return;
    }
    l->in_end += (size_t)n;
    if (l->in_end < RELAY_HEAD) return;

    uint8_t difference = memcmp(l->in, "MTD1", 4) != 0;
    for (int i = 0; i < TOKEN_BYTES; i++) difference |= l->in[4 + i] ^ relay_token[i];
    uint8_t operation = l->in[RELAY_HEAD - 3];
    size_t length = (size_t)(l->in[RELAY_HEAD - 2] << 8 | l->in[RELAY_HEAD - 1]);
    if (difference || length > 512) {
        close_link(l, 0);
        return;
    }
    if (l->in_end < RELAY_HEAD + length) return;

    if (operation == RELAY_CONNECT && length == 6) {
        l->in_start = RELAY_HEAD + length;
        start_connection(l, l->in + RELAY_HEAD);
    } else if (operation == RELAY_LOOKUP && length >= 17) {
        memmove(l->in, l->in + RELAY_HEAD, length);
        l->query_length = length;
        l->first_server = last_good_server;
        send_query(l);
    } else if (operation == RELAY_STATUS && length == 0) {
        answer_status(l);
    } else if (operation == RELAY_STOP && length == 0) {
        say("relay: stop was requested");
        stopping = 1;
        answer(l, ANSWER_OK);
        flush_to_pc(l);
    } else {
        close_link(l, 0);
    }
}

static void read_lookup(struct link *l)
{
    uint8_t reply[4096];
    int n = net_receive(l->net, reply, sizeof(reply), 0);
    if (n < 0) {
        if (!is_again(last_error())) try_next_server(l);
        return;
    }
    if (n < 12 || memcmp(reply, l->in, 2) != 0) return;

    int server = current_server(l), code = reply[3] & 15;
    int has_content = reply[6] || reply[7] || (reply[2] & 2);
    if (code == 3 || (code == 0 && has_content)) {
        last_good_server = server;
        answer_lookup(l, server, reply, (size_t)n);
        return;
    }
    l->refused |= 1 << server;
    if (!l->refusal_length || code == 0) {
        memcpy(l->in + REFUSAL_AT, reply, (size_t)n);
        l->refusal_length = (size_t)n;
        l->refused_by = server;
    }
    try_next_server(l);
}

static int upload(struct link *l)
{
    while (!l->is_upload_done) {
        size_t available = l->in_end - l->in_start;
        if (l->frame_left > 0) {
            if (available == 0) break;
            int n = net_send(l->net, l->in + l->in_start, available < l->frame_left ? available : l->frame_left);
            if (n < 0) return is_again(last_error()) ? 0 : -1;
            l->in_start += (size_t)n;
            l->frame_left -= (size_t)n;
            continue;
        }
        if (available < 3) break;
        const uint8_t *frame = l->in + l->in_start;
        size_t length = (size_t)(frame[1] << 8 | frame[2]);
        l->in_start += 3;
        if (frame[0] == FRAME_DATA) {
            l->frame_left = length;
        } else if (frame[0] == FRAME_END && length == 0) {
            l->is_upload_done = 1;
            shutdown(l->net, SHUT_WR);
        } else {
            return -1;
        }
    }
    memmove(l->in, l->in + l->in_start, l->in_end - l->in_start);
    l->in_end -= l->in_start;
    l->in_start = 0;
    return 0;
}

static void end_with_reset(struct link *l)
{
    const uint8_t frame[3] = {FRAME_RESET};
    queue_bytes(l, frame, sizeof(frame));
    close_now(l->net);
    l->net = NO_SOCKET;
    finish_link(l);
}

static void download(struct link *l)
{
    int n = net_receive(l->net, l->out + 3, FRAME_MAX, 0);
    if (n < 0) {
        if (!is_again(last_error())) end_with_reset(l);
        return;
    }
    l->out[0] = n > 0 ? FRAME_DATA : FRAME_END;
    l->out[1] = (uint8_t)(n >> 8);
    l->out[2] = (uint8_t)n;
    l->out_end = (size_t)n + 3;
    if (n == 0) l->is_download_done = 1;
}

static void serve_open(struct link *l, short pc_events, short net_events)
{
    if (pc_events) {
        size_t space = sizeof(l->in) - l->in_end;
        if (space == 0 && (pc_events & (POLLHUP | POLLERR))) {
            close_link(l, 1);
            return;
        }
        if (space > 0 && (pc_events & (POLLIN | POLLHUP | POLLERR))) {
            int n = net_receive(l->pc, l->in + l->in_end, space, 0);
            if (n == 0 || (n < 0 && !is_again(last_error()))) {
                close_link(l, 1);
                return;
            }
            if (n > 0) l->in_end += (size_t)n;
        }
    }
    if (upload(l) < 0) {
        end_with_reset(l);
        return;
    }
    if (l->out_end == 0 && !l->is_download_done && net_events) download(l);
    if (l->state != LINK_OPEN) return;
    if (flush_to_pc(l) < 0) close_link(l, 1);
    else if (l->is_upload_done && l->is_download_done) finish_link(l);
}

static void finish_connecting(struct link *l)
{
    int error = finish_connect(l->net);
    if (error) {
        answer(l, to_answer(error));
        return;
    }
    uint8_t ok = ANSWER_OK;
    queue_bytes(l, &ok, 1);
    l->state = LINK_OPEN;
    serve_open(l, 0, 0);
}

static void serve_closing(struct link *l, short pc_events)
{
    uint8_t ignored[1024];
    if (flush_to_pc(l) < 0) {
        close_link(l, 0);
        return;
    }
    if (pc_events & (POLLIN | POLLHUP | POLLERR)) {
        int n = net_receive(l->pc, ignored, sizeof(ignored), 0);
        if (n == 0 || (n < 0 && !is_again(last_error()))) close_link(l, 0);
    }
}

static void accept_link(socket_t listener)
{
    socket_t fd = accept(listener, NULL, NULL);
    int on = 1;
    if (fd == NO_SOCKET) return;
    set_nonblocking(fd);
    set_option(fd, IPPROTO_TCP, TCP_NODELAY, &on, sizeof(on));
    for (int i = 0; i < MAX_LINKS; i++) {
        struct link *l = &links[i];
        if (l->state != LINK_FREE) continue;
        memset(l, 0, sizeof(*l));
        l->pc = fd;
        l->net = NO_SOCKET;
        l->state = LINK_REQUEST;
        l->deadline = now_ms() + limits.request_ms;
        return;
    }
    close_socket(fd);
}

static short pc_interest(const struct link *l)
{
    short events = 0;
    if ((l->state != LINK_OPEN && l->state != LINK_CONNECTING) || l->in_end < sizeof(l->in)) events |= POLLIN;
    if (l->out_end > l->out_start) events |= POLLOUT;
    return events;
}

static short net_interest(const struct link *l)
{
    short events = 0;
    if (l->net == NO_SOCKET) return 0;
    if (l->state == LINK_CONNECTING) return POLLOUT;
    if (l->state == LINK_LOOKUP) return POLLIN;
    if (l->out_end == 0 && !l->is_download_done) events |= POLLIN;
    if (l->frame_left > 0 && l->in_end > l->in_start) events |= POLLOUT;
    return events;
}

static int is_abandoned(struct link *l)
{
    uint8_t extra;
    int is_connecting = l->state == LINK_CONNECTING;
    size_t space = is_connecting ? sizeof(l->in) - l->in_end : 1;
    if (space == 0) return 0;
    int n = net_receive(l->pc, is_connecting ? l->in + l->in_end : &extra, space, 0);
    if (n < 0) return !is_again(last_error());
    if (n == 0 || !is_connecting) return 1;
    l->in_end += (size_t)n;
    return 0;
}

static void serve_link(struct link *l, short pc, short net)
{
    if (l->state == LINK_OPEN) {
        if (pc || net) serve_open(l, pc, net);
        return;
    }
    if (now_ms() > l->deadline) {
        if (l->state == LINK_CONNECTING) answer(l, ANSWER_TIMEOUT);
        else if (l->state == LINK_LOOKUP) try_next_server(l);
        else close_link(l, 0);
        return;
    }
    if (l->state == LINK_CLOSING) serve_closing(l, pc);
    else if (l->state == LINK_REQUEST && pc) read_request(l);
    else if ((pc & (POLLIN | POLLHUP | POLLERR)) && is_abandoned(l)) close_link(l, 1);
    else if (l->state == LINK_CONNECTING && net) finish_connecting(l);
    else if (l->state == LINK_LOOKUP && net) read_lookup(l);
}

static socket_t open_listener(unsigned int *port)
{
    struct sockaddr_in own = {.sin_family = AF_INET, .sin_addr.s_addr = htonl(INADDR_LOOPBACK)};
    socklen_t size = sizeof(own);
    socket_t fd = socket(AF_INET, SOCK_STREAM, 0);
    if (fd == NO_SOCKET) return NO_SOCKET;
    if (bind(fd, (struct sockaddr *)&own, sizeof(own)) < 0 || listen(fd, 64) < 0 || set_nonblocking(fd) < 0 || getsockname(fd, (struct sockaddr *)&own, &size) < 0) {
        close_socket(fd);
        return NO_SOCKET;
    }
    *port = ntohs(own.sin_port);
    return fd;
}

int run_relay(struct service *data, const struct address_info *info, const uint8_t *token)
{
    unsigned int port = 0;
    socket_t listener = open_listener(&port);
    links = calloc(MAX_LINKS, sizeof(*links));
    if (listener == NO_SOCKET || !links) {
        say("relay: could not start: %s", error_text(last_error()));
        if (listener != NO_SOCKET) close_socket(listener);
        return -1;
    }
    relay_info = info;
    relay_token = token;
    total_sent = total_received = 0;
    last_good_server = 0;
    platform->read_counters(&last_sent, &last_received);
    last_status_at = now_ms();
    int64_t counted_at = last_status_at;
    say("relay: ready on 127.0.0.1:%u inside the modem", port);
    platform->on_ready(port, token);

    static struct pollfd wait[2 + MAX_LINKS * 2];
    while (!stopping && !session->is_lost) {
        int pc_at[MAX_LINKS], net_at[MAX_LINKS], count = 2;
        int64_t now = now_ms();
        if (now - last_status_at > limits.pc_silence_ms) {
            say("relay: the PC was silent for too long");
            break;
        }
        if (now - counted_at > 1000) {
            update_counters();
            counted_at = now;
        }
        wait[0] = (struct pollfd){.fd = listener, .events = POLLIN};
        wait[1] = (struct pollfd){.fd = data->fd, .events = POLLIN};
        for (int i = 0; i < MAX_LINKS; i++) {
            struct link *l = &links[i];
            pc_at[i] = net_at[i] = -1;
            if (l->state == LINK_FREE) continue;
            pc_at[i] = count;
            wait[count++] = (struct pollfd){.fd = l->pc, .events = pc_interest(l)};
            short net = net_interest(l);
            if (!net) continue;
            net_at[i] = count;
            wait[count++] = (struct pollfd){.fd = l->net, .events = net};
        }
        if (poll(wait, (unsigned int)count, 200) < 0) continue;

        if (wait[1].revents) {
            struct message m;
            int result = receive_message(data, &m, 0);
            if (result > 0 && m.bytes[0] == 4) read_indication(&m);
            if (result < 0) {
                say("data service: connection closed");
                session->is_lost = 1;
            }
        }
        for (int i = 0; i < MAX_LINKS; i++)
            if (pc_at[i] >= 0) serve_link(&links[i], wait[pc_at[i]].revents, net_at[i] >= 0 ? wait[net_at[i]].revents : 0);
        if (wait[0].revents) accept_link(listener);
    }
    close_socket(listener);
    for (int i = 0; i < MAX_LINKS; i++)
        if (links[i].state != LINK_FREE) close_link(&links[i], 1);
    free(links);
    links = NULL;
    update_counters();
    say("relay: ended, %llu bytes sent, %llu received", (unsigned long long)total_sent, (unsigned long long)total_received);
    return session->is_lost ? -1 : 0;
}
