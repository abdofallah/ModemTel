#ifndef TEST_TOOLS_H
#define TEST_TOOLS_H

#include "core.h"

#define FAR_ADDRESS "93.184.216.34"
#define FAR_DNS "100.64.0.1"
#define OWN_ADDRESS "100.72.1.2"

enum { SERVICE_NORMAL, SERVICE_MUX_REFUSED, SERVICE_BIND_REFUSED, SERVICE_START_REFUSED, SERVICE_NO_HANDLE, SERVICE_NO_ADDRESS, SERVICE_ROAMING, SERVICE_ROAMING_UNKNOWN, SERVICE_NOT_REGISTERED, SERVICE_SILENT, SERVICE_LATE_START };

struct stand_in {
    volatile int scenario;
    volatile int problems;
    volatile int is_bound;
    volatile int is_started;
    volatile int starts;
    volatile int stops;
    volatile int wants_loss;
    struct message late;
};

int stand_in_answer(struct stand_in *s, struct message *request, struct message *reply);
void stand_in_loss(struct message *m);
int dns_answer(const uint8_t *query, size_t length, uint8_t *reply, size_t size);

socket_t relay_client(unsigned int port, const uint8_t *token, uint8_t operation, const void *body, size_t length);
int receive_all(socket_t fd, void *data, size_t length);
int send_all(socket_t fd, const void *data, size_t length);
int relay_connect(unsigned int port, const uint8_t *token, const char *address, unsigned int to_port, socket_t *link);
int relay_echo(socket_t link, size_t size);
int relay_lookup(unsigned int port, const uint8_t *token, const char *name, struct in_addr *found);
int relay_status(unsigned int port, const uint8_t *token, uint64_t *sent, uint64_t *received);

#endif
