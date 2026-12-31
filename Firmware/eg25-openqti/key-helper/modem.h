#ifndef MODEM_H
#define MODEM_H

#include "core.h"

#define SERVICE_DEVICE 2
#define SERVICE_VOICE 9
#define NOT_FOUND (-2)

struct server { uint32_t node; uint32_t port; };

struct transport {
    int (*open)(uint32_t service, struct server *server);
    int (*is_there)(int fd, uint32_t service, const struct server *server);
    int (*send)(int fd, const struct server *server, const uint8_t *data, size_t length);
    long (*receive)(int fd, const struct server *server, uint8_t *data, size_t size);
};

extern const struct transport modem_transport;
extern char run_dir[64];
extern int retry_ms;
extern int idle_ms;

int64_t now_ms(void);
int is_empty(int error);
int start(const struct transport *transport);
int stop(void);
int ask(const char *request, char *reply, size_t size);
int self_test(void);

#endif
