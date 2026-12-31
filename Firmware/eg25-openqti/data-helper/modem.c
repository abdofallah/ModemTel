#include "modem.h"

#include <ifaddrs.h>
#include <net/if.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/mman.h>
#include <sys/prctl.h>
#include <sys/stat.h>
#include <sys/wait.h>

#include <linux/fib_rules.h>
#include <linux/netlink.h>
#include <linux/rtnetlink.h>

#define VERSION "0.3.1"
#define LOCK_FILE RUN_DIR "/lock"
#define CHAIN "MODEMTEL_DATA"
#define CHAIN_FORWARD "MODEMTEL_DATA_FWD"
#define TABLE 7600
#define RULE_PRIORITY 7600

#define MODE_ETHERNET 1
#define MODE_IP 2
#define RMNET_SET_ETHERNET 0x89F1
#define RMNET_SET_IP 0x89F2
#define RMNET_GET_MODE 0x89F3

const char *active_file = RUN_DIR "/active";
int log_fd = -1;
int front_fd = -1;
int test_service = -1;

static struct { int mode; int ipv6_off; int mtu; } before;
static struct address_info network;

static void on_signal(int number)
{
    (void)number;
    stopping = 1;
}

void catch_signals(void)
{
    struct sigaction action = {.sa_handler = on_signal};
    sigaction(SIGTERM, &action, NULL);
    sigaction(SIGINT, &action, NULL);
    signal(SIGHUP, SIG_IGN);
    signal(SIGPIPE, SIG_IGN);
}

static void put(int fd, const char *text, size_t length)
{
    while (length > 0) {
        ssize_t n = write(fd, text, length);
        if (n <= 0) return;
        text += n;
        length -= (size_t)n;
    }
}

void say(const char *format, ...)
{
    char text[512];
    va_list arguments;
    va_start(arguments, format);
    int n = vsnprintf(text, sizeof(text) - 1, format, arguments);
    va_end(arguments);
    if (n < 0) return;
    if (n > (int)sizeof(text) - 2) n = (int)sizeof(text) - 2;
    text[n++] = '\n';
    if (log_fd >= 0) put(log_fd, text, (size_t)n);
    if (front_fd >= 0) put(front_fd, text, (size_t)n);
    if (log_fd < 0 && front_fd < 0) put(1, text, (size_t)n);
}

static int read_text(const char *path, char *text, size_t size)
{
    int fd = open(path, O_RDONLY | O_CLOEXEC);
    if (fd < 0) return -1;
    size_t length = 0;
    ssize_t n;
    while (length < size - 1 && (n = read(fd, text + length, size - 1 - length)) > 0) length += (size_t)n;
    close(fd);
    text[length] = 0;
    return 0;
}

static int write_text(const char *path, int flags, const char *text)
{
    int fd = open(path, O_WRONLY | O_CLOEXEC | flags, 0600);
    if (fd < 0) return -1;
    ssize_t n = write(fd, text, strlen(text));
    close(fd);
    return n == (ssize_t)strlen(text) ? 0 : -1;
}

static void read_counters(uint64_t *sent, uint64_t *received)
{
    char text[8192];
    unsigned long long in = 0, out = 0;
    *sent = *received = 0;
    if (read_text("/proc/net/dev", text, sizeof(text)) < 0) return;
    const char *line = strstr(text, DEVICE ":");
    while (line && line > text && line[-1] != ' ' && line[-1] != '\n') line = strstr(line + 1, DEVICE ":");
    if (!line || sscanf(line + sizeof(DEVICE), "%llu %*u %*u %*u %*u %*u %*u %*u %llu", &in, &out) != 2) return;
    *sent = out;
    *received = in;
}

int run_to(int out, char *const arguments[])
{
    pid_t child = fork();
    if (child < 0) return -1;
    if (child == 0) {
        int null = open("/dev/null", O_RDWR);
        dup2(null, 0);
        dup2(out < 0 ? null : out, 1);
        dup2(out < 0 ? null : out, 2);
        signal(SIGPIPE, SIG_DFL);
        execvp(arguments[0], arguments);
        _exit(127);
    }
    int64_t end = now_ms() + 10000;
    int status;
    while (waitpid(child, &status, WNOHANG) == 0) {
        if (now_ms() > end) {
            kill(child, SIGKILL);
            waitpid(child, &status, 0);
            return -1;
        }
        usleep(5000);
    }
    return WIFEXITED(status) ? WEXITSTATUS(status) : -1;
}

static char *const tools[] = {"iptables", "ip6tables"};

static void remove_firewall_of(char *tool)
{
    for (int i = 0; i < 4 && RUN(1, tool, "-D", "INPUT", "-i", DEVICE, "-j", CHAIN) == 0; i++) {}
    for (int i = 0; i < 4 && RUN(1, tool, "-D", "FORWARD", "-i", DEVICE, "-j", CHAIN_FORWARD) == 0; i++) {}
    for (int i = 0; i < 4 && RUN(1, tool, "-D", "FORWARD", "-o", DEVICE, "-j", CHAIN_FORWARD) == 0; i++) {}
    RUN(1, tool, "-F", CHAIN);
    RUN(1, tool, "-X", CHAIN);
    RUN(1, tool, "-F", CHAIN_FORWARD);
    RUN(1, tool, "-X", CHAIN_FORWARD);
}

static int has_firewall_of(char *tool)
{
    return RUN(1, tool, "-C", "INPUT", "-i", DEVICE, "-j", CHAIN) == 0
        && RUN(1, tool, "-C", CHAIN, "-j", "DROP") == 0
        && RUN(1, tool, "-C", "FORWARD", "-i", DEVICE, "-j", CHAIN_FORWARD) == 0
        && RUN(1, tool, "-C", "FORWARD", "-o", DEVICE, "-j", CHAIN_FORWARD) == 0
        && RUN(1, tool, "-C", CHAIN_FORWARD, "-j", "DROP") == 0;
}

static int add_firewall_of(char *tool)
{
    remove_firewall_of(tool);
    if (RUN(0, tool, "-N", CHAIN) != 0 || RUN(0, tool, "-N", CHAIN_FORWARD) != 0) return -1;
    if (RUN(0, tool, "-A", CHAIN, "-m", "conntrack", "--ctstate", "ESTABLISHED,RELATED", "-j", "ACCEPT") != 0
        && RUN(0, tool, "-A", CHAIN, "-m", "state", "--state", "ESTABLISHED,RELATED", "-j", "ACCEPT") != 0) return -1;
    if (RUN(0, tool, "-A", CHAIN, "-j", "DROP") != 0) return -1;
    if (RUN(0, tool, "-A", CHAIN_FORWARD, "-j", "DROP") != 0) return -1;
    if (RUN(0, tool, "-I", "INPUT", "1", "-i", DEVICE, "-j", CHAIN) != 0) return -1;
    if (RUN(0, tool, "-I", "FORWARD", "1", "-i", DEVICE, "-j", CHAIN_FORWARD) != 0) return -1;
    if (RUN(0, tool, "-I", "FORWARD", "1", "-o", DEVICE, "-j", CHAIN_FORWARD) != 0) return -1;
    return has_firewall_of(tool) ? 0 : -1;
}

int has_firewall(void)
{
    return has_firewall_of(tools[0]) && has_firewall_of(tools[1]);
}

void remove_firewall(void)
{
    remove_firewall_of(tools[0]);
    remove_firewall_of(tools[1]);
}

int add_firewall(void)
{
    for (int i = 0; i < 2; i++) {
        if (add_firewall_of(tools[i]) == 0) {
            say("firewall: %s rules are in place", tools[i]);
            continue;
        }
        say("firewall: %s rules could not be added, see " LOG_FILE, tools[i]);
        remove_firewall();
        return -1;
    }
    return 0;
}

int save_rules(char *text, size_t size)
{
    char path[] = RUN_DIR "/rules";
    int fd = open(path, O_RDWR | O_CREAT | O_TRUNC | O_CLOEXEC, 0600);
    if (fd < 0) return -1;
    int result = 0;
    for (int i = 0; i < 2; i++) result |= run_to(fd, (char *const[]){tools[i], "-S", NULL});
    close(fd);
    if (result == 0) result = read_text(path, text, size);
    unlink(path);
    return result == 0 && text[0] ? 0 : -1;
}

struct netlink_request {
    struct nlmsghdr header;
    union {
        struct ifaddrmsg address;
        struct rtmsg route;
        struct fib_rule_hdr rule;
    } body;
    uint8_t space[256];
};

static void add_attribute(struct netlink_request *r, unsigned short type, const void *data, size_t length)
{
    struct rtattr *a = (struct rtattr *)((uint8_t *)r + NLMSG_ALIGN(r->header.nlmsg_len));
    a->rta_type = type;
    a->rta_len = (unsigned short)RTA_LENGTH(length);
    memcpy(RTA_DATA(a), data, length);
    r->header.nlmsg_len = (uint32_t)(NLMSG_ALIGN(r->header.nlmsg_len) + RTA_ALIGN(a->rta_len));
}

static int send_netlink(struct netlink_request *r)
{
    int fd = socket(AF_NETLINK, SOCK_RAW | SOCK_CLOEXEC, NETLINK_ROUTE);
    if (fd < 0) return -errno;
    struct timeval limit = {.tv_sec = 5};
    setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &limit, sizeof(limit));
    r->header.nlmsg_flags |= NLM_F_REQUEST | NLM_F_ACK;

    int result = -EIO;
    union {
        struct nlmsghdr header;
        uint8_t bytes[1024];
    } reply;
    if (send(fd, r, r->header.nlmsg_len, 0) == (ssize_t)r->header.nlmsg_len) {
        ssize_t n = recv(fd, &reply, sizeof(reply), 0);
        if (n >= (ssize_t)NLMSG_LENGTH(sizeof(struct nlmsgerr)) && reply.header.nlmsg_type == NLMSG_ERROR)
            result = ((struct nlmsgerr *)NLMSG_DATA(&reply.header))->error;
    }
    close(fd);
    return result;
}

int change_address(int is_add, const char *device, int family, const void *address, int prefix, uint8_t flags)
{
    struct netlink_request r = {0};
    size_t length = family == AF_INET ? 4 : 16;
    r.header.nlmsg_len = NLMSG_LENGTH(sizeof(r.body.address));
    r.header.nlmsg_type = is_add ? RTM_NEWADDR : RTM_DELADDR;
    r.header.nlmsg_flags = is_add ? NLM_F_CREATE | NLM_F_REPLACE : 0;
    r.body.address.ifa_family = (uint8_t)family;
    r.body.address.ifa_prefixlen = (uint8_t)prefix;
    r.body.address.ifa_flags = flags;
    r.body.address.ifa_index = if_nametoindex(device);
    add_attribute(&r, IFA_LOCAL, address, length);
    add_attribute(&r, IFA_ADDRESS, address, length);
    return send_netlink(&r);
}

int add_route(const char *device, uint32_t table, const struct in_addr *to, const struct in_addr *source)
{
    struct netlink_request r = {0};
    uint32_t index = if_nametoindex(device);
    r.header.nlmsg_len = NLMSG_LENGTH(sizeof(r.body.route));
    r.header.nlmsg_type = RTM_NEWROUTE;
    r.header.nlmsg_flags = NLM_F_CREATE | NLM_F_REPLACE;
    r.body.route.rtm_family = AF_INET;
    r.body.route.rtm_protocol = RTPROT_STATIC;
    r.body.route.rtm_scope = RT_SCOPE_LINK;
    r.body.route.rtm_type = RTN_UNICAST;
    if (to) {
        r.body.route.rtm_dst_len = 32;
        add_attribute(&r, RTA_DST, to, sizeof(*to));
    }
    add_attribute(&r, RTA_TABLE, &table, sizeof(table));
    add_attribute(&r, RTA_OIF, &index, sizeof(index));
    if (source) add_attribute(&r, RTA_PREFSRC, source, sizeof(*source));
    return send_netlink(&r);
}

static int change_rule(int is_add, uint32_t priority, const struct in_addr *source)
{
    struct netlink_request r = {0};
    uint32_t table = TABLE;
    r.header.nlmsg_len = NLMSG_LENGTH(sizeof(r.body.rule));
    r.header.nlmsg_type = is_add ? RTM_NEWRULE : RTM_DELRULE;
    r.header.nlmsg_flags = is_add ? NLM_F_CREATE | NLM_F_EXCL : 0;
    r.body.rule.family = AF_INET;
    r.body.rule.action = FR_ACT_TO_TBL;
    add_attribute(&r, FRA_TABLE, &table, sizeof(table));
    add_attribute(&r, FRA_PRIORITY, &priority, sizeof(priority));
    if (is_add && source) {
        r.body.rule.src_len = 32;
        add_attribute(&r, FRA_SRC, source, sizeof(*source));
    }
    if (is_add && !source) add_attribute(&r, FRA_OIFNAME, DEVICE, sizeof(DEVICE));
    return send_netlink(&r);
}

static int device_ioctl(const char *device, unsigned long request, struct ifreq *data)
{
    int fd = socket(AF_INET, SOCK_DGRAM | SOCK_CLOEXEC, 0);
    if (fd < 0) return -1;
    snprintf(data->ifr_name, sizeof(data->ifr_name), "%s", device);
    int result = ioctl(fd, (int)request, data);
    int error = errno;
    close(fd);
    errno = error;
    return result;
}

int is_link_up(const char *device)
{
    struct ifreq request = {0};
    if (device_ioctl(device, SIOCGIFFLAGS, &request) < 0) return -1;
    return request.ifr_flags & IFF_UP ? 1 : 0;
}

int set_link(const char *device, int is_up)
{
    struct ifreq request = {0};
    if (device_ioctl(device, SIOCGIFFLAGS, &request) < 0) return -1;
    request.ifr_flags = (short)(is_up ? request.ifr_flags | IFF_UP : request.ifr_flags & ~IFF_UP);
    return device_ioctl(device, SIOCSIFFLAGS, &request);
}

static int get_mtu(void)
{
    struct ifreq request = {0};
    return device_ioctl(DEVICE, SIOCGIFMTU, &request) < 0 ? -1 : request.ifr_mtu;
}

static int set_mtu(int mtu)
{
    struct ifreq request = {0};
    request.ifr_mtu = mtu;
    return device_ioctl(DEVICE, SIOCSIFMTU, &request);
}

static int get_mode(void)
{
    if (test_service >= 0) return MODE_ETHERNET;
    uint32_t mode[4] = {0};
    struct ifreq request = {0};
    request.ifr_data = (char *)mode;
    return device_ioctl(DEVICE, RMNET_GET_MODE, &request) < 0 ? -1 : (int)mode[0];
}

static int set_mode(int mode)
{
    if (test_service >= 0) return 0;
    struct ifreq request = {0};
    return device_ioctl(DEVICE, mode == MODE_IP ? RMNET_SET_IP : RMNET_SET_ETHERNET, &request);
}

#define AF_MSM_IPC 27
#define ADDRESS_BY_ID 2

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
    struct ipc_server servers[4];
};

#define IPC_LOOKUP _IOC(_IOC_READ | _IOC_WRITE, 0xc3, 0x2, sizeof(struct sockaddr_ipc))

static int find_service(uint32_t id, struct service *s)
{
    memset(s, 0, sizeof(*s));
    if (test_service >= 0) {
        s->fd = fcntl(test_service, F_DUPFD_CLOEXEC, 0);
        return 1;
    }
    s->fd = socket(AF_MSM_IPC, SOCK_DGRAM | SOCK_CLOEXEC, 0);
    if (s->fd < 0) return -1;
    struct timeval limit = {.tv_sec = 1};
    setsockopt(s->fd, SOL_SOCKET, SO_RCVTIMEO, &limit, sizeof(limit));

    struct ipc_lookup lookup = {.name.service = id, .size = 4};
    if (ioctl(s->fd, (int)IPC_LOOKUP, &lookup) < 0) return -1;
    if (lookup.found < 1) return 0;

    struct sockaddr_ipc to = {.family = AF_MSM_IPC};
    to.address.type = ADDRESS_BY_ID;
    to.address.value.port.node = lookup.servers[0].node;
    to.address.value.port.port = lookup.servers[0].port;
    memcpy(s->address, &to, sizeof(to));
    s->address_length = sizeof(to);
    return lookup.found;
}

static int check_registration(int allow_roaming)
{
    struct service s;
    int result = -1;
    if (find_service(SERVICE_NETWORK, &s) > 0) result = check_network(&s, allow_roaming);
    else say("network service: not found");
    if (s.fd >= 0) close(s.fd);
    return result;
}

static socket_t open_tied_socket(int type)
{
    int fd = socket(AF_INET, type | SOCK_NONBLOCK | SOCK_CLOEXEC, 0);
    if (fd >= 0 && setsockopt(fd, SOL_SOCKET, SO_BINDTODEVICE, DEVICE, sizeof(DEVICE)) < 0) {
        close(fd);
        return NO_SOCKET;
    }
    return fd;
}

static int is_own_address(struct in_addr address)
{
    struct ifaddrs *all, *one;
    int is_own = 0;
    if (getifaddrs(&all) < 0) return 1;
    for (one = all; one; one = one->ifa_next)
        if (one->ifa_addr && one->ifa_addr->sa_family == AF_INET && ((struct sockaddr_in *)one->ifa_addr)->sin_addr.s_addr == address.s_addr) is_own = 1;
    freeifaddrs(all);
    return is_own;
}

static void show_ready(unsigned int port, const uint8_t *token)
{
    char text[128];
    int n = snprintf(text, sizeof(text), "ready port=%u token=", port);
    for (int i = 0; i < TOKEN_BYTES; i++) n += snprintf(text + n, sizeof(text) - (size_t)n, "%02x", token[i]);
    text[n++] = '\n';
    if (front_fd >= 0) {
        put(front_fd, text, (size_t)n);
        close(front_fd);
        front_fd = -1;
    }
    session->is_ready = 1;
}

static const struct platform modem_platform = {open_tied_socket, is_own_address, read_counters, NULL, show_ready};

static int step(const char *what, int result)
{
    if (result == 0) return 0;
    say("%s: %s", what, strerror(result < -1 ? -result : errno));
    return -1;
}

int configure_device(const struct address_info *info)
{
    if (step("set mtu", set_mtu((int)info->mtu)) < 0) return -1;
    if (step("add rule for tied sockets", change_rule(1, RULE_PRIORITY, NULL)) < 0) return -1;
    if (step("add rule for the address", change_rule(1, RULE_PRIORITY + 1, &info->address)) < 0) return -1;
    if (step("add address", change_address(1, DEVICE, AF_INET, &info->address, 32, 0)) < 0) return -1;
    if (step("switch " DEVICE " on", set_link(DEVICE, 1)) < 0) return -1;
    if (step("add route", add_route(DEVICE, TABLE, NULL, &info->address)) < 0) return -1;
    say(DEVICE " is on. Only sockets tied to it can use it");
    return 0;
}

int clean_up(void)
{
    int is_up = 1;
    for (int i = 0; i < 20 && is_up != 0; i++) {
        set_link(DEVICE, 0);
        is_up = is_link_up(DEVICE);
        if (is_up != 0) usleep(100000);
    }
    struct ifaddrs *all, *one;
    if (getifaddrs(&all) == 0) {
        for (one = all; one; one = one->ifa_next)
            if (one->ifa_addr && one->ifa_addr->sa_family == AF_INET && strcmp(one->ifa_name, DEVICE) == 0) change_address(0, DEVICE, AF_INET, &((struct sockaddr_in *)one->ifa_addr)->sin_addr, 32, 0);
        freeifaddrs(all);
    }
    for (uint32_t priority = RULE_PRIORITY; priority <= RULE_PRIORITY + 1; priority++)
        for (int i = 0; i < 4 && change_rule(0, priority, NULL) == 0; i++) {}
    if (is_up != 0) {
        say("PROBLEM: " DEVICE " could not be switched off. The firewall rules stay. Restart the modem");
        return -1;
    }
    if (before.mode == MODE_ETHERNET && set_mode(MODE_ETHERNET) < 0) say(DEVICE " mode could not be set back: %s", strerror(errno));
    if (before.mtu > 0 && set_mtu(before.mtu) < 0) say(DEVICE " mtu could not be set back: %s", strerror(errno));
    if (!before.ipv6_off) write_text(IPV6_SWITCH, 0, "0");
    remove_firewall();
    unlink(active_file);
    say("cleaned up: " DEVICE " is off, own rules are removed");
    return 0;
}

static int prepare(const struct settings *o, struct service *data)
{
    char text[64];
    data->fd = -1;
    int is_up = is_link_up(DEVICE);
    if (is_up != 0) {
        say(is_up < 0 ? DEVICE ": not found" : DEVICE " is already on, so something else uses it. Nothing was changed");
        return -1;
    }
    if (access(active_file, F_OK) == 0) {
        say("an earlier run did not clean up. Use: stop");
        return -1;
    }
    if (find_service(SERVICE_DATA, data) < 1) {
        say("data service: not found");
        return -1;
    }
    if (check_registration(o->allow_roaming) < 0) return -1;

    before.mode = get_mode();
    before.mtu = get_mtu();
    before.ipv6_off = read_text(IPV6_SWITCH, text, sizeof(text)) < 0 || text[0] == '1';
    if (before.mode != MODE_ETHERNET && before.mode != MODE_IP) {
        say(DEVICE " mode could not be read: %s", strerror(errno));
        return -1;
    }
    snprintf(text, sizeof(text), "%d %d %d\n", before.mode, before.ipv6_off, before.mtu);
    if (write_text(active_file, O_CREAT | O_EXCL, text) < 0) {
        say("%s: %s", active_file, strerror(errno));
        unlink(active_file);
        return -1;
    }
    if (add_firewall() < 0) return -2;
    if (!before.ipv6_off && write_text(IPV6_SWITCH, 0, "1") < 0) {
        say("IPv6 could not be switched off on " DEVICE);
        return -2;
    }
    if (set_mode(MODE_IP) < 0) {
        say(DEVICE " could not be set to IP mode: %s", strerror(errno));
        return -2;
    }
    return 0;
}

static int work(struct service *data, const struct settings *o)
{
    if (bind_data_port(data, o->bind) < 0 || start_network(data, o->apn, o->allow_roaming) < 0) return -1;
    if (read_settings(data, &network) < 0 || configure_device(&network) < 0) return -1;

    if (o->dns) {
        network.dns_count = inet_pton(AF_INET, o->dns, &network.dns[0]);
        say("name server set by option: %s", o->dns);
    }

    if (o->is_relay) {
        uint8_t token[TOKEN_BYTES];
        int random = open("/dev/urandom", O_RDONLY | O_CLOEXEC);
        if (random < 0 || read(random, token, sizeof(token)) != sizeof(token)) return step("random token", -1);
        close(random);
        return run_relay(data, &network, token);
    }

    uint64_t sent[2], received[2];
    read_counters(&sent[0], &received[0]);
    int result = probe_data(&network);
    read_counters(&sent[1], &received[1]);
    say("counted by " DEVICE ": %llu bytes sent, %llu received", (unsigned long long)(sent[1] - sent[0]), (unsigned long long)(received[1] - received[0]));
    return result;
}

int supervise(const struct settings *o)
{
    struct service data;
    memset(session, 0, sizeof(*session));
    platform = &modem_platform;
    stopping = 0;
    relay_end = o->seconds ? now_ms() + (int64_t)o->seconds * 1000 : 0;
    if (o->seconds) say("modemtel-data " VERSION ", %s for at most %d s", o->is_relay ? "relay" : "probe", o->seconds);
    else say("modemtel-data " VERSION ", relay until the PC stops it or is silent");

    int prepared = prepare(o, &data);
    if (prepared < 0) {
        if (prepared == -2) clean_up();
        if (data.fd >= 0) close(data.fd);
        say("result: failed");
        return 1;
    }

    pid_t supervisor = getpid();
    pid_t worker = fork();
    if (worker == 0) {
        prctl(PR_SET_PDEATHSIG, SIGKILL);
        if (getppid() != supervisor) _exit(1);
        _exit(work(&data, o) == 0 ? 0 : 1);
    }
    session->worker = worker;

    int status = 1 << 8;
    int64_t kill_at = 0;
    while (worker > 0 && waitpid(worker, &status, WNOHANG) == 0) {
        int64_t now = now_ms();
        if (session->is_ready && front_fd >= 0) {
            close(front_fd);
            front_fd = -1;
        }
        if (!kill_at && (stopping || (relay_end && now > relay_end))) {
            say(stopping ? "stop requested" : "time limit reached");
            kill(worker, SIGTERM);
            kill_at = now + 5000;
        } else if (kill_at && now > kill_at) {
            say("the worker did not stop and is ended");
            kill(worker, SIGKILL);
            kill_at = now + 60000;
        }
        usleep(50000);
    }
    if (WIFSIGNALED(status)) say("the worker ended with signal %d", WTERMSIG(status));

    stop_network(&data);
    close(data.fd);
    int is_ok = clean_up() == 0 && WIFEXITED(status) && WEXITSTATUS(status) == 0;
    say("result: %s", is_ok ? "ok" : "failed");
    return is_ok ? 0 : 1;
}

static int take_lock(void)
{
    struct flock lock = {.l_type = F_WRLCK, .l_whence = SEEK_SET};
    mkdir(RUN_DIR, 0700);
    int fd = open(LOCK_FILE, O_RDWR | O_CREAT | O_CLOEXEC, 0600);
    return fd < 0 || fcntl(fd, F_SETLK, &lock) < 0 ? -1 : 0;
}

static pid_t lock_owner(void)
{
    struct flock lock = {.l_type = F_WRLCK, .l_whence = SEEK_SET};
    int fd = open(LOCK_FILE, O_RDWR | O_CLOEXEC);
    if (fd < 0) return 0;
    int result = fcntl(fd, F_GETLK, &lock);
    close(fd);
    return result < 0 || lock.l_type == F_UNLCK ? 0 : lock.l_pid;
}

static int open_log(void)
{
    log_fd = open(LOG_FILE, O_WRONLY | O_CREAT | O_TRUNC | O_APPEND | O_CLOEXEC, 0600);
    return log_fd;
}

static int command_start(const struct settings *o)
{
    int channel[2];
    if (pipe(channel) < 0) return 1;
    pid_t child = fork();
    if (child < 0) return 1;
    if (child > 0) {
        char text[512];
        ssize_t n;
        close(channel[1]);
        while ((n = read(channel[0], text, sizeof(text))) > 0) put(1, text, (size_t)n);
        return 0;
    }

    setsid();
    close(channel[0]);
    front_fd = channel[1];
    fcntl(front_fd, F_SETFD, FD_CLOEXEC);
    int null = open("/dev/null", O_RDWR);
    for (int i = 0; i < 3; i++) dup2(null, i);
    if (null > 2) close(null);
    catch_signals();
    srand((unsigned int)(now_ms() ^ getpid()));

    if (take_lock() < 0) {
        say("already running, or " RUN_DIR " cannot be written");
        say("result: failed");
        _exit(1);
    }
    open_log();
    _exit(supervise(o));
}

static int command_stop(void)
{
    pid_t owner = lock_owner();
    if (owner > 0) {
        kill(owner, SIGTERM);
        for (int i = 0; i < 700; i++) {
            if (lock_owner() != owner) {
                puts(access(active_file, F_OK) == 0 ? "stopped, but not cleaned up. Use stop again" : "stopped");
                return 0;
            }
            usleep(100000);
        }
        puts("still stopping after 70 s, see " LOG_FILE);
        return 1;
    }
    char text[64];
    if (read_text(active_file, text, sizeof(text)) < 0) {
        if (is_link_up(DEVICE) == 0) remove_firewall();
        puts("not running, nothing left to clean up");
        return 0;
    }
    if (sscanf(text, "%d %d %d", &before.mode, &before.ipv6_off, &before.mtu) != 3) {
        before.mode = MODE_ETHERNET;
        before.ipv6_off = before.mtu = 0;
    }
    return clean_up() == 0 ? 0 : 1;
}

static int command_status(void)
{
    uint64_t sent, received;
    pid_t owner = lock_owner();
    int is_up = is_link_up(DEVICE), has_rules = has_firewall();
    read_counters(&sent, &received);
    printf("process: %s", owner > 0 ? "running" : "not running");
    if (owner > 0) printf(" pid=%d", (int)owner);
    printf("\n" DEVICE ": %s, %llu bytes sent, %llu received since the modem started\n", is_up < 0 ? "not found" : is_up ? "on" : "off", (unsigned long long)sent, (unsigned long long)received);
    printf("own firewall rules: %s\n", has_rules ? "in place" : "none");
    printf("clean: %s\n", owner <= 0 && !has_rules && is_up == 0 && access(active_file, F_OK) != 0 ? "yes" : "no");
    return 0;
}

static int report(const char *what, int is_ok)
{
    printf("%s: %s\n", what, is_ok ? "yes" : "NO");
    return is_ok;
}

static int command_check(int allow_roaming)
{
    int is_up = is_link_up(DEVICE), mode = get_mode();
    int is_ok = report(DEVICE " exists", is_up >= 0);
    is_ok &= report(DEVICE " is off", is_up == 0);
    is_ok &= report(DEVICE " mode can be read", mode == MODE_ETHERNET || mode == MODE_IP);
    printf(DEVICE " mode %d, mtu %d\n", mode, get_mtu());
    is_ok &= report("iptables works", RUN(1, tools[0], "-L", "INPUT", "-n") == 0);
    is_ok &= report("ip6tables works", RUN(1, tools[1], "-L", "INPUT", "-n") == 0);
    int fd = socket(AF_INET, SOCK_STREAM | SOCK_CLOEXEC, 0);
    is_ok &= report("a socket can be tied to a device", fd >= 0 && setsockopt(fd, SOL_SOCKET, SO_BINDTODEVICE, "lo", 3) == 0);
    if (fd >= 0) close(fd);
    printf("/dev/net/tun exists: %s\n", access("/dev/net/tun", F_OK) == 0 ? "yes" : "no, the self-test makes its own in " RUN_DIR);
    fflush(stdout);

    struct service data;
    int found = find_service(SERVICE_DATA, &data);
    is_ok &= report("data service found", found > 0);
    fflush(stdout);
    if (found > 0) is_ok &= report("data service answers a second client", ask_state(&data) >= 0);
    fflush(stdout);
    if (data.fd >= 0) close(data.fd);
    is_ok &= check_registration(allow_roaming) == 0;
    printf("result: %s\n", is_ok ? "ok" : "failed");
    return is_ok ? 0 : 1;
}

static int is_local_dns_open(void)
{
    struct sockaddr_in to = {.sin_family = AF_INET, .sin_port = htons(53), .sin_addr.s_addr = htonl(INADDR_LOOPBACK)};
    int fd = socket(AF_INET, SOCK_STREAM | SOCK_CLOEXEC, 0);
    int is_open = fd >= 0 && connect(fd, (struct sockaddr *)&to, sizeof(to)) == 0;
    if (fd >= 0) close(fd);
    return is_open;
}

static int command_firewall_test(void)
{
    static char first[16384], last[16384];
    if (take_lock() < 0 || access(active_file, F_OK) == 0) {
        puts("already running or not cleaned up. Use stop first");
        return 1;
    }
    open_log();
    int is_ok = report("rules can be read", save_rules(first, sizeof(first)) == 0);
    int was_open = is_local_dns_open();
    if (is_ok) {
        is_ok &= report("own rules added", add_firewall() == 0);
        is_ok &= report("port 53 on 127.0.0.1 is the same as before", is_local_dns_open() == was_open);
        remove_firewall();
        is_ok &= report("own rules removed", !has_firewall());
        is_ok &= report("all other rules are exactly as before", save_rules(last, sizeof(last)) == 0 && strcmp(first, last) == 0);
    }
    printf("result: %s\n", is_ok ? "ok" : "failed");
    return is_ok ? 0 : 1;
}

static int command_self_test(void)
{
    if (take_lock() < 0) {
        puts("already running");
        return 1;
    }
    open_log();
    return self_test();
}

static int read_options(int argc, char **argv, struct settings *o)
{
    for (int i = 2; i < argc; i++) {
        if (strncmp(argv[i], "seconds=", 8) == 0) o->seconds = atoi(argv[i] + 8);
        else if (strncmp(argv[i], "bind=", 5) == 0) o->bind = argv[i] + 5;
        else if (strncmp(argv[i], "apn=", 4) == 0) o->apn = argv[i] + 4;
        else if (strncmp(argv[i], "dns=", 4) == 0) o->dns = argv[i] + 4;
        else if (strcmp(argv[i], "roaming=yes") == 0) o->allow_roaming = 1;
        else return -1;
    }
    int has_no_end = o->is_relay && o->seconds == 0;
    if (!has_no_end && (o->seconds < 10 || o->seconds > (o->is_relay ? 14400 : 600))) return -1;
    if (o->apn && (!o->apn[0] || strlen(o->apn) > 100)) return -1;
    struct in_addr server;
    if (o->dns && inet_pton(AF_INET, o->dns, &server) != 1) return -1;
    return strcmp(o->bind, "auto") && strcmp(o->bind, "mux") && strcmp(o->bind, "port") && strcmp(o->bind, "none") ? -1 : 0;
}

int main(int argc, char **argv)
{
    const char *command = argc > 1 ? argv[1] : "";
    struct settings o = {.is_relay = strcmp(command, "relay") == 0, .bind = "auto"};
    o.seconds = o.is_relay ? 1800 : 90;
    setenv("PATH", "/usr/sbin:/usr/bin:/sbin:/bin", 1);
    session = mmap(NULL, sizeof(*session), PROT_READ | PROT_WRITE, MAP_SHARED | MAP_ANONYMOUS, -1, 0);
    if (session == MAP_FAILED) return 1;

    if (strcmp(command, "version") == 0) return puts(VERSION) < 0;
    if (strcmp(command, "status") == 0) return command_status();
    if (strcmp(command, "stop") == 0) return command_stop();
    if (strcmp(command, "firewall-test") == 0) return command_firewall_test();
    if (strcmp(command, "self-test") == 0) return command_self_test();
    if (read_options(argc, argv, &o) == 0) {
        if (strcmp(command, "check") == 0) return command_check(o.allow_roaming);
        if (strcmp(command, "probe") == 0 || o.is_relay) return command_start(&o);
    }
    fprintf(stderr, "usage: %s check | self-test | firewall-test | probe [options] | relay [options] | status | stop | version\n"
        "options: seconds=N bind=auto|mux|port|none apn=NAME dns=ADDRESS roaming=yes\n", argv[0]);
    return 2;
}
