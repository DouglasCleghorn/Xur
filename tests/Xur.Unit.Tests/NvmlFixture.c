// Simulated Linux driver for the isolated --nvml test. No GPU or SDK required.
#include <stdint.h>
#include <string.h>

typedef struct { unsigned version; uint64_t total, reserved, free, used; } memory_v2;
typedef struct { uint64_t total, free, used; } memory_v1;
typedef struct { unsigned gpu, memory; } utilization;
typedef struct { unsigned pid; uint64_t bytes; unsigned gpu, compute; } process;
typedef struct { unsigned version, sensor; int temperature; } temperature_v1;
static int devices[2], initialized;
static unsigned watts;

int nvmlInit_v2(void) { return initialized++ ? 5 : 0; }
int nvmlShutdown(void) { return --initialized; }
int nvmlDeviceGetHandleByPciBusId_v2(const char *pci, void **handle)
{
    if (initialized != 1) return 1;
    if (!strcmp(pci, "0000:01:00.0")) *handle = devices;
    else if (!strcmp(pci, "0000:02:00.0")) *handle = devices + 1;
    else return 6;
    return 0;
}
static int copy(char *dest, unsigned length, const char *text)
{
    if (length <= strlen(text)) return 7;
    strcpy(dest, text);
    return 0;
}
int nvmlDeviceGetUUID(void *d, char *out, unsigned size) { return copy(out, size, d == devices ? "GPU-1" : "GPU-2"); }
int nvmlDeviceGetName(void *d, char *out, unsigned size) { return copy(out, size, d ? "Mock GPU" : ""); }
int nvmlSystemGetDriverVersion(char *out, unsigned size) { return copy(out, size, "test-driver"); }
int nvmlDeviceGetMemoryInfo_v2(void *d, memory_v2 *m)
{
    if (m->version != ((2u << 24) | sizeof *m)) return 2;
    if (d != devices) return 25;
    *m = (memory_v2){m->version, 8ull << 30, 1ull << 30, 5ull << 30, 2ull << 30};
    return 0;
}
int nvmlDeviceGetMemoryInfo(void *d, memory_v1 *m)
{
    *m = (memory_v1){4ull << 30, 3ull << 30, 1ull << 30};
    return d != devices ? 0 : 2;
}
int nvmlDeviceGetUtilizationRates(void *d, utilization *u) { *u = (utilization){37, 15}; return d ? 0 : 2; }
int nvmlDeviceGetPowerUsage(void *d, unsigned *v) { *v = 103125 + watts++; return d ? 0 : 2; }
int nvmlDeviceGetPowerManagementLimit(void *d, unsigned *v) { *v = 180000; return d ? 0 : 2; }
int nvmlDeviceGetPowerManagementDefaultLimit(void *d, unsigned *v) { *v = 190000; return d ? 0 : 2; }
int nvmlDeviceGetPowerManagementLimitConstraints(void *d, unsigned *lo, unsigned *hi)
{
    *lo = 80000; *hi = 210000; return d ? 0 : 2;
}
int nvmlDeviceGetClockInfo(void *d, unsigned domain, unsigned *v)
{
    *v = domain == 0 ? 1500 : 3800;
    return d && (domain == 0 || domain == 2) ? 0 : 2;
}
int nvmlDeviceGetFanSpeed(void *d, unsigned *v) { return d && v ? 3 : 2; }
int nvmlDeviceGetTemperatureV(void *d, temperature_v1 *t)
{
    if (!d || t->version != ((1u << 24) | sizeof *t) || t->sensor != 0) return 2;
    t->temperature = 57; return 0;
}
int nvmlDeviceGetPerformanceState(void *d, unsigned *v) { *v = 2; return d ? 0 : 2; }
int nvmlDeviceGetComputeRunningProcesses_v3(void *d, unsigned *n, process *p)
{
    if (*n < 17) { *n = 17; return 7; }
    p[0] = (process){999999, 1536 * 1024, 12, 11};
    *n = 1; return d ? 0 : 2;
}
int nvmlDeviceGetGraphicsRunningProcesses_v3(void *d, unsigned *n, process *p)
{
    if (*n < 2) return 7;
    p[0] = (process){999999, 1024 * 1024, 12, 11};
    p[1] = (process){999998, UINT64_MAX, 0, 0};
    *n = 2; return d ? 0 : 2;
}
int nvmlDeviceGetTopologyCommonAncestor(void *d, void *other, unsigned *level)
{
    *level = 20; return d == other ? 2 : 0;
}
int nvmlDeviceGetNvLinkState(void *d, unsigned link, unsigned *state) { return d && !link && state ? 3 : 2; }
int nvmlDeviceGetMinorNumber(void *d, unsigned *n) { *n = d == devices ? 5 : 1; return 0; }
