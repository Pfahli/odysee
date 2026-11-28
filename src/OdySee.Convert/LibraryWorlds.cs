using System.Runtime.InteropServices;
using OdySee.Convert.Native;

namespace OdySee.Convert
{
    /// <summary>Backgrounds of the full-screen 3D library.</summary>
    public enum LibraryWorld { Classic = 0, Black = 1, Moon = 2, Polygon = 3, Space = 4, Neon = 5 }

    /// <summary>
    /// The 3D background worlds of the library: whole scenes computed per pixel on the GPU (no images, no third-party assets),
    /// rendered once per eye with its own camera, so the moon's craters, the mountains and the stars have real depth. All of a
    /// scene sits behind the screen plane (the posters and text stay in front); at infinity the eyes see ~0.7 % of the width
    /// apart, which is comfortable on the Odyssey.
    /// </summary>
    public static unsafe class LibraryWorlds
    {
        public static readonly (LibraryWorld world, string name)[] All =
        {
            (LibraryWorld.Classic, "Classic (dark, film backdrop)"),
            (LibraryWorld.Black, "Black"),
            (LibraryWorld.Moon, "Moon with Earth"),
            (LibraryWorld.Polygon, "Polygon world"),
            (LibraryWorld.Space, "Deep space"),
            (LibraryWorld.Neon, "Neon grid"),
        };

        public const string Hlsl = @"
Texture2D EarthT : register(t0);   // real earth map (equirectangular), when downloaded
Texture2D MoonT : register(t1);    // real moon map (equirectangular), when downloaded
SamplerState S : register(s0);
cbuffer W : register(b0)
{
    float4 A;   // side (-1 right eye, 1 left eye, 0 single), time (s), eye aspect (w/h), world
    float4 B;   // separation (fraction of the half width), zero-parallax distance, real textures (1/0), -
    float4 C;   // head position relative to the screen centre, in viewing distances (x right, y up): window effect
};
struct VO { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
VO VSW(uint id : SV_VertexID)
{
    float2 t = float2((id << 1) & 2, id & 2);
    VO o; o.pos = float4(t * float2(2, -2) + float2(-1, 1), 0, 1); o.uv = t; return o;
}

float H1(float n) { return frac(sin(n) * 43758.5453); }
float H2(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
float H3(float3 p) { return frac(sin(dot(p, float3(127.1, 311.7, 74.7))) * 43758.5453); }
float2 H22(float2 p) { return frac(sin(float2(dot(p, float2(127.1, 311.7)), dot(p, float2(269.5, 183.3)))) * 43758.5453); }
float N2(float2 p)
{
    float2 i = floor(p), f = frac(p); float2 u = f * f * (3 - 2 * f);
    return lerp(lerp(H2(i), H2(i + float2(1, 0)), u.x), lerp(H2(i + float2(0, 1)), H2(i + float2(1, 1)), u.x), u.y);
}
float N3(float3 p)
{
    float3 i = floor(p), f = frac(p); float3 u = f * f * (3 - 2 * f);
    float a = lerp(lerp(H3(i), H3(i + float3(1, 0, 0)), u.x), lerp(H3(i + float3(0, 1, 0)), H3(i + float3(1, 1, 0)), u.x), u.y);
    float b = lerp(lerp(H3(i + float3(0, 0, 1)), H3(i + float3(1, 0, 1)), u.x), lerp(H3(i + float3(0, 1, 1)), H3(i + float3(1, 1, 1)), u.x), u.y);
    return lerp(a, b, u.z);
}
float F2(float2 p) { float s = 0, a = 0.5; for (int i = 0; i < 5; i++) { s += a * N2(p); p = p * 2.03 + 17.1; a *= 0.5; } return s; }
float F3(float3 p) { float s = 0, a = 0.5; for (int i = 0; i < 5; i++) { s += a * N3(p); p = p * 2.03 + 17.1; a *= 0.5; } return s; }

// camera: position, yaw, pitch, vertical field of view; off-axis stereo with the zero-parallax plane at B.y
void Camera(float2 uv, float3 cp, float yaw, float pitch, float fov, out float3 ro, out float3 rd)
{
    float3 fw = float3(sin(yaw) * cos(pitch), sin(pitch), cos(yaw) * cos(pitch));
    float3 rt = normalize(cross(float3(0, 1, 0), fw)), up = cross(fw, rt);
    float D = B.y, hh = tan(fov * 0.5) * D, hw = hh * A.z;
    float2 n = float2(uv.x * 2 - 1, 1 - uv.y * 2);
    float3 s = cp + fw * D + rt * (n.x * hw) + up * (n.y * hh);
    // the screen plane stays where it is; the eye follows the head (look around in the world as through a window)
    ro = cp + rt * (A.x * B.x * hw * 0.5 + C.x * D) + up * (C.y * D);
    rd = normalize(s - ro);
}

float Stars(float3 rd, float density, float scale)
{
    float3 c = floor(rd * scale); float h = H3(c);
    if (h < 1 - density) return 0;
    float3 ctr = (c + 0.5 + (float3(H3(c + 1.3), H3(c + 2.7), H3(c + 4.1)) - 0.5) * 0.6) / scale;
    float d = length(normalize(ctr) - rd) * scale;
    return saturate(1 - d * 2.2) * (0.4 + 0.6 * H3(c + 9.0));
}

// ---------------------------------------------------------------- moon with earth
float Craters(float2 p)
{
    float h = 0;
    [unroll] for (int o = 0; o < 3; o++)
    {
        float sc = o == 0 ? 0.14 : o == 1 ? 0.4 : 1.2;
        float2 q = p * sc, i = floor(q);
        [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++)
        {
            float2 c = i + float2(x, y), r2 = H22(c);
            float rad = 0.18 + 0.3 * H2(c + 3.1);
            float d = length(q - c - r2) / rad;
            // bowl inside, raised rim outside; both meet at the rim (no step in the height = no drawn circles)
            if (d < 1.8) h += (d < 1 ? (d * d - 1) * 0.5 + 0.211 : 0.22 * (exp(-5 * (d - 1) * (d - 1)) - 0.0408)) * rad / sc * 0.7;
        }
    }
    return h + (F2(p * 1.7) - 0.5) * 0.12;
}
float3 Moon(float2 uv)
{
    float t = A.y;
    float3 ro, rd; Camera(uv, float3(t * 0.15, 1.7, t * 0.4), 0.15, -0.10, 0.95, ro, rd);
    float3 sun = normalize(float3(-0.75, 0.22, 0.55));   // low sun: long crater shadows
    float3 col = 0;
    float2 guv = (ro.xz + rd.xz * (-ro.y / min(rd.y, -1e-4))) * 0.003;   // one moon map every ~330 m of ground (large-scale pattern)
    float2 gdx = ddx(guv), gdy = ddy(guv);
    if (rd.y < -0.0005)
    {
        float d = -ro.y / rd.y; float3 p = ro + rd * d;
        float e = 0.05, hc = Craters(p.xz);
        float3 n = normalize(float3(hc - Craters(p.xz + float2(e, 0)), e, hc - Craters(p.xz + float2(0, e))));
        float albedo = 0.42 + 0.18 * F2(p.xz * 0.35);
        if (B.z > 0.5)
        {
            // the real moon map supplies the large light / dark pattern (maria, highlands) as colour; the relief stays generated
            // (the map has too little detail for close-up relief: derived from it, it turns into noise)
            float l0 = dot(MoonT.SampleGrad(S, guv, gdx, gdy).rgb, float3(0.3, 0.59, 0.11));
            albedo *= 0.55 + 0.9 * l0;
        }
        float dif = saturate(dot(n, sun));
        col = albedo * (dif * float3(1.0, 0.98, 0.94) * 1.15 + 0.035);
        col = lerp(col, 0, saturate(d / 260));   // the horizon fades into the black sky
    }
    else
    {
        col = Stars(rd, 0.012, 160) * 0.9 + Stars(rd, 0.02, 420) * 0.5;
        // earth: far away, rotating slowly, lit from the same sun
        float3 ec = float3(95, 34, 210), oc = ro - ec; float r = 26;   // right half of the sky: the title text sits on the left
        float b = dot(oc, rd), c = dot(oc, oc) - r * r, h = b * b - c;
        float3 toE = normalize(ec - ro); float ang = acos(saturate(dot(rd, toE))), angR = asin(r / length(ec - ro));
        if (h > 0)
        {
            float3 p = ro + rd * (-b - sqrt(h)), n = normalize(p - ec);
            float rot = t * 0.02; float3 q = float3(n.x * cos(rot) - n.z * sin(rot), n.y, n.x * sin(rot) + n.z * cos(rot));
            float land = F3(q * 2.2 + 3.0), cloud = F3(q * 4.0 + float3(0, t * 0.01, 0));
            float2 euv = float2(atan2(q.z, q.x) / 6.2831853 + 0.5, 0.5 - asin(clamp(q.y, -1, 1)) / 3.14159265);
            float3 surf = land > 0.53 ? lerp(float3(0.20, 0.36, 0.14), float3(0.55, 0.47, 0.30), saturate((land - 0.53) * 5)) : lerp(float3(0.02, 0.07, 0.26), float3(0.04, 0.16, 0.42), land * 1.6);
            surf = abs(q.y) > 0.86 ? float3(0.92, 0.95, 1.0) : surf;
            if (B.z > 0.5) surf = EarthT.SampleLevel(S, euv, 1.5).rgb;   // the real earth (NASA Blue Marble)
            surf = lerp(surf, float3(1, 1, 1), smoothstep(0.55, 0.75, cloud) * (B.z > 0.5 ? 0.55 : 0.85));
            float3 sunE = normalize(float3(-0.85, 0.25, -0.45));   // earth: lit from the side (a half earth), not from behind
            float lit = saturate(dot(n, sunE) * 1.2 + 0.04);
            col = surf * lit + float3(0.25, 0.45, 1.0) * pow(1 - saturate(dot(n, -rd)), 3) * 0.6 * saturate(dot(n, sunE) + 0.3);
        }
        else col += float3(0.3, 0.55, 1.0) * exp(-max(0, ang - angR) * 260) * 0.35;   // atmosphere glow
    }
    return col;
}

// ---------------------------------------------------------------- polygon world
float VH(float2 v) { return (F2(v * 0.045) - 0.42) * 26 + (H2(v) - 0.5) * 1.2; }
float TerrainH(float2 p, out float3 nrm)
{
    float2 g = p / 3.0, i = floor(g), f = frac(g);
    float2 a = i, b2 = i + float2(1, 1), c2 = f.x > f.y ? i + float2(1, 0) : i + float2(0, 1);
    float3 A3 = float3(a.x * 3, VH(a), a.y * 3), B3 = float3(b2.x * 3, VH(b2), b2.y * 3), C3 = float3(c2.x * 3, VH(c2), c2.y * 3);
    nrm = normalize(cross(C3 - A3, B3 - A3)); if (nrm.y < 0) nrm = -nrm;
    float3 pp = float3(p.x, 0, p.y);
    return A3.y - (nrm.x * (pp.x - A3.x) + nrm.z * (pp.z - A3.z)) / nrm.y;
}
float3 Polygon(float2 uv)
{
    float t = A.y;
    float3 ro, rd; Camera(uv, float3(10, 24, t * 2.5), 0.25, -0.22, 0.95, ro, rd);
    float3 sun = normalize(float3(-0.5, 0.35, 0.8));
    float3 sky = lerp(float3(0.98, 0.52, 0.32), float3(0.18, 0.12, 0.36), saturate(rd.y * 2.2 + 0.1));
    sky += float3(1.0, 0.75, 0.45) * pow(saturate(dot(rd, sun)), 300) * 3;
    float tt = 2, hit = -1; float3 n = 0;
    [loop] for (int s = 0; s < 110 && tt < 260; s++)
    {
        float3 p = ro + rd * tt; float3 nn; float h = max(TerrainH(p.xz, nn), 0);
        float dy = p.y - h;
        if (dy < 0.02) { hit = tt; n = h <= 0 ? float3(0, 1, 0) : nn; break; }
        tt += max(0.15, dy * 0.45);
    }
    if (hit < 0) return sky;
    float3 p = ro + rd * hit; float3 nn; float h = TerrainH(p.xz, nn);
    float3 alb = h <= 0 ? float3(0.10, 0.36, 0.55) : h < 1.2 ? float3(0.85, 0.75, 0.50) : h < 7 ? float3(0.30, 0.55, 0.22) : h < 12 ? float3(0.42, 0.38, 0.34) : float3(0.95, 0.95, 0.98);
    float lit = saturate(dot(n, sun)) * 1.1 + 0.28;
    float3 col = alb * lit * float3(1.0, 0.9, 0.82);
    return lerp(col, sky, saturate(hit / 260) * saturate(hit / 260));
}

// ---------------------------------------------------------------- deep space
float3 Space(float2 uv)
{
    float t = A.y;
    float3 ro, rd; Camera(uv, float3(0, 0, t * 0.6), t * 0.005, 0.05, 0.95, ro, rd);
    float neb = F3(rd * 2.6 + 1.7), neb2 = F3(rd * 5.3 + 9.1);
    float3 col = lerp(float3(0.01, 0.0, 0.03), float3(0.35, 0.08, 0.45), smoothstep(0.45, 0.85, neb)) + float3(0.0, 0.25, 0.32) * smoothstep(0.55, 0.9, neb2) * 0.8;
    col *= 0.6;
    // star layers at different distances: they shift between the eyes by different amounts (real depth)
    [unroll] for (int l = 0; l < 4; l++)
    {
        float R = 30 * pow(2.2, l);
        float b = dot(ro, rd), c = dot(ro, ro) - R * R, hh = b * b - c;   // shell around the origin; the camera moves inside it
        float3 p = ro + rd * (-b + sqrt(max(hh, 0)));
        col += Stars(normalize(p), 0.02, 90 + 40 * l) * (1.0 - 0.18 * l) * lerp(float3(0.8, 0.9, 1.0), float3(1.0, 0.85, 0.7), H1(l));
    }
    return col;
}

// ---------------------------------------------------------------- neon grid
float3 Neon(float2 uv)
{
    float t = A.y;
    float3 ro, rd; Camera(uv, float3(0, 2.2, t * 4.0), 0, -0.06, 0.95, ro, rd);
    float3 col = lerp(float3(0.10, 0.02, 0.20), float3(0.01, 0.0, 0.04), saturate(rd.y * 3));
    col += Stars(rd, 0.01, 200) * saturate(rd.y * 6) * 0.8;
    // sun with stripes, far behind the mountains
    float2 sp = float2(rd.x, rd.y - 0.10) / 0.22; float sd = length(sp);
    if (sd < 1 && !(sp.y < 0 && frac(sp.y * 7) < 0.35 + sp.y * 0.3)) col = lerp(float3(1.0, 0.85, 0.2), float3(1.0, 0.15, 0.55), saturate(0.5 - sp.y * 0.5));
    col += float3(1.0, 0.3, 0.6) * exp(-max(0, sd - 1) * 6) * 0.25;
    // mountains (far ridge)
    float ridge = (F2(float2(rd.x * 6 + 3, 0.5)) - 0.35) * 0.16;
    if (rd.y < ridge && rd.y > -0.002) col = lerp(float3(0.06, 0.0, 0.10), float3(0.5, 0.1, 0.7), smoothstep(ridge - 0.004, ridge, rd.y));
    if (rd.y < -0.0005)
    {
        float d = -ro.y / rd.y; float3 p = ro + rd * d;
        float2 q = p.xz * 0.5, g = (0.5 - abs(frac(q) - 0.5)) / max(fwidth(q), 1e-4);   // distance to the nearest grid line, in pixels
        float gl = 1 - saturate(min(g.x, g.y) - 0.5);
        float3 gc = lerp(float3(0.0, 0.9, 1.0), float3(1.0, 0.2, 0.8), saturate(d / 80));
        col = float3(0.02, 0.0, 0.05) + gc * gl * saturate(1.4 - d / 120);
        col = lerp(col, float3(0.10, 0.02, 0.20), saturate(d / 180));
    }
    return col;
}

float4 PSW(VO i) : SV_Target
{
    int w = (int)A.w;
    float3 c = w == 2 ? Moon(i.uv) : w == 3 ? Polygon(i.uv) : w == 4 ? Space(i.uv) : w == 5 ? Neon(i.uv) : float3(0, 0, 0);
    return float4(c, 1);
}";

        private static readonly object TexLock = new();
        private static (byte[] bgra, int w, int h)? _earth, _moon;

        /// <summary>Real earth and moon maps (BGRA, equirectangular) for the moon world; views created afterwards use them.</summary>
        public static void SetTextures((byte[] bgra, int w, int h)? earth, (byte[] bgra, int w, int h)? moon) { lock (TexLock) { _earth = earth; _moon = moon; } }
        public static bool HasTextures { get { lock (TexLock) return _earth != null && _moon != null; } }

        /// <summary>Renders one world into the currently bound render target and viewport (the caller restores its own pipeline).</summary>
        internal sealed class Renderer : IDisposable
        {
            private readonly IntPtr _vs, _ps, _cb, _sampler, _earthSrv, _moonSrv;
            public Renderer(IntPtr dev, IntPtr ctx)
            {
                _sampler = D3D.CreateSampler(dev, new D3D.SAMPLER_DESC { Filter = 0x15, AddressU = 1, AddressV = 2, AddressW = 1, MaxLOD = float.MaxValue });   // wrap across, mirror up/down: no seams when tiled
                lock (TexLock)
                {
                    if (_earth != null) _earthSrv = MipTexture(dev, ctx, _earth.Value);
                    if (_moon != null) _moonSrv = MipTexture(dev, ctx, _moon.Value);
                }
                _vs = D3D.CreateVS(dev, D3D.Compile(Hlsl, "VSW", "vs_5_0"));
                _ps = D3D.CreatePS(dev, D3D.Compile(Hlsl, "PSW", "ps_5_0"));
                _cb = D3D.CreateBuffer(dev, new D3D.BUFFER_DESC { ByteWidth = 48, Usage = D3D.D3D11_USAGE_DYNAMIC, BindFlags = D3D.BIND_CONSTANT_BUFFER, CPUAccessFlags = D3D.CPU_ACCESS_WRITE });
            }

            /// <param name="side">1 left eye, -1 right eye, 0 one view.</param>
            public void Draw(IntPtr ctx, LibraryWorld world, float side, float time, float eyeAspect, float headX = 0, float headY = 0)
            {
                if (D3D.Map(ctx, _cb, D3D.MAP_WRITE_DISCARD, 0, out var m) < 0) return;
                float* p = (float*)m.pData;
                p[0] = side; p[1] = time; p[2] = eyeAspect; p[3] = (int)world;
                p[4] = 0.014f; p[5] = 1.0f; p[6] = _earthSrv != IntPtr.Zero && _moonSrv != IntPtr.Zero ? 1 : 0; p[7] = 0;
                p[8] = headX; p[9] = headY; p[10] = 0; p[11] = 0;
                D3D.Unmap(ctx, _cb);
                D3D.OMSetBlendState(ctx, IntPtr.Zero);
                D3D.IASetInputLayout(ctx, IntPtr.Zero); D3D.IASetTopology(ctx, 4);
                D3D.VSSetShader(ctx, _vs); D3D.PSSetShader(ctx, _ps);
                D3D.VSSetCB(ctx, _cb); D3D.PSSetCB(ctx, _cb);
                D3D.PSSetSampler(ctx, _sampler);
                if (_earthSrv != IntPtr.Zero && _moonSrv != IntPtr.Zero) D3D.PSSetSRVs(ctx, _earthSrv, _moonSrv);
                D3D.Draw(ctx, 3);
                D3D.PSSetSRVs(ctx, IntPtr.Zero, IntPtr.Zero);
            }

            public void Dispose() { D3D.Release(_cb); D3D.Release(_ps); D3D.Release(_vs); D3D.Release(_sampler); if (_earthSrv != IntPtr.Zero) D3D.Release(_earthSrv); if (_moonSrv != IntPtr.Zero) D3D.Release(_moonSrv); }

            private static IntPtr MipTexture(IntPtr dev, IntPtr ctx, (byte[] bgra, int w, int h) img)
            {
                var tex = D3D.CreateTexture2D(dev, new D3D.TEXTURE2D_DESC { Width = (uint)img.w, Height = (uint)img.h, MipLevels = 0, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_SHADER_RESOURCE | D3D.BIND_RENDER_TARGET, MiscFlags = 0x1 /* GENERATE_MIPS */ });
                fixed (byte* p = img.bgra) D3D.UpdateSubresource(ctx, tex, p, (uint)img.w * 4);
                var srv = D3D.CreateSRV(dev, tex);
                D3D.GenerateMips(ctx, srv);
                D3D.Release(tex);
                return srv;
            }
        }

        /// <summary>
        /// Renders a world side by side (left | right eye, each <paramref name="eyeW"/> × <paramref name="h"/>) into a BMP file,
        /// without a window: previews in the settings and checks.
        /// </summary>
        public static void RenderPreview(LibraryWorld world, int eyeW, int h, string bmpPath, float time = 20, float headX = 0, float headY = 0)
        {
            var (dev, ctx) = D3D.CreateDevice(IntPtr.Zero);
            try
            {
                uint w = (uint)(eyeW * 2);
                var tex = D3D.CreateTexture2D(dev, new D3D.TEXTURE2D_DESC { Width = w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_RENDER_TARGET });
                var rtv = D3D.CreateRTV(dev, tex);
                using (var r = new Renderer(dev, ctx))
                {
                    D3D.ClearRTV(ctx, rtv, 0, 0, 0);
                    D3D.OMSetRT(ctx, rtv);
                    for (int e = 0; e < 2; e++)
                    {
                        D3D.RSSetViewport(ctx, new D3D.VIEWPORT { X = e * eyeW, W = eyeW, H = h, MaxZ = 1 });
                        r.Draw(ctx, world, e == 0 ? 1 : -1, time, eyeW / (float)h, headX, headY);
                    }
                }
                var st = D3D.CreateTexture2D(dev, new D3D.TEXTURE2D_DESC { Width = w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_STAGING, CPUAccessFlags = D3D.CPU_ACCESS_READ });
                D3D.CopyResource(ctx, st, tex);
                if (D3D.Map(ctx, st, D3D.MAP_READ, 0, out var m) >= 0)
                {
                    int size = (int)w * h * 4;
                    using var bw = new BinaryWriter(File.Create(bmpPath));
                    bw.Write((ushort)0x4D42); bw.Write(54 + size); bw.Write(0); bw.Write(54); bw.Write(40); bw.Write((int)w); bw.Write(-h); bw.Write((ushort)1); bw.Write((ushort)32); bw.Write(0); bw.Write(size); bw.Write(2835); bw.Write(2835); bw.Write(0); bw.Write(0);
                    var row = new byte[w * 4];
                    for (int y = 0; y < h; y++) { Marshal.Copy((IntPtr)((byte*)m.pData + y * m.RowPitch), row, 0, row.Length); bw.Write(row); }
                    D3D.Unmap(ctx, st);
                }
                D3D.Release(st); D3D.Release(rtv); D3D.Release(tex);
            }
            finally { D3D.Release(ctx); D3D.Release(dev); }
        }
    }
}
