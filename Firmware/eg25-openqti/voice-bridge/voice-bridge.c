#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/file.h>
#include <sys/ioctl.h>
#include <sys/stat.h>
#include <unistd.h>

#include <sound/asound.h>

#define VERSION "1.1.0"
#define CONTROL_DEVICE "/dev/snd/controlC0"
#define PID_FILE "/run/modemtel-voice-bridge.pid"
#define PERIOD_FRAMES 1024
#define BUFFER_FRAMES 4096

struct route {
    const char *name;
    int device;
    const char *uplink_switch;
    const char *downlink_switch;
    int playback;
    int capture;
};

static struct route routes[] = {
    {"volte", 4, "VoLTE_Tx Mixer AFE_PCM_TX_VoLTE", "AFE_PCM_RX_Voice Mixer VoLTE", -1, -1},
    {"cs", 2, "Voice_Tx Mixer AFE_PCM_TX_Voice", "AFE_PCM_RX_Voice Mixer CSVoice", -1, -1},
};

#define ROUTE_COUNT ((int)(sizeof(routes) / sizeof(routes[0])))

static int set_switch(const char *name, int on)
{
    struct snd_ctl_elem_value value;
    int fd = open(CONTROL_DEVICE, O_RDWR | O_CLOEXEC);
    if (fd < 0) {
        fprintf(stderr, "open %s: %s\n", CONTROL_DEVICE, strerror(errno));
        return -1;
    }
    memset(&value, 0, sizeof(value));
    value.id.iface = SNDRV_CTL_ELEM_IFACE_MIXER;
    snprintf((char *)value.id.name, sizeof(value.id.name), "%s", name);
    value.value.integer.value[0] = on;
    value.value.integer.value[1] = on;
    int result = ioctl(fd, SNDRV_CTL_IOCTL_ELEM_WRITE, &value);
    if (result < 0) fprintf(stderr, "switch '%s': %s\n", name, strerror(errno));
    close(fd);
    return result < 0 ? -1 : 0;
}

static struct snd_interval *interval_of(struct snd_pcm_hw_params *p, int param)
{
    return &p->intervals[param - SNDRV_PCM_HW_PARAM_FIRST_INTERVAL];
}

static void fix_interval(struct snd_pcm_hw_params *p, int param, unsigned int value)
{
    struct snd_interval *i = interval_of(p, param);
    i->min = value;
    i->max = value;
    i->openmin = 0;
    i->openmax = 0;
    i->empty = 0;
    i->integer = 1;
}

static void fix_mask(struct snd_pcm_hw_params *p, int param, unsigned int bit)
{
    struct snd_mask *m = &p->masks[param - SNDRV_PCM_HW_PARAM_FIRST_MASK];
    memset(m, 0, sizeof(*m));
    m->bits[bit >> 5] = 1u << (bit & 31);
}

static int configure(int fd, unsigned int rate)
{
    struct snd_pcm_hw_params hw;
    struct snd_pcm_sw_params sw;

    memset(&hw, 0, sizeof(hw));
    memset(hw.masks, 0xff, sizeof(hw.masks));
    for (int p = SNDRV_PCM_HW_PARAM_FIRST_INTERVAL; p <= SNDRV_PCM_HW_PARAM_LAST_INTERVAL; p++) {
        interval_of(&hw, p)->min = 0;
        interval_of(&hw, p)->max = UINT_MAX;
    }
    hw.rmask = ~0u;
    hw.info = ~0u;
    fix_mask(&hw, SNDRV_PCM_HW_PARAM_ACCESS, SNDRV_PCM_ACCESS_RW_INTERLEAVED);
    fix_mask(&hw, SNDRV_PCM_HW_PARAM_FORMAT, SNDRV_PCM_FORMAT_S16_LE);
    fix_mask(&hw, SNDRV_PCM_HW_PARAM_SUBFORMAT, SNDRV_PCM_SUBFORMAT_STD);
    fix_interval(&hw, SNDRV_PCM_HW_PARAM_SAMPLE_BITS, 16);
    fix_interval(&hw, SNDRV_PCM_HW_PARAM_FRAME_BITS, 16);
    fix_interval(&hw, SNDRV_PCM_HW_PARAM_CHANNELS, 1);
    fix_interval(&hw, SNDRV_PCM_HW_PARAM_RATE, rate);
    fix_interval(&hw, SNDRV_PCM_HW_PARAM_PERIOD_SIZE, PERIOD_FRAMES);
    fix_interval(&hw, SNDRV_PCM_HW_PARAM_BUFFER_SIZE, BUFFER_FRAMES);
    if (ioctl(fd, SNDRV_PCM_IOCTL_HW_PARAMS, &hw) < 0) return -1;

    memset(&sw, 0, sizeof(sw));
    sw.tstamp_mode = SNDRV_PCM_TSTAMP_NONE;
    sw.period_step = 1;
    sw.avail_min = PERIOD_FRAMES;
    sw.start_threshold = 1;
    sw.stop_threshold = INT_MAX;
    sw.boundary = BUFFER_FRAMES;
    while (sw.boundary * 2 <= (snd_pcm_uframes_t)(LONG_MAX - BUFFER_FRAMES)) sw.boundary *= 2;
    if (ioctl(fd, SNDRV_PCM_IOCTL_SW_PARAMS, &sw) < 0) return -1;
    if (ioctl(fd, SNDRV_PCM_IOCTL_PREPARE) < 0) return -1;
    return ioctl(fd, SNDRV_PCM_IOCTL_START) < 0 ? -1 : 0;
}

static int open_stream(int device, char direction, unsigned int rate)
{
    char path[64];
    snprintf(path, sizeof(path), "/dev/snd/pcmC0D%d%c", device, direction);
    int fd = open(path, O_RDWR | O_NONBLOCK | O_CLOEXEC);
    if (fd < 0) {
        fprintf(stderr, "open %s: %s\n", path, strerror(errno));
        return -1;
    }
    if (configure(fd, rate) < 0) {
        fprintf(stderr, "start %s at %u Hz: %s\n", path, rate, strerror(errno));
        close(fd);
        return -1;
    }
    return fd;
}

static void close_route(struct route *r)
{
    if (r->playback >= 0) close(r->playback);
    if (r->capture >= 0) close(r->capture);
    r->playback = -1;
    r->capture = -1;
    set_switch(r->uplink_switch, 0);
    set_switch(r->downlink_switch, 0);
}

static int open_route(struct route *r, unsigned int rate)
{
    if (set_switch(r->uplink_switch, 1) == 0 && set_switch(r->downlink_switch, 1) == 0) {
        r->capture = open_stream(r->device, 'c', rate);
        r->playback = open_stream(r->device, 'p', rate);
        if (r->capture >= 0 && r->playback >= 0) return 0;
    }
    close_route(r);
    return -1;
}

static unsigned int running_rate;

static int running_pid(void)
{
    int pid = 0;
    int fd = open(PID_FILE, O_RDWR | O_CLOEXEC);
    if (fd < 0) return 0;
    if (flock(fd, LOCK_EX | LOCK_NB) < 0) {
        char text[32] = {0};
        if (read(fd, text, sizeof(text) - 1) > 0) sscanf(text, "%d %u", &pid, &running_rate);
    }
    close(fd);
    return pid;
}

static int command_stop(void)
{
    int pid = running_pid();
    if (pid > 0) kill(pid, SIGTERM);
    for (int i = 0; i < 50 && running_pid() > 0; i++) usleep(100000);
    int left = running_pid();
    puts(left > 0 ? "still-running" : "stopped");
    return left > 0 ? 1 : 0;
}

static int command_status(void)
{
    int pid = running_pid();
    if (pid > 0) printf("running pid=%d rate=%u version=%s\n", pid, running_rate, VERSION);
    else puts("stopped");
    return pid > 0 ? 0 : 3;
}

static int command_start(const char *selection, unsigned int rate)
{
    int ready[2];
    if (running_pid() > 0) {
        fprintf(stderr, "already running\n");
        return 1;
    }
    if (pipe(ready) < 0) return 1;

    pid_t child = fork();
    if (child < 0) return 1;
    if (child > 0) {
        char line[128];
        close(ready[1]);
        ssize_t n = read(ready[0], line, sizeof(line) - 1);
        if (n <= 0) return 1;
        line[n] = 0;
        fputs(line, stdout);
        return 0;
    }

    setsid();
    close(ready[0]);
    int lock = open(PID_FILE, O_RDWR | O_CREAT | O_CLOEXEC, 0644);
    if (lock < 0 || flock(lock, LOCK_EX | LOCK_NB) < 0) _exit(1);

    sigset_t signals;
    sigemptyset(&signals);
    sigaddset(&signals, SIGTERM);
    sigaddset(&signals, SIGINT);
    sigaddset(&signals, SIGHUP);
    sigprocmask(SIG_BLOCK, &signals, NULL);

    char opened[64] = "";
    for (int i = 0; i < ROUTE_COUNT; i++) {
        if (strcmp(selection, "both") != 0 && strcmp(selection, routes[i].name) != 0) continue;
        if (open_route(&routes[i], rate) == 0) {
            strcat(opened, " ");
            strcat(opened, routes[i].name);
        }
    }
    if (!opened[0]) _exit(1);

    char text[128];
    int n = snprintf(text, sizeof(text), "%d %u\n", getpid(), rate);
    if (ftruncate(lock, 0) < 0 || write(lock, text, (size_t)n) != n) _exit(1);
    n = snprintf(text, sizeof(text), "started rate=%u routes=%s\n", rate, opened + 1);
    if (write(ready[1], text, (size_t)n) != n) _exit(1);
    close(ready[1]);

    int null = open("/dev/null", O_RDWR);
    if (null >= 0) {
        dup2(null, 0);
        dup2(null, 1);
        dup2(null, 2);
        if (null > 2) close(null);
    }

    int received;
    sigwait(&signals, &received);
    for (int i = 0; i < ROUTE_COUNT; i++)
        if (routes[i].playback >= 0) close_route(&routes[i]);
    unlink(PID_FILE);
    return 0;
}

int main(int argc, char **argv)
{
    const char *command = argc > 1 ? argv[1] : "";
    if (strcmp(command, "start") == 0) {
        const char *selection = argc > 2 ? argv[2] : "both";
        unsigned int rate = argc > 3 ? (unsigned int)atoi(argv[3]) : 8000;
        if (rate != 8000 && rate != 16000) {
            fprintf(stderr, "rate must be 8000 or 16000\n");
            return 2;
        }
        return command_start(selection, rate);
    }
    if (strcmp(command, "stop") == 0) return command_stop();
    if (strcmp(command, "status") == 0) return command_status();
    if (strcmp(command, "version") == 0) {
        puts(VERSION);
        return 0;
    }
    fprintf(stderr, "usage: %s start [both|volte|cs] [8000|16000] | stop | status | version\n", argv[0]);
    return 2;
}
