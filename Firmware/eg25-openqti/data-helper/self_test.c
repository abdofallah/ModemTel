#define _GNU_SOURCE
#include "modem.h"
#include "test_tools.h"

#include <net/if.h>
#include <sched.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/mman.h>
#include <sys/prctl.h>
#include <sys/stat.h>
#include <sys/sysmacros.h>
#include <sys/wait.h>

#include <linux/if_addr.h>
#include <linux/if_tun.h>

#define FAR_DEVICE "far0"
#define OWN_ADDRESS6 "fd00:7600::2"
#define FAR_ADDRESS6 "fd00:7600::1"
#define TIME_LIMIT_SECONDS 180

enum { TRY_TCP = 't', TRY_UDP = 'u', TRY_TCP6 = '6' };

struct test_state {
    struct stand_in service;
    volatile int datagrams;
};

static struct test_state *state;
static int far_channel = -1;
static int bad;

static int check(int is_ok, const char *what)
{
    printf("%s %s\n", is_ok ? "ok  " : "FAIL", what);
    fflush(stdout);
    bad += !is_ok;
    return is_ok;
}

static pid_t start_child(void)
{
    pid_t parent = getpid();
    fflush(stdout);
    pid_t child = fork();
    if (child == 0) {
        prctl(PR_SET_PDEATHSIG, SIGKILL);
        if (getppid() != parent) _exit(1);
    }
    return child;
}

static int open_tun(const char *name)
{
    struct ifreq request = {0};
    int fd = open("/dev/net/tun", O_RDWR | O_CLOEXEC | O_NONBLOCK);
    if (fd < 0) {
        mknod(RUN_DIR "/tun", S_IFCHR | 0600, makedev(10, 200));
        fd = open(RUN_DIR "/tun", O_RDWR | O_CLOEXEC | O_NONBLOCK);
        unlink(RUN_DIR "/tun");
    }
    if (fd < 0) return -1;
    snprintf(request.ifr_name, sizeof(request.ifr_name), "%s", name);
    request.ifr_flags = IFF_TUN | IFF_NO_PI;
    if (ioctl(fd, (int)TUNSETIFF, &request) < 0) {
        close(fd);
        return -1;
    }
    return fd;
}

static int enter_empty_network(void)
{
    if (unshare(CLONE_NEWNET) < 0) return -1;
    struct if_nameindex *all = if_nameindex();
    if (!all) return -1;
    int is_empty = 1;
    for (struct if_nameindex *one = all; one->if_index; one++)
        if (strcmp(one->if_name, DEVICE) == 0 || strncmp(one->if_name, "rndis", 5) == 0) is_empty = 0;
    if_freenameindex(all);
    return is_empty ? set_link("lo", 1) : -1;
}

static int listen_on(int family, int port)
{
    struct sockaddr_in6 six = {.sin6_family = AF_INET6, .sin6_port = htons((uint16_t)port)};
    struct sockaddr_in four = {.sin_family = AF_INET, .sin_port = htons((uint16_t)port)};
    int on = 1;
    int fd = socket(family, SOCK_STREAM | SOCK_CLOEXEC, 0);
    if (fd < 0) return -1;
    setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &on, sizeof(on));
    int result = family == AF_INET6 ? bind(fd, (struct sockaddr *)&six, sizeof(six)) : bind(fd, (struct sockaddr *)&four, sizeof(four));
    return result < 0 || listen(fd, 32) < 0 ? -1 : fd;
}

static int listen_udp(const char *address)
{
    struct sockaddr_in own = {.sin_family = AF_INET, .sin_port = htons(53), .sin_addr.s_addr = inet_addr(address)};
    int fd = socket(AF_INET, SOCK_DGRAM | SOCK_CLOEXEC, 0);
    return fd < 0 || bind(fd, (struct sockaddr *)&own, sizeof(own)) < 0 ? -1 : fd;
}

static int try_connect(int family, const char *address, int port, const char *device, int timeout_ms)
{
    struct sockaddr_in6 six = {.sin6_family = AF_INET6, .sin6_port = htons((uint16_t)port)};
    struct sockaddr_in four = {.sin_family = AF_INET, .sin_port = htons((uint16_t)port)};
    int fd = socket(family, SOCK_STREAM | SOCK_NONBLOCK | SOCK_CLOEXEC, 0);
    if (fd < 0) return errno;
    if (device && setsockopt(fd, SOL_SOCKET, SO_BINDTODEVICE, device, (socklen_t)strlen(device) + 1) < 0) {
        close(fd);
        return EPERM;
    }
    inet_pton(family, address, family == AF_INET6 ? (void *)&six.sin6_addr : (void *)&four.sin_addr);
    int result = family == AF_INET6 ? connect(fd, (struct sockaddr *)&six, sizeof(six)) : connect(fd, (struct sockaddr *)&four, sizeof(four));
    int error = result < 0 ? errno : 0;
    if (error == EINPROGRESS) {
        socklen_t size = sizeof(error);
        if (!wait_socket(fd, POLLOUT, timeout_ms, 0)) error = ETIMEDOUT;
        else getsockopt(fd, SOL_SOCKET, SO_ERROR, &error, &size);
    }
    close(fd);
    return error;
}

static void send_datagram(const char *address)
{
    struct sockaddr_in to = {.sin_family = AF_INET, .sin_port = htons(53), .sin_addr.s_addr = inet_addr(address)};
    int fd = socket(AF_INET, SOCK_DGRAM | SOCK_CLOEXEC, 0);
    for (int i = 0; i < 3 && fd >= 0; i++) sendto(fd, "x", 1, 0, (struct sockaddr *)&to, sizeof(to));
    if (fd >= 0) close(fd);
}

static void copy_packets(int one, int other)
{
    uint8_t packet[4096];
    struct pollfd wait[2] = {{.fd = one, .events = POLLIN}, {.fd = other, .events = POLLIN}};
    while (1) {
        if (poll(wait, 2, 1000) <= 0) continue;
        for (int i = 0; i < 2; i++) {
            ssize_t n = read(wait[i].fd, packet, sizeof(packet));
            if (n > 0 && write(wait[1 - i].fd, packet, (size_t)n) < 0) continue;
        }
    }
}

static void serve_stream(int fd, int is_web)
{
    static const char web[] = "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
    char data[8192];
    ssize_t n;
    if (is_web) {
        if (recv(fd, data, sizeof(data), 0) > 0) send_all(fd, web, sizeof(web) - 1);
    } else {
        while ((n = recv(fd, data, sizeof(data), 0)) > 0)
            if (send_all(fd, data, (size_t)n) < 0) break;
    }
    shutdown(fd, SHUT_WR);
    close(fd);
    _exit(0);
}

static void run_far_side(int own_tun, int channel)
{
    struct in_addr address, dns, own;
    struct in6_addr six;
    uint8_t ready = 0;
    address.s_addr = inet_addr(FAR_ADDRESS);
    dns.s_addr = inet_addr(FAR_DNS);
    own.s_addr = inet_addr(OWN_ADDRESS);
    inet_pton(AF_INET6, FAR_ADDRESS6, &six);

    int is_ok = enter_empty_network() == 0;
    int far_tun = is_ok ? open_tun(FAR_DEVICE) : -1;
    is_ok = far_tun >= 0
        && change_address(1, FAR_DEVICE, AF_INET, &address, 32, 0) == 0
        && change_address(1, FAR_DEVICE, AF_INET, &dns, 32, 0) == 0
        && set_link(FAR_DEVICE, 1) == 0
        && change_address(1, FAR_DEVICE, AF_INET6, &six, 64, IFA_F_NODAD) == 0
        && add_route(FAR_DEVICE, 254, &own, NULL) == 0;
    int echo = listen_on(AF_INET, 7), web = listen_on(AF_INET, 80), names = listen_udp(FAR_DNS);
    ready = is_ok && echo >= 0 && web >= 0 && names >= 0;
    if (ready && start_child() == 0) copy_packets(own_tun, far_tun);
    send(channel, &ready, 1, 0);
    if (!ready) _exit(1);

    struct pollfd wait[4] = {{.fd = channel, .events = POLLIN}, {.fd = echo, .events = POLLIN}, {.fd = web, .events = POLLIN}, {.fd = names, .events = POLLIN}};
    while (1) {
        while (waitpid(-1, NULL, WNOHANG) > 0) {}
        if (poll(wait, 4, 1000) <= 0) continue;
        if (wait[0].revents) {
            uint8_t order, result = 0;
            if (recv(channel, &order, 1, 0) != 1) _exit(0);
            if (order == TRY_UDP) send_datagram(OWN_ADDRESS);
            else result = (uint8_t)try_connect(order == TRY_TCP6 ? AF_INET6 : AF_INET, order == TRY_TCP6 ? OWN_ADDRESS6 : OWN_ADDRESS, 53, NULL, 2500);
            send(channel, &result, 1, 0);
        }
        for (int i = 1; i < 3; i++) {
            if (!wait[i].revents) continue;
            int fd = accept(wait[i].fd, NULL, NULL);
            if (fd >= 0 && start_child() == 0) serve_stream(fd, i == 2);
            if (fd >= 0) close(fd);
        }
        if (wait[3].revents) {
            uint8_t query[600], reply[700];
            struct sockaddr_in from;
            socklen_t size = sizeof(from);
            ssize_t n = recvfrom(names, query, sizeof(query), 0, (struct sockaddr *)&from, &size);
            int length = n > 0 ? dns_answer(query, (size_t)n, reply, sizeof(reply)) : 0;
            if (length > 0) sendto(names, reply, (size_t)length, 0, (struct sockaddr *)&from, size);
        }
    }
}

static int ask_far(uint8_t order)
{
    uint8_t result;
    if (send(far_channel, &order, 1, 0) != 1 || !wait_socket(far_channel, POLLIN, 8000, 0) || recv(far_channel, &result, 1, 0) != 1) return -1;
    return result;
}

static int far_datagrams_arrive(void)
{
    int count = state->datagrams;
    if (ask_far(TRY_UDP) != 0) return -1;
    usleep(400000);
    return state->datagrams > count;
}

static void run_modem_services(int stream, int datagram)
{
    struct pollfd wait[2] = {{.fd = stream, .events = POLLIN}, {.fd = datagram, .events = POLLIN}};
    char data[64];
    while (1) {
        if (poll(wait, 2, 1000) <= 0) continue;
        if (wait[0].revents) {
            int fd = accept(stream, NULL, NULL);
            if (fd >= 0) close(fd);
        }
        if (wait[1].revents && recv(datagram, data, sizeof(data), 0) > 0) state->datagrams++;
    }
}

static void run_data_service(int fd)
{
    struct message request, reply;
    while (1) {
        if (state->service.wants_loss) {
            state->service.wants_loss = 0;
            stand_in_loss(&reply);
            send(fd, reply.bytes, reply.length, 0);
        }
        if (!wait_socket(fd, POLLIN, 50, 0)) continue;
        ssize_t n = recv(fd, request.bytes, sizeof(request.bytes), 0);
        if (n > 0 && is_complete(&request, (size_t)n) && stand_in_answer(&state->service, &request, &reply)) send(fd, reply.bytes, reply.length, 0);
    }
}

static void test_firewall(void)
{
    static char first[16384], last[16384];
    struct address_info info = {.dns_count = 0, .mtu = 1410};
    struct in6_addr six;
    info.address.s_addr = inet_addr(OWN_ADDRESS);
    inet_pton(AF_INET6, OWN_ADDRESS6, &six);

    check(RUN(0, "iptables", "-A", "INPUT", "-p", "tcp", "--dport", "9", "-j", "DROP") == 0 && save_rules(first, sizeof(first)) == 0, "a foreign rule is there before the test");
    check(configure_device(&info) == 0, "address, route and rules on the stand-in device");
    check(change_address(1, DEVICE, AF_INET6, &six, 64, IFA_F_NODAD) == 0, "IPv6 address on the stand-in device");
    check(ask_far(TRY_TCP) == 0, "without the firewall port 53 is open from outside (TCP)");
    check(far_datagrams_arrive() == 1, "without the firewall port 53 is open from outside (UDP)");
    check(ask_far(TRY_TCP6) == 0, "without the firewall port 53 is open from outside (IPv6)");

    check(add_firewall() == 0, "firewall added");
    check(ask_far(TRY_TCP) == ETIMEDOUT, "port 53 is blocked from outside (TCP)");
    check(far_datagrams_arrive() == 0, "port 53 is blocked from outside (UDP)");
    check(ask_far(TRY_TCP6) == ETIMEDOUT, "port 53 is blocked from outside (IPv6)");
    check(try_connect(AF_INET, "127.0.0.1", 53, NULL, 2000) == 0, "port 53 still works on loopback (TCP)");
    int count = state->datagrams;
    send_datagram("127.0.0.1");
    usleep(300000);
    check(state->datagrams > count, "port 53 still works on loopback (UDP)");
    check(try_connect(AF_INET, FAR_ADDRESS, 7, DEVICE, 5000) == 0, "a tied socket gets out and its answers get in");
    check(try_connect(AF_INET, FAR_ADDRESS, 7, NULL, 2000) == ENETUNREACH, "a normal socket cannot use the device");

    check(clean_up() == 0 && is_link_up(DEVICE) == 0, "cleaned up");
    check(save_rules(last, sizeof(last)) == 0 && strcmp(first, last) == 0, "the foreign rule and the policies are exactly as before");
    check(try_connect(AF_INET, FAR_ADDRESS, 7, DEVICE, 1000) != 0, "nothing gets out after the clean-up");
}

struct run {
    pid_t process;
    int output;
    unsigned int port;
    uint8_t token[TOKEN_BYTES];
};

static int start_run(struct run *r, int is_relay, int seconds)
{
    int channel[2];
    char text[4096];
    size_t length = 0;
    memset(r, 0, sizeof(*r));
    memset(&state->service, 0, sizeof(state->service));
    if (pipe(channel) < 0) return -1;
    r->process = start_child();
    if (r->process == 0) {
        struct settings o = {.is_relay = is_relay, .seconds = seconds, .bind = "auto"};
        close(channel[0]);
        front_fd = channel[1];
        catch_signals();
        _exit(supervise(&o));
    }
    close(channel[1]);
    ssize_t n;
    while (length < sizeof(text) - 1 && (n = read(channel[0], text + length, sizeof(text) - 1 - length)) > 0) length += (size_t)n;
    close(channel[0]);
    text[length] = 0;
    if (!is_relay) return 0;

    const char *ready = strstr(text, "ready port=");
    const char *token = ready ? strstr(ready, "token=") : NULL;
    if (!token) {
        fputs(text, stdout);
        return -1;
    }
    r->port = (unsigned int)atoi(ready + 11);
    for (int i = 0; i < TOKEN_BYTES; i++) {
        unsigned int value;
        if (sscanf(token + 6 + i * 2, "%2x", &value) != 1) return -1;
        r->token[i] = (uint8_t)value;
    }
    return 0;
}

static int wait_run(struct run *r, int seconds)
{
    int status;
    for (int i = 0; i < seconds * 20; i++) {
        if (waitpid(r->process, &status, WNOHANG) == r->process) return WIFEXITED(status) ? WEXITSTATUS(status) : 100 + WTERMSIG(status);
        usleep(50000);
    }
    return -1;
}

static int is_clean(void)
{
    return is_link_up(DEVICE) == 0 && !has_firewall() && access(active_file, F_OK) != 0 && !state->service.is_started && !state->service.problems;
}

static void test_runs(void)
{
    struct run r;
    struct in_addr found;
    uint64_t sent = 0, received = 0;
    int link;

    check(start_run(&r, 0, 60) == 0 && wait_run(&r, 60) == 0 && state->service.stops == 1 && is_clean(), "probe from start to end");

    state->service.scenario = 0;
    if (check(start_run(&r, 1, 60) == 0, "relay starts")) {
        uint8_t wrong[TOKEN_BYTES] = {0}, byte;
        check(has_firewall() && access(active_file, F_OK) == 0, "firewall is in place while the relay runs");
        int fd = relay_client(r.port, wrong, RELAY_STATUS, NULL, 0);
        check(fd < 0 || receive_all(fd, &byte, 1) < 0, "relay refuses a wrong token");
        if (fd >= 0) close(fd);
        check(relay_lookup(r.port, r.token, "site.test", &found) == ANSWER_OK && found.s_addr == inet_addr(FAR_ADDRESS), "relay looks up a name");
        check(relay_connect(r.port, r.token, "127.0.0.1", 53, NULL) == ANSWER_FORBIDDEN, "relay refuses the modem's loopback");
        check(relay_connect(r.port, r.token, OWN_ADDRESS, 53, NULL) == ANSWER_FORBIDDEN, "relay refuses the modem's own address");
        check(relay_connect(r.port, r.token, FAR_ADDRESS, 81, NULL) == ANSWER_REFUSED, "relay reports a closed port");
        int is_ok = relay_connect(r.port, r.token, FAR_ADDRESS, 7, &link) == ANSWER_OK;
        check(is_ok && relay_echo(link, 2000000) == 0, "relay moves 2 MB in both directions");
        if (is_ok) close(link);
        check(relay_status(r.port, r.token, &sent, &received) == ANSWER_OK && sent > 2000000 && received > 2000000 && sent < 3000000 && received < 3000000, "bytes are counted by the device");
        check(ask_far(TRY_TCP) == ETIMEDOUT, "port 53 stays blocked while the relay runs");
        kill(r.process, SIGTERM);
        check(wait_run(&r, 40) == 0 && is_clean(), "relay stops and cleans up");
    }

    if (check(start_run(&r, 1, 60) == 0, "relay starts again")) {
        state->service.wants_loss = 1;
        check(wait_run(&r, 40) == 1 && is_clean(), "a lost data connection ends the relay");
    }
    if (check(start_run(&r, 1, 10) == 0, "relay with a time limit starts")) check(wait_run(&r, 40) == 0 && is_clean(), "the time limit ends the relay");

    if (check(start_run(&r, 1, 60) == 0, "relay for the crash test starts")) {
        pid_t worker = session->worker;
        kill(r.process, SIGKILL);
        wait_run(&r, 10);
        usleep(500000);
        check(worker > 0 && kill(worker, 0) < 0, "a killed program leaves no process");
        check(has_firewall() && ask_far(TRY_TCP) == ETIMEDOUT, "after a crash the firewall is still in place");
        check(clean_up() == 0 && is_link_up(DEVICE) == 0 && !has_firewall(), "stop cleans up after a crash");
    }
}

static int run_own_side(void)
{
    int channel[2], services[2];
    active_file = RUN_DIR "/self-test-active";
    unlink(active_file);
    state = mmap(NULL, sizeof(*state), PROT_READ | PROT_WRITE, MAP_SHARED | MAP_ANONYMOUS, -1, 0);
    if (state == MAP_FAILED || !check(enter_empty_network() == 0, "own empty network, separate from the modem's")) return 1;

    int own_tun = open_tun(DEVICE);
    if (!check(own_tun >= 0, "stand-in for " DEVICE)) return 1;
    if (socketpair(AF_UNIX, SOCK_DGRAM | SOCK_CLOEXEC, 0, channel) < 0 || socketpair(AF_UNIX, SOCK_DGRAM | SOCK_CLOEXEC, 0, services) < 0) return 1;
    if (start_child() == 0) run_far_side(own_tun, channel[1]);
    far_channel = channel[0];
    uint8_t ready = 0;
    if (!wait_socket(far_channel, POLLIN, 10000, 0) || recv(far_channel, &ready, 1, 0) != 1) ready = 0;
    if (!check(ready, "stand-in for the internet")) return 1;

    int stream = listen_on(AF_INET6, 53), datagram = listen_udp("0.0.0.0");
    if (!check(stream >= 0 && datagram >= 0, "stand-in for dnsmasq on port 53")) return 1;
    if (start_child() == 0) run_modem_services(stream, datagram);
    if (start_child() == 0) run_data_service(services[1]);
    test_service = services[0];

    test_firewall();
    test_runs();
    return bad ? 1 : 0;
}

int self_test(void)
{
    fflush(stdout);
    pid_t child = fork();
    if (child < 0) return 1;
    if (child == 0) {
        setpgid(0, 0);
        prctl(PR_SET_PDEATHSIG, SIGKILL);
        int result = run_own_side();
        fflush(stdout);
        _exit(result);
    }
    setpgid(child, child);
    int status = 1 << 8, is_ended = 0;
    int64_t end = now_ms() + TIME_LIMIT_SECONDS * 1000;
    while (!is_ended && now_ms() < end) {
        is_ended = waitpid(child, &status, WNOHANG) == child;
        usleep(50000);
    }
    kill(-child, SIGKILL);
    if (!is_ended) puts("FAIL time limit");
    unlink(RUN_DIR "/self-test-active");
    int is_ok = is_ended && WIFEXITED(status) && WEXITSTATUS(status) == 0;
    printf("result: %s\n", is_ok ? "ok" : "failed");
    return is_ok ? 0 : 1;
}
