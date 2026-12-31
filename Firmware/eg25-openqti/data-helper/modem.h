#ifndef MODEM_H
#define MODEM_H

#include "core.h"

#define DEVICE "rmnet0"
#define RUN_DIR "/run/modemtel-data"
#define LOG_FILE RUN_DIR "/log"
#define IPV6_SWITCH "/proc/sys/net/ipv6/conf/" DEVICE "/disable_ipv6"

struct settings {
    int is_relay;
    int seconds;
    int allow_roaming;
    const char *bind;
    const char *apn;
    const char *dns;
};

extern const char *active_file;
extern int log_fd;
extern int front_fd;
extern int test_service;

int run_to(int out, char *const arguments[]);
#define RUN(quiet, ...) run_to((quiet) ? -1 : log_fd, (char *const[]){__VA_ARGS__, NULL})

int has_firewall(void);
int add_firewall(void);
void remove_firewall(void);
int save_rules(char *text, size_t size);

int change_address(int is_add, const char *device, int family, const void *address, int prefix, uint8_t flags);
int add_route(const char *device, uint32_t table, const struct in_addr *to, const struct in_addr *source);
int set_link(const char *device, int is_up);
int is_link_up(const char *device);
int configure_device(const struct address_info *info);
int clean_up(void);
int supervise(const struct settings *o);
void catch_signals(void);
int self_test(void);

#endif
