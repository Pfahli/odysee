// Shared memory between the OdySee in-game layer (dxgi.dll inside the game) and the OdySee Hub.
// Name: Local\OdySeeLayer_<pid of the game>. Plain data, packed to 4 bytes; the Hub mirrors it in C#
// (src/OdySee.Games/Layer/LayerLink.cs) and checks magic, version and size before using it.
//
// Control: the Hub writes the fields, then increments control.seq; the layer applies them on its next frame.
// Status: the layer rewrites it about 4 times a second and increments status.seq.
#pragma once
#include <cstdint>

#define OSL_MAGIC 0x314C534Fu   // "OSL1"
#define OSL_VERSION 1u
#define OSL_MAX_UNIFORMS 32

#pragma pack(push, 4)
struct OslUniform
{
    char effect[64];        // ReShade effect file, e.g. "SuperDepth3D.fx"
    char name[64];          // uniform variable name
    char label[64];         // ui_label (or the name)
    float value, minValue, maxValue, step;
    int32_t kind;           // 0 float, 1 int, 2 bool
    int32_t reserved;
};

struct OslControl
{
    int32_t seq;            // bumped by the Hub after writing
    int32_t enable3D;       // 1 = 3D, 0 = flat (both eyes see the left view, lens off)
    int32_t swapEyes;       // 1 = left/right exchanged
    int32_t lens;           // 1 = switch the lens to 3D while weaving
    int32_t latencyFrames;  // eye-tracking prediction in frames (0..4)
    float separation;       // Geo-11 depth in percent (0..100); < 0 = leave as the game/Geo-11 has it
    float convergence;      // Geo-11 convergence; < 0 = leave
    int32_t reshadeEffects; // 1 = ReShade effects on
    int32_t uniformSeq;     // bumped to apply uniformIndex = uniformValue
    int32_t uniformIndex;
    float uniformValue;
    int32_t saveSeq;        // bumped: store these settings as the game's defaults (and save the ReShade preset)
    int32_t reserved[8];
};

struct OslStatus
{
    int32_t seq;
    int32_t api;            // 0 nothing yet, 11 = Direct3D 11, 12 = Direct3D 12
    int32_t weaving;        // 1 = the SR weaver runs on the game's frames
    int32_t srState;        // 0 idle, 1 connecting to the SR service, 2 ready, 3 runtime missing, 4 weaver failed
    int32_t width, height, format;
    float fps;
    int32_t geo11;          // 1 = Geo-11 depth/convergence can be changed
    float separation, convergence;
    int32_t reshade;        // 0 none, 1 loaded, 2 connected (uniforms below)
    int32_t reshadeEffects;
    int32_t uniformCount;
    OslUniform uniforms[OSL_MAX_UNIFORMS];
    int32_t lensOn;
    int32_t reserved[7];
    char exeName[128];
    char message[256];
};

struct OslShared
{
    uint32_t magic, version, size, layerPid;
    OslControl control;
    OslStatus status;
};
#pragma pack(pop)

// the Hub reads these offsets directly (LayerLink.cs)
#include <cstddef>
static_assert(sizeof(OslUniform) == 216, "OslUniform layout");
static_assert(sizeof(OslControl) == 80, "OslControl layout");
static_assert(offsetof(OslShared, control) == 16 && offsetof(OslShared, status) == 96, "OslShared layout");
static_assert(offsetof(OslStatus, uniforms) == 56 && offsetof(OslStatus, exeName) == 7000, "OslStatus layout");
static_assert(sizeof(OslShared) == 7480, "OslShared size");
