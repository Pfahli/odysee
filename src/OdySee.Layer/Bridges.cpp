// Bridges to the stereo layers the game runs with, so the Hub's in-game panel can show their key settings:
//  * Geo-11: depth (separation, percent) and convergence through its nvapi64.dll (NvAPI_Stereo_* by interface id).
//  * ReShade: the depth-3D shader's settings (SuperDepth3D, Rendepth, …) through ReShade's add-on API; this dll
//    registers itself as an add-on (ReShade lists it as "OdySee").
#include "Layer.h"
#include <vector>
#include <string>
#include <algorithm>
#include <cstring>
#include <cctype>
#include <psapi.h>
#include "third_party/reshade/reshade_events.hpp"
#ifndef RESHADE_API_VERSION
#define RESHADE_API_VERSION 20   // headers of ReShade 6.8.0 (third_party/reshade)
#endif

namespace layer
{
    // ================================================================== Geo-11
    using NvQueryFn = void* (__cdecl*)(unsigned int);
    using NvInitFn = int(__cdecl*)();
    using NvCreateHandleFn = int(__cdecl*)(IUnknown*, void**);
    using NvSetFn = int(__cdecl*)(void*, float);
    using NvGetFn = int(__cdecl*)(void*, float*);

    static struct
    {
        bool ok = false; int attempts = 0; ULONGLONG next = 0, lastRead = 0;
        NvSetFn setSep = nullptr, setConv = nullptr; NvGetFn getSep = nullptr, getConv = nullptr;
        void* handle = nullptr;
        float appliedSep = -2.f, appliedConv = -2.f;
    } nv;

    static bool Geo11Connect(IUnknown* device)
    {
        // Geo-11 brings its own nvapi64.dll (game folder). On NVIDIA PCs the driver's copy (System32) is loaded as well and
        // does not offer stereo any more: take the one outside the system folder. Never load either ourselves.
        HMODULE m = nullptr;
        {
            HMODULE mods[512]; DWORD need = 0;
            wchar_t sys[MAX_PATH]; UINT sl = GetSystemDirectoryW(sys, MAX_PATH);
            if (K32EnumProcessModules(GetCurrentProcess(), mods, sizeof(mods), &need))
                for (DWORD i = 0; i < need / sizeof(HMODULE) && i < 512; i++)
                {
                    wchar_t p[MAX_PATH]; if (!GetModuleFileNameW(mods[i], p, MAX_PATH)) continue;
                    const wchar_t* name = wcsrchr(p, L'\\'); name = name ? name + 1 : p;
                    if (_wcsicmp(name, L"nvapi64.dll") != 0) continue;
                    if (sl && _wcsnicmp(p, sys, sl) == 0) continue;   // NVIDIA's driver copy
                    m = mods[i]; break;
                }
        }
        if (!m) { if (nv.attempts == 1) Log("Geo-11's nvapi64.dll is not loaded in the game: depth/convergence stay with Geo-11's keys"); return false; }
        auto qi = (NvQueryFn)GetProcAddress(m, "nvapi_QueryInterface");
        if (!qi) return false;
        auto init = (NvInitFn)qi(0x0150E828u);
        auto create = (NvCreateHandleFn)qi(0xAC7E37F4u);
        nv.setSep = (NvSetFn)qi(0x5C069FA3u); nv.getSep = (NvGetFn)qi(0x451F2134u);
        nv.setConv = (NvSetFn)qi(0x3DD6B54Bu); nv.getConv = (NvGetFn)qi(0x4AB00934u);
        wchar_t path[MAX_PATH]; GetModuleFileNameW(m, path, MAX_PATH);
        bool report = nv.attempts == 1 || nv.attempts % 10 == 0;
        if (!create || !nv.setSep || !nv.getSep)
        {
            if (report) Log("Geo-11 nvapi (%ls): stereo functions missing (create %p, set %p, get %p)", path, (void*)create, (void*)nv.setSep, (void*)nv.getSep);
            return false;
        }
        int ri = init ? init() : -999;
        // a handle for the game's device; Geo-11 may only know its own wrapped device, so a null handle is tried as well
        void* h = nullptr;
        int rc = create(device, &h);
        float s = 0;
        int rg = nv.getSep(h, &s);
        if (rg != 0 && h) { void* none = nullptr; float s2 = 0; if (nv.getSep(none, &s2) == 0) { h = none; s = s2; rg = 0; } }
        if (rg != 0)
        {
            if (report) Log("Geo-11 nvapi (%ls): no stereo depth yet (init %d, create handle %d, get separation %d; attempt %d)", path, ri, rc, rg, nv.attempts);
            return false;
        }
        nv.handle = h;
        float c = 0; if (nv.getConv) nv.getConv(nv.handle, &c);
        Log("Geo-11 depth control connected (%ls): separation %.1f %%, convergence %.3f", path, s, c);
        return true;
    }

    void Geo11Frame(IUnknown* device)
    {
        if (!device) return;
        ULONGLONG now = GetTickCount64();
        if (!nv.ok)
        {
            if (nv.attempts >= 30 || now < nv.next) return;   // Geo-11 sets up its stereo a little after the first frames
            nv.next = now + 1000; nv.attempts++;
            nv.ok = Geo11Connect(device);
            if (!nv.ok) return;
        }
        if (g_set.separation >= 0 && g_set.separation != nv.appliedSep)
        {
            float v = g_set.separation > 100 ? 100 : g_set.separation;
            if (nv.setSep(nv.handle, v) == 0) Log("Geo-11 separation %.1f %%", v);
            nv.appliedSep = g_set.separation;
        }
        if (g_set.convergence >= 0 && g_set.convergence != nv.appliedConv && nv.setConv)
        {
            if (nv.setConv(nv.handle, g_set.convergence) == 0) Log("Geo-11 convergence %.3f", g_set.convergence);
            nv.appliedConv = g_set.convergence;
        }
        if (g_shared && now - nv.lastRead > 300)
        {
            nv.lastRead = now;
            float s = 0, c = 0;
            if (nv.getSep(nv.handle, &s) == 0) g_shared->status.separation = s;
            if (nv.getConv && nv.getConv(nv.handle, &c) == 0) g_shared->status.convergence = c;
            g_shared->status.geo11 = 1;
        }
    }

    // ================================================================== ReShade
    using namespace reshade::api;
    using RegisterAddonFn = bool(*)(void*, uint32_t);
    using RegisterEventFn = void(*)(reshade::addon_event, void*);

    struct Uniform { effect_uniform_variable var; int kind; };
    static HMODULE s_reshade = nullptr;
    static uint32_t s_version = 0;
    static effect_runtime* s_rt = nullptr;
    static std::vector<Uniform> s_uniforms;
    static bool s_refresh = false;
    static ULONGLONG s_nextRefresh = 0;
    static int s_appliedUniformSeq = 0, s_appliedEffects = -1;

    static HMODULE FindReShade()
    {
        HMODULE mods[512]; DWORD need = 0;
        if (!K32EnumProcessModules(GetCurrentProcess(), mods, sizeof(mods), &need)) return nullptr;
        for (DWORD i = 0; i < need / sizeof(HMODULE) && i < 512; i++)
            if (mods[i] != g_module && GetProcAddress(mods[i], "ReShadeRegisterAddon") && GetProcAddress(mods[i], "ReShadeUnregisterAddon")) return mods[i];
        return nullptr;
    }

    static void __cdecl OnInitRuntime(effect_runtime* rt) { s_rt = rt; s_refresh = true; Log("ReShade runtime ready"); }
    static void __cdecl OnDestroyRuntime(effect_runtime* rt) { if (rt == s_rt) { s_rt = nullptr; s_uniforms.clear(); if (g_shared) g_shared->status.uniformCount = 0; } }
    static void __cdecl OnReloadedEffects(effect_runtime* rt) { if (rt == s_rt) s_refresh = true; }

    void ReShadeAttach()
    {
        if (s_version) return;
        s_reshade = FindReShade();
        if (!s_reshade) return;
        if (g_shared) g_shared->status.reshade = 1;
        auto reg = (RegisterAddonFn)GetProcAddress(s_reshade, "ReShadeRegisterAddon");
        auto ev = (RegisterEventFn)GetProcAddress(s_reshade, "ReShadeRegisterEvent");
        // newest API first; older ReShade builds accept only their own version or below
        for (uint32_t v = RESHADE_API_VERSION; v >= 1 && !s_version; v--) if (reg(g_module, v)) s_version = v;
        if (!s_version || !ev) { Log("ReShade found, but it did not accept the OdySee add-on (needs a ReShade build with add-on support)"); return; }
        ev(reshade::addon_event::init_effect_runtime, (void*)&OnInitRuntime);
        ev(reshade::addon_event::destroy_effect_runtime, (void*)&OnDestroyRuntime);
        ev(reshade::addon_event::reshade_reloaded_effects, (void*)&OnReloadedEffects);
        if (g_shared) g_shared->status.reshade = 2;
        Log("registered with ReShade as an add-on (API %u)", s_version);
    }

    static bool Important(const char* n)
    {
        static const char* keys[] = { "depth", "diverg", "zpd", "converg", "separ", "parallax", "strength", "pop", "offset", "ipd", "eye" };
        char low[64]; size_t i = 0; for (; n[i] && i < 63; i++) low[i] = (char)tolower((unsigned char)n[i]); low[i] = 0;
        for (auto k : keys) if (strstr(low, k)) return true;
        return false;
    }

    struct Collect { const char* effect; std::vector<std::pair<Uniform, OslUniform>>* out; };

    static void __cdecl CollectOne(effect_runtime* rt, effect_uniform_variable v, void* ud)
    {
        auto* c = static_cast<Collect*>(ud);
        char buf[256]; size_t sz = sizeof(buf);
        if (rt->get_annotation_string_from_uniform_variable(v, "source", buf, &sz) && buf[0]) return;   // timers, keys, depth …: not user settings
        format base = format::unknown; uint32_t rows = 0, cols = 0, arr = 0;
        rt->get_uniform_variable_type(v, &base, &rows, &cols, &arr);
        if (rows * cols > 1 || arr > 1) return;
        int kind = base == format::r32_float ? 0 : (base == format::r32_sint || base == format::r32_uint) ? 1 : base == format::r32_typeless ? 2 : -1;
        if (kind < 0) return;
        OslUniform u{};
        strncpy_s(u.effect, c->effect ? c->effect : "", _TRUNCATE);
        sz = sizeof(u.name); rt->get_uniform_variable_name(v, u.name, &sz);
        sz = sizeof(u.label);
        if (!rt->get_annotation_string_from_uniform_variable(v, "ui_label", u.label, &sz) || !u.label[0]) strncpy_s(u.label, u.name, _TRUNCATE);
        float f = 0; int32_t i = 0;
        u.minValue = kind == 2 ? 0.f : 0.f; u.maxValue = kind == 2 ? 1.f : kind == 1 ? 10.f : 1.f;
        if (rt->get_annotation_float_from_uniform_variable(v, "ui_min", &f, 1)) u.minValue = f; else if (rt->get_annotation_int_from_uniform_variable(v, "ui_min", &i, 1)) u.minValue = (float)i;
        if (rt->get_annotation_float_from_uniform_variable(v, "ui_max", &f, 1)) u.maxValue = f; else if (rt->get_annotation_int_from_uniform_variable(v, "ui_max", &i, 1)) u.maxValue = (float)i;
        if (rt->get_annotation_float_from_uniform_variable(v, "ui_step", &f, 1) && f > 0) u.step = f; else u.step = kind == 0 ? (u.maxValue - u.minValue) / 100.f : 1.f;
        if (kind == 0) rt->get_uniform_value_float(v, &u.value, 1);
        else if (kind == 1) { rt->get_uniform_value_int(v, &i, 1); u.value = (float)i; }
        else { bool b = false; rt->get_uniform_value_bool(v, &b, 1); u.value = b ? 1.f : 0.f; }
        u.kind = kind;
        c->out->push_back({ Uniform{ v, kind }, u });
    }

    static void RefreshUniforms()
    {
        std::vector<std::pair<Uniform, OslUniform>> all;
        std::string files = g_set.reshadeEffectFiles;
        if (files.empty()) { Collect c{ nullptr, &all }; s_rt->enumerate_uniform_variables(nullptr, &CollectOne, &c); }
        else
        {
            size_t p = 0;
            while (p <= files.size())
            {
                size_t e = files.find(';', p); if (e == std::string::npos) e = files.size();
                std::string f = files.substr(p, e - p);
                if (!f.empty()) { Collect c{ f.c_str(), &all }; s_rt->enumerate_uniform_variables(f.c_str(), &CollectOne, &c); }
                p = e + 1;
            }
        }
        // the depth / convergence style settings first
        std::stable_sort(all.begin(), all.end(), [](auto& a, auto& b) { return Important(a.second.name) && !Important(b.second.name); });
        s_uniforms.clear();
        int n = 0;
        if (g_shared)
            for (auto& [var, u] : all)
            {
                if (n >= OSL_MAX_UNIFORMS) break;
                g_shared->status.uniforms[n++] = u; s_uniforms.push_back(var);
            }
        if (g_shared) { g_shared->status.uniformCount = n; g_shared->status.reshade = 2; }
        if (n) Log("ReShade: %d shader settings available to the Hub", n);
    }

    void ReShadeFrame()
    {
        if (!s_rt) return;
        ULONGLONG now = GetTickCount64();
        if (s_refresh || (s_uniforms.empty() && now > s_nextRefresh)) { s_refresh = false; s_nextRefresh = now + 2000; RefreshUniforms(); }
        if (!g_shared) return;
        auto& c = g_shared->control;
        if (c.uniformSeq != s_appliedUniformSeq)
        {
            s_appliedUniformSeq = c.uniformSeq;
            int i = c.uniformIndex;
            if (i >= 0 && i < (int)s_uniforms.size())
            {
                auto& u = s_uniforms[i]; float v = c.uniformValue;
                if (u.kind == 0) s_rt->set_uniform_value_float(u.var, &v, 1);
                else if (u.kind == 1) { int32_t x = (int32_t)(v + (v < 0 ? -0.5f : 0.5f)); s_rt->set_uniform_value_int(u.var, &x, 1); }
                else { bool b = v >= 0.5f; s_rt->set_uniform_value_bool(u.var, &b, 1); }
                g_shared->status.uniforms[i].value = v;
            }
        }
        if (s_version >= 10 && g_set.reshadeEffects != s_appliedEffects)
        {
            s_appliedEffects = g_set.reshadeEffects;
            s_rt->set_effects_state(g_set.reshadeEffects != 0);
            g_shared->status.reshadeEffects = g_set.reshadeEffects;
        }
    }

    void ReShadeSave()
    {
        if (s_rt && s_version >= 10) { s_rt->save_current_preset(); Log("ReShade preset saved"); }
    }
}
