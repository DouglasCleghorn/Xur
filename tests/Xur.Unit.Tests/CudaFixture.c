// Driver ABI fixture for --cuda. No NVIDIA SDK or GPU required. Advertise
// access even on paths where the kernel will corrupt the final transfer.
#include <stdint.h>
#include <stdio.h>
#include <string.h>

enum { bytes = 1024 * 1024 };
typedef struct { uint32_t data[bytes/4]; int live; } Card;
static Card cards[3], *current, *peer;
static int transfers;
int cuInit(unsigned flags) { return flags || peer || cards[0].live || cards[1].live || cards[2].live; }
int cuDeviceGetByPCIBusId(int *device, const char *pci) {
    *device = pci[6] - '1';
    return *device < 0 || *device > 3;
}
int cuDeviceGetName(char *name, int length, int device) {
    snprintf(name, length, "NVIDIA GeForce RTX 3090");
    return device < 0;
}
int cuDeviceGetAttribute(int *value, int attribute, int device) {
    *value = attribute == 75 ? 8 : 6;
    return device < 0;
}
int cuCtxCreate_v2(Card **ctx, unsigned flags, int device) {
    if (device == 3) return 2;
    *ctx = current = &cards[device];
    current->live = 1;
    return flags;
}
int cuCtxSetCurrent(Card *ctx) { current = ctx; return !ctx->live; }
int cuCtxDestroy_v2(Card *ctx) { ctx->live = 0; return 0; }
int cuCtxSynchronize(void) { return 0; }
int cuDeviceCanAccessPeer(int *can, int from, int to) { *can = from != 2 || to != 1; return 0; }
int cuCtxEnablePeerAccess(Card *ctx, unsigned flags) {
    if (peer || flags || current == ctx) return 1;
    peer = ctx;
    transfers = 0;
    return 0;
}
int cuCtxDisablePeerAccess(Card *ctx) {
    if (ctx != peer || current == ctx) return 1;
    peer = NULL;
    return 0;
}
int cuMemAlloc_v2(uint32_t **p, size_t n) { *p = current->data; return n != bytes; }
int cuMemcpyHtoD_v2(void *dst, void *src, size_t n) {
    if (dst != current->data || n > bytes) return 1;
    memcpy(dst, src, n);
    return 0;
}
int cuMemcpyDtoH_v2(void *dst, void *src, size_t n) {
    if (src != current->data || n > bytes) return 1;
    memcpy(dst, src, n);
    return 0;
}
int cuMemsetD32_v2(uint32_t *dst, uint32_t value, size_t count) {
    if (dst != current->data || count > bytes/4) return 1;
    for (size_t i=0; i<count; i++) dst[i] = value;
    return 0;
}
int cuModuleLoadData(void **module, const char *ptx) { *module = current; return !strstr(ptx, ".entry"); }
int cuModuleGetFunction(void **function, void *module, const char *name) {
    *function = !strcmp(name, "peer_copy") ? module : NULL;
    return 0;
}
int cuLaunchKernel(void *function, unsigned gx, unsigned gy, unsigned gz, unsigned bx, unsigned by,
                   unsigned bz, unsigned shared, void *stream, void **args, void *extra) {
    if (gy*gz*by*bz != 1 || shared || stream || extra) return 1;
    uint32_t *dst = (void *)(uintptr_t)*(uint64_t *)args[0];
    if (function) {
        uint32_t *src = (void *)(uintptr_t)*(uint64_t *)args[1];
        if (function != current || !peer || gx*bx*4 != bytes) return 1;
        if (transfers < 4 ? src != peer->data || dst != current->data :
                            dst != peer->data || src != current->data) return 1;
        memcpy(dst, src, bytes);
        transfers++;
        if (current == cards && ((peer == cards+1 && transfers == 8) ||
                                 (peer == cards+2 && transfers == 4))) dst[bytes/4-1] ^= 1;
        return 0;
    }
    if (gx != 8 || bx != 512 || dst != current->data) return 1;
    for (unsigned i=0; i<gx; i++) dst[2*i] = current == cards+1 ? 530000 : 265000;
    // Exact result is 16,384. Return bad math on the third GPU despite a fast clock.
    for (unsigned i=0; i<gx*bx*16; i++) dst[2*gx+i] = 0x46800000;
    if (current == cards+2) dst[2*gx] = 0;
    return 0;
}
