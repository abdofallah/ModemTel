#include "modem.h"

#include <errno.h>
#include <fcntl.h>
#include <poll.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/prctl.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/time.h>
#include <sys/un.h>
#include <time.h>
#include <unistd.h>

#define AF_MSM_IPC 27
#define ADDRESS_BY_ID 2
#define MAX_SERVERS 4
#define MAX_CLIENTS 8
#define CHECK_MS 10000
#define ANSWER_MS 3000

struct ipc_port { uint32_t node; uint32_t port; };
struct ipc_name { uint32_t service; uint32_t instance; };
struct ipc_address {
    unsigned char type;
    union { struct ipc_port port; struct ipc_name name; } value;
};
struct sockaddr_ipc {
    unsigned short family;
    struct ipc_address address;
    unsigned char reserved;
};
struct ipc_server { uint32_t node; uint32_t port; uint32_t service; uint32_t instance; };
struct ipc_lookup {
    struct ipc_name name;
    int size;
    int found;
    uint32_t mask;
    struct ipc_server servers[MAX_SERVERS];
};

#define IPC_LOOKUP _IOC(_IOC_READ | _IOC_WRITE, 0xc3, 0x2, sizeof(struct sockaddr_ipc))

struct link {
    int fd;
    struct server server;
    int64_t next_at;
    int64_t answer_by;
};

struct client {
    int fd;
    int is_waiting;
    struct request request;
    int64_t from;
};

char run_dir[64] = "/run/modemtel-keys";
int retry_ms = 2000;
int idle_ms = 600000;

static volatile sig_atomic_t stopping;

static void on_signal(int number)
{
    (void)number;
    stopping = 1;
}

int64_t now_ms(void)
{
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (int64_t)t.tv_sec * 1000 + t.tv_nsec / 1000000;
}

int is_empty(int error) { return error == EAGAIN || error == ENOMSG || error == EINTR; }

static const char *path_of(const char *name)
{
    static char path[96];
    snprintf(path, sizeof(path), "%s/%s", run_dir, name);
    return path;
}

static int find_servers(int fd, uint32_t service, struct ipc_lookup *lookup)
{
    memset(lookup, 0, sizeof(*lookup));
    lookup->name.service = service;
    lookup->size = MAX_SERVERS;
    if (ioctl(fd, (int)IPC_LOOKUP, lookup) < 0) return -1;
    return lookup->found < MAX_SERVERS ? lookup->found : MAX_SERVERS;
}

static int ipc_open(uint32_t service, struct server *server)
{
    struct ipc_lookup lookup;
    int fd = socket(AF_MSM_IPC, SOCK_DGRAM | SOCK_CLOEXEC, 0);
    if (fd < 0) return -1;
    int found = find_servers(fd, service, &lookup);
    if (found < 1) {
        int error = errno;
        close(fd);
        errno = error;
        return found < 0 ? -1 : NOT_FOUND;
    }
    *server = (struct server){lookup.servers[0].node, lookup.servers[0].port};
    return fd;
}

static int ipc_is_there(int fd, uint32_t service, const struct server *server)
{
    struct ipc_lookup lookup;
    int found = find_servers(fd, service, &lookup);
    for (int i = 0; i < found; i++)
        if (lookup.servers[i].node == server->node && lookup.servers[i].port == server->port) return 1;
    return 0;
}

static int ipc_send(int fd, const struct server *server, const uint8_t *data, size_t length)
{
    struct sockaddr_ipc to = {.family = AF_MSM_IPC};
    to.address.type = ADDRESS_BY_ID;
    to.address.value.port.node = server->node;
    to.address.value.port.port = server->port;
    return sendto(fd, data, length, MSG_DONTWAIT, (struct sockaddr *)&to, sizeof(to)) < 0 ? -1 : 0;
}

static long ipc_receive(int fd, const struct server *server, uint8_t *data, size_t size)
{
    struct sockaddr_ipc from = {0};
    socklen_t length = sizeof(from);
    ssize_t n = recvfrom(fd, data, size, MSG_DONTWAIT, (struct sockaddr *)&from, &length);
    if (n < 0) return is_empty(errno) ? 0 : -1;
    return from.address.value.port.node == server->node && from.address.value.port.port == server->port ? (long)n : 0;
}

const struct transport modem_transport = {ipc_open, ipc_is_there, ipc_send, ipc_receive};

static void close_link(struct link *link, int64_t next_at)
{
    if (link->fd >= 0) close(link->fd);
    link->fd = -1;
    link->next_at = next_at;
    link->answer_by = 0;
}

static int send_registration(const struct transport *t, struct link *voice, uint8_t is_on)
{
    const uint8_t request[] = {0, (uint8_t)(2 - is_on), 0, REGISTER, 0, 8, 0, 0x10, 1, 0, is_on, 0x13, 1, 0, is_on};
    return t->send(voice->fd, &voice->server, request, sizeof(request));
}

static void set_problem(struct keys *k, int problem, int code)
{
    k->step = STEP_SEARCH;
    k->problem = problem;
    k->code = code;
}

static void lose_voice(struct link *voice, struct keys *k, int64_t now, int problem, int code)
{
    set_problem(k, problem, code);
    close_link(voice, now + retry_ms);
    k->is_registered = 0;
    keys_forget(k);
}

static void care_for_voice(const struct transport *t, struct link *voice, struct keys *k, int64_t now)
{
    if (voice->fd < 0) {
        if (now < voice->next_at) return;
        int fd = t->open(SERVICE_VOICE, &voice->server);
        if (fd < 0) {
            set_problem(k, fd == NOT_FOUND ? PROBLEM_NOT_FOUND : PROBLEM_SOCKET, fd == NOT_FOUND ? 0 : errno);
            voice->next_at = now + retry_ms;
            return;
        }
        voice->fd = fd;
        k->tries++;
        if (send_registration(t, voice, 1) < 0) {
            lose_voice(voice, k, now, PROBLEM_SEND, errno);
            return;
        }
        k->step = STEP_SENT;
        voice->answer_by = now + ANSWER_MS;
        voice->next_at = now + CHECK_MS;
        return;
    }
    if (voice->answer_by && now > voice->answer_by) lose_voice(voice, k, now, PROBLEM_NO_ANSWER, 0);
    else if (now >= voice->next_at) {
        voice->next_at = now + CHECK_MS;
        if (!t->is_there(voice->fd, SERVICE_VOICE, &voice->server)) lose_voice(voice, k, now - retry_ms, PROBLEM_MOVED, 0);
    }
}

static void care_for_device(const struct transport *t, struct link *device, struct keys *k, int64_t now)
{
    if (k->imei[0]) {
        if (device->fd >= 0) close_link(device, 0);
        return;
    }
    if (device->fd >= 0 && now > device->answer_by) close_link(device, now + (device->answer_by ? retry_ms : CHECK_MS));
    if (device->fd >= 0 || now < device->next_at) return;

    const uint8_t request[] = {0, 1, 0, GET_IDS, 0, 0, 0};
    device->fd = t->open(SERVICE_DEVICE, &device->server);
    if (device->fd < 0 || t->send(device->fd, &device->server, request, sizeof(request)) < 0) close_link(device, now + retry_ms);
    else device->answer_by = now + ANSWER_MS;
}

static void read_voice(const struct transport *t, struct link *voice, struct keys *k)
{
    uint8_t data[4096];
    long n;
    while (voice->fd >= 0 && (n = t->receive(voice->fd, &voice->server, data, sizeof(data))) != 0) {
        int error = errno;
        int64_t now = now_ms();
        if (n < 0) {
            lose_voice(voice, k, now, PROBLEM_RECEIVE, error);
        } else if (data[0] == 2 && message_id(data, (size_t)n) == REGISTER) {
            int result = read_result(data, (size_t)n);
            if (result == 0) {
                voice->answer_by = 0;
                k->is_registered = 1;
                k->step = STEP_REGISTERED;
            } else {
                lose_voice(voice, k, now + CHECK_MS, PROBLEM_REFUSED, result - 1);
            }
        } else {
            keys_message(k, data, (size_t)n, now);
        }
    }
    explicit_bzero(data, sizeof(data));
}

static void read_device(const struct transport *t, struct link *device, struct keys *k)
{
    uint8_t data[4096];
    long n = t->receive(device->fd, &device->server, data, sizeof(data));
    if (n < 0) close_link(device, now_ms() + retry_ms);
    else if (n > 0 && data[0] == 2 && message_id(data, (size_t)n) == GET_IDS && read_imei(data, (size_t)n, k->imei) < 0) device->answer_by = 0;
}

static void write_all(int fd, const char *text, size_t length)
{
    while (length > 0) {
        ssize_t n = write(fd, text, length);
        if (n <= 0) return;
        text += n;
        length -= (size_t)n;
    }
}

static void answer(struct client *client, struct keys *k, int64_t now)
{
    static char text[MAX_REPLY];
    size_t length = keys_reply(k, &client->request, now, now - client->from, text, sizeof(text));
    write_all(client->fd, text, length);
    explicit_bzero(text, length);
    close(client->fd);
    client->fd = -1;
}

static void accept_client(int server, struct client clients[MAX_CLIENTS], int64_t now)
{
    int fd = accept4(server, NULL, NULL, SOCK_CLOEXEC);
    if (fd < 0) return;
    struct timeval limit = {.tv_sec = 1};
    setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &limit, sizeof(limit));
    setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &limit, sizeof(limit));

    char text[128];
    ssize_t n = recv(fd, text, sizeof(text) - 1, 0);
    struct request request;
    if (n > 0) text[n] = 0;
    if (n <= 0 || parse_request(text, &request) < 0) {
        close(fd);
        return;
    }
    int slot = 0;
    for (int i = 0; i < MAX_CLIENTS; i++) {
        if (clients[i].fd < 0) {
            slot = i;
            break;
        }
        if (clients[i].from < clients[slot].from) slot = i;
    }
    if (clients[slot].fd >= 0) close(clients[slot].fd);
    clients[slot] = (struct client){fd, 1, request, now};
}

static int open_server(void)
{
    struct sockaddr_un address = {.sun_family = AF_UNIX};
    snprintf(address.sun_path, sizeof(address.sun_path), "%s", path_of("socket"));
    unlink(address.sun_path);
    int fd = socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC | SOCK_NONBLOCK, 0);
    if (fd < 0) return -1;
    if (bind(fd, (struct sockaddr *)&address, sizeof(address)) == 0 && listen(fd, 8) == 0) return fd;
    close(fd);
    return -1;
}

static int serve(const struct transport *t)
{
    static struct keys k;
    struct link voice = {.fd = -1}, device = {.fd = -1};
    struct client clients[MAX_CLIENTS];
    uint64_t run = 0;
    int random = open("/dev/urandom", O_RDONLY | O_CLOEXEC);
    int server = open_server();
    if (random < 0 || read(random, &run, sizeof(run)) != sizeof(run) || server < 0) return 1;
    close(random);
    keys_init(&k, run);
    for (int i = 0; i < MAX_CLIENTS; i++) clients[i].fd = -1;
    int64_t contact_at = now_ms();

    while (!stopping && now_ms() - contact_at < idle_ms) {
        int64_t now = now_ms();
        care_for_voice(t, &voice, &k, now);
        care_for_device(t, &device, &k, now);
        keys_expire(&k, now);

        int timeout = retry_ms < 1000 ? retry_ms : 1000;
        for (int i = 0; i < MAX_CLIENTS; i++) {
            if (clients[i].fd < 0) continue;
            int64_t left = clients[i].from + clients[i].request.wait_ms - now;
            if (left <= 0 || keys_has_new(&k, &clients[i].request)) answer(&clients[i], &k, now);
            else if (left < timeout) timeout = (int)left;
        }

        struct pollfd wait[3 + MAX_CLIENTS] = {{server, POLLIN, 0}, {voice.fd, POLLIN, 0}, {device.fd, POLLIN, 0}};
        for (int i = 0; i < MAX_CLIENTS; i++) wait[3 + i] = (struct pollfd){clients[i].fd, POLLRDHUP, 0};
        if (poll(wait, 3 + MAX_CLIENTS, timeout) <= 0) continue;
        if (wait[1].revents) {
            if (wait[1].revents & POLLIN) read_voice(t, &voice, &k);
            else lose_voice(&voice, &k, now_ms(), PROBLEM_CLOSED, wait[1].revents);
        }
        if (wait[2].revents) {
            if (wait[2].revents & POLLIN) read_device(t, &device, &k);
            else close_link(&device, now_ms() + retry_ms);
        }
        for (int i = 0; i < MAX_CLIENTS; i++) {
            if (!wait[3 + i].revents || clients[i].fd < 0) continue;
            close(clients[i].fd);
            clients[i].fd = -1;
        }
        if (wait[0].revents) {
            contact_at = now_ms();
            accept_client(server, clients, contact_at);
        }
    }

    if (voice.fd >= 0 && send_registration(t, &voice, 0) == 0) {
        struct pollfd wait = {voice.fd, POLLIN, 0};
        poll(&wait, 1, 500);
    }
    close_link(&voice, 0);
    close_link(&device, 0);
    keys_forget(&k);
    unlink(path_of("socket"));
    return 0;
}

static pid_t lock_owner(void)
{
    struct flock lock = {.l_type = F_WRLCK, .l_whence = SEEK_SET};
    int fd = open(path_of("lock"), O_RDWR | O_CLOEXEC);
    if (fd < 0) return 0;
    int result = fcntl(fd, F_GETLK, &lock);
    close(fd);
    return result < 0 || lock.l_type == F_UNLCK ? 0 : lock.l_pid;
}

int ask(const char *request, char *reply, size_t size)
{
    struct sockaddr_un address = {.sun_family = AF_UNIX};
    snprintf(address.sun_path, sizeof(address.sun_path), "%s", path_of("socket"));
    int fd = socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
    if (fd < 0) return -1;
    struct timeval limit = {.tv_sec = 25};
    setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &limit, sizeof(limit));
    size_t used = 0;
    if (connect(fd, (struct sockaddr *)&address, sizeof(address)) == 0 && send(fd, request, strlen(request), MSG_NOSIGNAL) > 0) {
        ssize_t n;
        while (used < size - 1 && (n = recv(fd, reply + used, size - 1 - used, 0)) > 0) used += (size_t)n;
    }
    close(fd);
    reply[used] = 0;
    return used >= 4 && strcmp(reply + used - 4, "end\n") == 0 ? 0 : -1;
}

int start(const struct transport *transport)
{
    char reply[MAX_REPLY];
    mkdir(run_dir, 0700);
    if (lock_owner() > 0) return ask("info", reply, sizeof(reply)) == 0 ? 0 : -1;

    signal(SIGHUP, SIG_IGN);
    pid_t child = fork();
    if (child < 0) return -1;
    if (child == 0) {
        setsid();
        prctl(PR_SET_DUMPABLE, 0);
        int null = open("/dev/null", O_RDWR);
        for (int i = 0; i < 3; i++) dup2(null, i);
        if (null > 2) close(null);
        struct sigaction action = {.sa_handler = on_signal};
        sigaction(SIGTERM, &action, NULL);
        sigaction(SIGINT, &action, NULL);
        signal(SIGPIPE, SIG_IGN);

        struct flock lock = {.l_type = F_WRLCK, .l_whence = SEEK_SET};
        int lock_fd = open(path_of("lock"), O_RDWR | O_CREAT | O_CLOEXEC, 0600);
        if (lock_fd < 0 || fcntl(lock_fd, F_SETLK, &lock) < 0) _exit(1);
        _exit(serve(transport));
    }
    for (int i = 0; i < 50; i++) {
        usleep(100000);
        if (ask("info", reply, sizeof(reply)) == 0) return 0;
    }
    return -1;
}

int stop(void)
{
    pid_t owner = lock_owner();
    if (owner > 0) kill(owner, SIGTERM);
    for (int i = 0; i < 40 && lock_owner() > 0; i++) usleep(100000);
    owner = lock_owner();
    if (owner > 0) kill(owner, SIGKILL);
    for (int i = 0; i < 10 && lock_owner() > 0; i++) usleep(100000);
    if (lock_owner() > 0) return -1;
    unlink(path_of("socket"));
    unlink(path_of("lock"));
    return 0;
}

static int show_status(void)
{
    char reply[MAX_REPLY];
    pid_t owner = lock_owner();
    if (owner <= 0 || ask("info", reply, sizeof(reply)) < 0) {
        puts(owner > 0 ? "running, but it does not answer" : "not running");
        return 1;
    }
    static const char *const steps[] = {"looking for the service", "registration sent, no answer yet", "registered"};
    static const char *const problems[] = {"none", "socket or lookup failed", "service not found", "registration not sent", "registration refused", "no answer to the registration", "receiving failed", "connection closed", "service moved"};
    unsigned int last = 0, overflow = 0, others = 0, tries = 0, step = 0, problem = 0;
    int code = 0, other = 0, calls = 0;
    sscanf(reply, "keys version=%*s run=%*s service=%*d step=%u problem=%u code=%d tries=%u", &step, &problem, &code, &tries);
    const char *counts = strstr(reply, " last=");
    if (counts) sscanf(counts, " last=%u overflow=%u others=%u other=%d", &last, &overflow, &others, &other);
    for (const char *line = reply; (line = strstr(line, "\ncall=")); line++) calls++;
    printf("running pid=%d version=" VERSION "\n", (int)owner);
    printf("voice service: %s, registrations sent: %u\n", step < 3 ? steps[step] : "unknown", tries);
    printf("last problem: %s", problem < 9 ? problems[problem] : "unknown");
    if (problem) printf(", code %d", code);
    putchar('\n');
    printf("IMEI: %s\n", strstr(reply, " imei=none ") ? "not read" : "read");
    printf("calls: %d, received keys since the start: %u, lost: %u\n", calls, last, overflow);
    printf("other events: %u", others);
    if (others) printf(", last number %d", other);
    putchar('\n');
    return 0;
}

int main(int argc, char **argv)
{
    const char *command = argc > 1 ? argv[1] : "";
    if (strcmp(command, "read") == 0 || strcmp(command, "info") == 0) {
        char request[128] = "", reply[MAX_REPLY];
        for (int i = 1; i < argc; i++) {
            size_t used = strlen(request);
            snprintf(request + used, sizeof(request) - used, "%s%s", i > 1 ? " " : "", argv[i]);
        }
        struct request check;
        if (parse_request(request, &check) == 0) {
            if (lock_owner() <= 0) return puts("not running") < 0 ? 2 : 1;
            if (ask(request, reply, sizeof(reply)) < 0) return puts("no answer") < 0 ? 2 : 1;
            fputs(reply, stdout);
            return 0;
        }
    }
    if (argc == 2) {
        if (strcmp(command, "start") == 0) {
            int result = start(&modem_transport);
            puts(result == 0 ? "started" : "result: failed");
            return result != 0;
        }
        if (strcmp(command, "stop") == 0) {
            int result = stop();
            puts(result == 0 ? "stopped" : "result: failed");
            return result != 0;
        }
        if (strcmp(command, "status") == 0) return show_status();
        if (strcmp(command, "self-test") == 0) return self_test();
        if (strcmp(command, "version") == 0) return puts(VERSION) < 0;
    }
    fprintf(stderr, "usage: %s start | stop | status | info | read run=ID after=N wait=MS | self-test | version\n", argv[0]);
    return 2;
}
