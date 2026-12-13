// SifasTexDecode.dll: ETC / ETC2 / Unity-crunched ETC textures -> RGBA32, for the Direct3D 11 path (D3D has no ETC formats
// and Unity's standalone player cannot unpack them: "Failed to decompress ... ETC2 UNorm"). Wraps the decoders vendored from
// texture2ddecoder 1.0.6 (MIT, etc.cpp) and Unity's crunch fork (zlib, unitycrunch/). Built by ../build.sh (mingw, Docker).
#include <stdint.h>
#include <string.h>
#include <stdlib.h>
#include "etc.h"
#include "unitycrunch.h"

// Linux (libSifasTexDecode.so, ../build_linux.sh, user 12-13): the same two functions with default visibility
#ifdef _WIN32
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

static void bgra_to_rgba(uint8_t* p, long n) {
    for (long i = 0; i < n; i++, p += 4) { uint8_t t = p[0]; p[0] = p[2]; p[2] = t; }
}

// Unity TextureFormat: 34 ETC_RGB4, 45 ETC2_RGB, 46 ETC2_RGBA1, 47 ETC2_RGBA8 (block data of one mip level)
// rgba: w * h * 4 bytes. Returns 1 on success, 0 for an unknown format.
EXPORT int sifas_etc_decode(int format, const uint8_t* data, int w, int h, uint8_t* rgba) {
    int ok;
    switch (format) {
        case 34: ok = decode_etc1(data, w, h, (uint32_t*)rgba); break;
        case 45: ok = decode_etc2(data, w, h, (uint32_t*)rgba); break;
        case 46: ok = decode_etc2a1(data, w, h, (uint32_t*)rgba); break;
        case 47: ok = decode_etc2a8(data, w, h, (uint32_t*)rgba); break;
        default: return 0;
    }
    if (ok) bgra_to_rgba(rgba, (long)w * h);
    return ok;
}

// One level of a crunched texture (Unity .crn data, ETC_RGB4Crunched 64 / ETC2_RGBA8Crunched 65) -> RGBA32 (w * h * 4 bytes, w / h of that level). Returns 1 on success.
EXPORT int sifas_crunch_decode(const uint8_t* data, uint32_t size, int level, int unityFormat, int w, int h, uint8_t* rgba) {
    void* blocks = 0; uint32_t n = 0;
    if (!unity_crunch_unpack_level(data, size, (uint32_t)level, &blocks, &n)) return 0;
    int ok = unityFormat == 64 ? decode_etc1((uint8_t*)blocks, w, h, (uint32_t*)rgba)
           : unityFormat == 65 ? decode_etc2a8((uint8_t*)blocks, w, h, (uint32_t*)rgba) : 0;
    delete[] (uint8_t*)blocks;
    if (ok) bgra_to_rgba(rgba, (long)w * h);
    return ok;
}
