#ifndef CORE_H
#define CORE_H

#ifdef _WIN32

#include <winsock2.h>
#include <ws2tcpip.h>
#define NO_SOCKET INVALID_SOCKET
#define MSG_NOSIGNAL 0
#define MSG_DONTWAIT 0
#define SHUT_WR SD_SEND
#define NET_ERROR(name) WSA##name
#define CONNECT_PENDING WSAEWOULDBLOCK
#define poll WSAPoll
typedef SOCKET socket_t;

#else

#include <arpa/inet.h>
#include <errno.h>
#include <fcntl.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <poll.h>
#include <sys/socket.h>
#include <unistd.h>
#define NO_SOCKET (-1)
#define NET_ERROR(name) name
#define CONNECT_PENDING EINPROGRESS
typedef int socket_t;

#endif

#include <signal.h>
#include <stddef.h>
#include <stdint.h>

#define SERVICE_DATA 1
#define SERVICE_NETWORK 3
#define DATA_START 0x0020
#define DATA_STOP 0x0021
#define DATA_STATUS 0x0022
#define DATA_SETTINGS 0x002D
#define DATA_BIND_PORT 0x0089
#define DATA_BIND_MUX 0x00A2
#define NETWORK_SERVING 0x0024

#define MAX_LINKS 256
#define TOKEN_BYTES 32
#define RELAY_HEAD (4 + TOKEN_BYTES + 3)

enum { RELAY_CONNECT = 1, RELAY_LOOKUP, RELAY_STATUS, RELAY_STOP };
enum { ANSWER_OK, ANSWER_REFUSED, ANSWER_UNREACHABLE, ANSWER_TIMEOUT, ANSWER_FAILED, ANSWER_FORBIDDEN };
enum { FRAME_DATA, FRAME_END, FRAME_RESET };

struct service {
    socket_t fd;
    uint8_t address[64];
    int address_length;
    uint16_t transaction;
};

struct session {
    volatile uint32_t handle;
    volatile uint32_t has_handle;
    volatile uint32_t start_transaction;
    volatile uint32_t is_lost;
    volatile uint32_t is_ready;
    volatile int32_t worker;
};

struct address_info {
    struct in_addr address;
    struct in_addr dns[2];
    int dns_count;
    unsigned int mtu;
};

struct limits {
    int reply_ms;
    int start_ms;
    int late_start_ms;
    int connect_ms;
    int lookup_ms;
    int request_ms;
    int pc_silence_ms;
};

struct platform {
    socket_t (*open_socket)(int type);
    int (*is_own_address)(struct in_addr address);
    void (*read_counters)(uint64_t *sent, uint64_t *received);
    void (*redirect)(struct sockaddr_in *to);
    void (*on_ready)(unsigned int port, const uint8_t *token);
};

struct message {
    uint8_t bytes[4096];
    size_t length;
};

extern volatile sig_atomic_t stopping;
extern struct session *session;
extern const struct platform *platform;
extern struct limits limits;
extern int64_t relay_end;

__attribute__((format(printf, 1, 2))) void say(const char *format, ...);

int64_t now_ms(void);
int last_error(void);
const char *error_text(int error);
void close_socket(socket_t fd);
int set_nonblocking(socket_t fd);
int set_option(socket_t fd, int level, int name, const void *value, size_t length);
int net_send(socket_t fd, const void *data, size_t length);
int net_receive(socket_t fd, void *data, size_t length, int flags);
int wait_socket(socket_t fd, short events, int timeout_ms, int can_stop);

uint16_t get16(const uint8_t *p);
uint32_t get32(const uint8_t *p);
void begin_message(struct message *m, uint8_t kind, uint16_t transaction, uint16_t id);
void add_value(struct message *m, uint8_t type, const void *data, size_t length);
void end_message(struct message *m);
const uint8_t *find_value(const struct message *m, uint8_t type, size_t minimum);
int is_complete(struct message *m, size_t received);

int ask_state(struct service *s);
int check_network(struct service *s, int allow_roaming);
int bind_data_port(struct service *s, const char *how);
int start_network(struct service *s, const char *apn, int allow_roaming);
int read_settings(struct service *s, struct address_info *info);
void stop_network(struct service *s);

int find_address(const uint8_t *reply, size_t length, struct in_addr *found);
int probe_lookup(const struct address_info *info, struct in_addr *found);
int probe_data(const struct address_info *info);
int run_relay(struct service *data, const struct address_info *info, const uint8_t *token);

#endif
