#include "test_tools.h"

#include <stdlib.h>
#include <string.h>

#define HANDLE 0x41203040u

static void add32(struct message *m, uint8_t type, uint32_t value)
{
    const uint8_t bytes[4] = {(uint8_t)value, (uint8_t)(value >> 8), (uint8_t)(value >> 16), (uint8_t)(value >> 24)};
    add_value(m, type, bytes, sizeof(bytes));
}

static void add_result(struct message *m, uint16_t error)
{
    const uint8_t bytes[4] = {error ? 1 : 0, 0, (uint8_t)error, (uint8_t)(error >> 8)};
    add_value(m, 0x02, bytes, sizeof(bytes));
}

static int has_only(const struct message *m, const char *types)
{
    size_t at = 7;
    while (at + 3 <= m->length) {
        if (!strchr(types, m->bytes[at])) return 0;
        at += 3u + get16(m->bytes + at + 1);
    }
    return at == m->length;
}

static int is_byte(const struct message *m, uint8_t type, uint8_t value)
{
    const uint8_t *p = find_value(m, type, 1);
    return p && p[0] == value;
}

int stand_in_answer(struct stand_in *s, struct message *request, struct message *reply)
{
    uint16_t id = get16(request->bytes + 3);
    const uint8_t *value;
    begin_message(reply, 2, get16(request->bytes + 1), id);
    if (request->bytes[0] != 0 || s->scenario == SERVICE_SILENT) {
        s->problems += request->bytes[0] != 0;
        return 0;
    }

    switch (id) {
    case NETWORK_SERVING: {
        const uint8_t serving[6] = {s->scenario == SERVICE_NOT_REGISTERED ? 2 : 1, 1, 1, 1, 1, 8};
        const uint8_t home = s->scenario == SERVICE_ROAMING ? 0 : 1;
        add_result(reply, 0);
        add_value(reply, 0x01, serving, sizeof(serving));
        if (s->scenario != SERVICE_ROAMING_UNKNOWN) add_value(reply, 0x10, &home, 1);
        break;
    }
    case DATA_BIND_MUX:
        value = find_value(request, 0x10, 8);
        if (!has_only(request, "\x10\x11") || !value || get32(value) != 5 || get32(value + 4) != 0 || !is_byte(request, 0x11, 0)) s->problems++;
        s->is_bound = s->scenario != SERVICE_MUX_REFUSED && s->scenario != SERVICE_BIND_REFUSED;
        add_result(reply, s->is_bound ? 0 : 0x47);
        break;
    case DATA_BIND_PORT:
        value = find_value(request, 0x01, 2);
        if (!has_only(request, "\x01") || !value || get16(value) != 0x0E04) s->problems++;
        s->is_bound = s->scenario != SERVICE_BIND_REFUSED;
        add_result(reply, s->is_bound ? 0 : 0x5E);
        break;
    case DATA_START:
        if (!has_only(request, "\x14\x19\x35\x39") || !is_byte(request, 0x19, 4) || !is_byte(request, 0x35, 1) || !is_byte(request, 0x39, 1) || !s->is_bound || s->is_started) s->problems++;
        if (s->scenario == SERVICE_START_REFUSED) {
            const uint8_t reason[2] = {3, 0}, detail[4] = {6, 0, 33, 0};
            add_result(reply, 0x0E);
            add_value(reply, 0x10, reason, sizeof(reason));
            add_value(reply, 0x11, detail, sizeof(detail));
            break;
        }
        s->is_started = 1;
        s->starts++;
        add_result(reply, 0);
        if (s->scenario != SERVICE_NO_HANDLE) add32(reply, 0x01, HANDLE);
        if (s->scenario == SERVICE_LATE_START) {
            end_message(reply);
            s->late = *reply;
            return 0;
        }
        break;
    case DATA_STOP:
        value = find_value(request, 0x01, 4);
        if (!has_only(request, "\x01") || !value || get32(value) != HANDLE || !s->is_started) s->problems++;
        s->is_started = 0;
        s->stops++;
        add_result(reply, 0);
        break;
    case DATA_STATUS: {
        const uint8_t state = s->is_started ? 2 : 1;
        if (request->length != 7) s->problems++;
        add_result(reply, 0);
        add_value(reply, 0x01, &state, 1);
        break;
    }
    case DATA_SETTINGS:
        value = find_value(request, 0x10, 4);
        if (!value || get32(value) != 0x2318 || !s->is_started) s->problems++;
        add_result(reply, 0);
        if (s->scenario != SERVICE_NO_ADDRESS) add32(reply, 0x1E, ntohl(inet_addr(OWN_ADDRESS)));
        add_value(reply, 0x14, "test.apn", 8);
        add32(reply, 0x15, ntohl(inet_addr(FAR_DNS)));
        add32(reply, 0x29, 1410);
        break;
    default:
        s->problems++;
        add_result(reply, 0x47);
    }
    end_message(reply);
    return 1;
}

void stand_in_loss(struct message *m)
{
    const uint8_t state[2] = {1, 0}, reason[2] = {2, 0};
    begin_message(m, 4, 0, DATA_STATUS);
    add_value(m, 0x01, state, sizeof(state));
    add_value(m, 0x10, reason, sizeof(reason));
    end_message(m);
}

int dns_answer(const uint8_t *query, size_t length, uint8_t *reply, size_t size)
{
    static const uint8_t record[12] = {0xC0, 12, 0, 1, 0, 1, 0, 0, 0, 30, 0, 4};
    size_t at = 12;
    int is_missing = 0;
    if (length < 17 || length + 16 > size) return 0;
    while (at < length && query[at]) {
        if (query[at] == 6 && at + 7 <= length && memcmp(query + at + 1, "silent", 6) == 0) return 0;
        if (query[at] == 7 && at + 8 <= length && memcmp(query + at + 1, "missing", 7) == 0) is_missing = 1;
        at += query[at] + 1u;
    }
    if (at + 5 > length) return 0;
    at += 5;
    memcpy(reply, query, at);
    reply[2] = 0x81;
    reply[3] = is_missing ? 0x83 : 0x80;
    reply[7] = is_missing ? 0 : 1;
    memset(reply + 8, 0, 4);
    if (is_missing) return (int)at;
    uint32_t address = inet_addr(FAR_ADDRESS);
    memcpy(reply + at, record, sizeof(record));
    memcpy(reply + at + sizeof(record), &address, 4);
    return (int)(at + 16);
}

int send_all(socket_t fd, const void *data, size_t length)
{
    const uint8_t *p = data;
    while (length > 0) {
        int n = net_send(fd, p, length);
        if (n <= 0) return -1;
        p += n;
        length -= (size_t)n;
    }
    return 0;
}

int receive_all(socket_t fd, void *data, size_t length)
{
    uint8_t *p = data;
    while (length > 0) {
        if (!wait_socket(fd, POLLIN, 20000, 0)) return -1;
        int n = net_receive(fd, p, length, 0);
        if (n <= 0) return -1;
        p += n;
        length -= (size_t)n;
    }
    return 0;
}

socket_t relay_client(unsigned int port, const uint8_t *token, uint8_t operation, const void *body, size_t length)
{
    struct sockaddr_in to = {.sin_family = AF_INET, .sin_port = htons((uint16_t)port), .sin_addr.s_addr = htonl(INADDR_LOOPBACK)};
    uint8_t request[RELAY_HEAD + 600];
    socket_t fd = socket(AF_INET, SOCK_STREAM, 0);
    if (fd == NO_SOCKET) return NO_SOCKET;
    memcpy(request, "MTD1", 4);
    memcpy(request + 4, token, TOKEN_BYTES);
    request[RELAY_HEAD - 3] = operation;
    request[RELAY_HEAD - 2] = (uint8_t)(length >> 8);
    request[RELAY_HEAD - 1] = (uint8_t)length;
    if (length) memcpy(request + RELAY_HEAD, body, length);
    if (connect(fd, (struct sockaddr *)&to, sizeof(to)) == 0 && send_all(fd, request, RELAY_HEAD + length) == 0) return fd;
    close_socket(fd);
    return NO_SOCKET;
}

int relay_connect(unsigned int port, const uint8_t *token, const char *address, unsigned int to_port, socket_t *link)
{
    uint8_t body[6], code;
    uint32_t to = inet_addr(address);
    memcpy(body, &to, 4);
    body[4] = (uint8_t)(to_port >> 8);
    body[5] = (uint8_t)to_port;
    socket_t fd = relay_client(port, token, RELAY_CONNECT, body, sizeof(body));
    if (fd == NO_SOCKET) return -1;
    int result = receive_all(fd, &code, 1) < 0 ? -1 : code;
    if (result == ANSWER_OK && link) *link = fd;
    else close_socket(fd);
    return result;
}

int relay_echo(socket_t link, size_t size)
{
    uint8_t *data = malloc(size), *back = malloc(size + 65536), head[3];
    size_t sent = 0, received = 0;
    int is_ok = 0, is_ended = 0;
    if (!data || !back) goto end;
    for (size_t i = 0; i < size; i++) data[i] = (uint8_t)(i * 31 + i / 251);
    while (!is_ended) {
        if (sent < size) {
            size_t n = size - sent < 12000 ? size - sent : 12000;
            head[0] = FRAME_DATA;
            head[1] = (uint8_t)(n >> 8);
            head[2] = (uint8_t)n;
            if (send_all(link, head, 3) < 0 || send_all(link, data + sent, n) < 0) goto end;
            sent += n;
            if (sent == size) {
                const uint8_t last[3] = {FRAME_END};
                if (send_all(link, last, 3) < 0) goto end;
            }
        }
        while (!is_ended && (sent == size || received + 100000 < sent)) {
            if (receive_all(link, head, 3) < 0 || head[0] == FRAME_RESET) goto end;
            if (head[0] == FRAME_END) is_ended = 1;
            size_t n = (size_t)(head[1] << 8 | head[2]);
            if (received + n > size || receive_all(link, back + received, n) < 0) goto end;
            received += n;
        }
    }
    is_ok = received == size && memcmp(data, back, size) == 0;
end:
    free(data);
    free(back);
    return is_ok ? 0 : -1;
}

int relay_lookup(unsigned int port, const uint8_t *token, const char *name, struct in_addr *found)
{
    uint8_t query[300] = {0x12, 0x34, 1, 0, 0, 1}, head[7], reply[4096];
    size_t at = 12;
    while (*name) {
        size_t n = strcspn(name, ".");
        query[at++] = (uint8_t)n;
        memcpy(query + at, name, n);
        at += n;
        name += n;
        if (*name == '.') name++;
    }
    query[at + 2] = 1;
    query[at + 4] = 1;
    socket_t fd = relay_client(port, token, RELAY_LOOKUP, query, at + 5);
    if (fd == NO_SOCKET) return -1;
    int result = -1;
    if (receive_all(fd, head, 1) == 0) result = head[0];
    if (result == ANSWER_OK) {
        size_t length = 0;
        if (receive_all(fd, head + 1, 6) == 0) length = (size_t)(head[5] << 8 | head[6]);
        if (length < 12 || length > sizeof(reply) || receive_all(fd, reply, length) < 0) result = -1;
        else if (find_address(reply, length, found) < 0) result = 100 + (reply[3] & 15);
    }
    close_socket(fd);
    return result;
}

int relay_status(unsigned int port, const uint8_t *token, uint64_t *sent, uint64_t *received)
{
    uint8_t reply[23];
    socket_t fd = relay_client(port, token, RELAY_STATUS, NULL, 0);
    if (fd == NO_SOCKET) return -1;
    int result = receive_all(fd, reply, sizeof(reply)) < 0 ? -1 : reply[0];
    close_socket(fd);
    *sent = *received = 0;
    for (int i = 0; i < 8; i++) {
        *sent = *sent << 8 | reply[1 + i];
        *received = *received << 8 | reply[9 + i];
    }
    return result;
}
