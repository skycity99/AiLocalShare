namespace AiLocalShare.App.Views.Dx11;

/// <summary>
/// High-performance zero-VB HLSL SM5.0 shader suite modeled after native Flip-Model DX11 engines:
/// 1) GPU Compute Shader (cs_5_0, 256 threads/group) updating 16,384 3D particles with zero CPU<->GPU transfer!
/// 2) Zero-VB SV_VertexID Billboard light-streak Particle VS/PS
/// 3) Zero-VB SV_VertexID StructuredBuffer 3D Instanced Cube & Wireframe shaders (matching WPF velvet-black style!)
/// 4) Ping-Pong Trail blend + 1/2 -> 1/4 dual-stage separable HDR Bloom (32-bit R11G11B10_FLOAT!)
/// </summary>
internal static class SnakeDx11ComputeShaders
{
    public const string FullscreenVS = """
        struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        VSOut main(uint id : SV_VertexID) {
            VSOut o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.uv = uv;
            o.pos = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
            return o;
        }
        """;

    public const string ParticleCS = """
        struct Particle {
            float4 posLife; // xyz = world pos, w = remaining life (0..maxLife)
            float4 velSize; // xyz = velocity, w = size
            float4 color;   // rgba
        };

        RWStructuredBuffer<Particle> uParticles : register(u0);

        cbuffer ComputeCB : register(b0) {
            float4 uTimeDt;      // x = time, y = dt, z = particleCount, w = aspect
            float4 uBurstPos;    // xy = burst world pos, z = burstRadius, w = burstCount (0 = none)
            float4 uBurstColor;  // rgb = burst color, w = seed
        };

        float hash11(float p) {
            p = frac(p * 0.1031);
            p *= p + 33.33;
            p *= p + p;
            return frac(p);
        }

        [numthreads(256, 1, 1)]
        void main(uint3 dtid : SV_DispatchThreadID) {
            uint idx = dtid.x;
            uint total = (uint)uTimeDt.z;
            if (idx >= total) return;

            Particle p = uParticles[idx];
            float dt = uTimeDt.y;
            float t = uTimeDt.x;
            float aspect = uTimeDt.w;

            // Burst particles occupy top slots [total - 4096 .. total)
            bool isBurstSlot = idx >= (total - 4096);
            if (isBurstSlot) {
                if (p.posLife.w > 0.0) {
                    p.posLife.xyz += p.velSize.xyz * dt;
                    p.velSize.y -= 0.72 * dt; // subtle gravity arc
                    p.velSize.xz *= exp(-2.4 * dt);
                    p.posLife.w = max(0.0, p.posLife.w - dt);
                }
                if (uBurstPos.w > 0.0) {
                    uint local = idx - (total - 4096);
                    uint start = (uint)uBurstColor.w % 4096;
                    uint cnt = (uint)uBurstPos.w;
                    uint rel = (local + 4096 - start) % 4096;
                    if (rel < cnt) {
                        float rnd = hash11(idx * 0.17 + t * 31.7);
                        float ang = rnd * 6.2831853;
                        float spd = (0.32 + hash11(rnd + 1.3) * 0.95) * uBurstPos.z;
                        p.posLife = float4(uBurstPos.xy, -0.04, 0.34 + hash11(rnd + 2.7) * 0.38);
                        p.velSize = float4(cos(ang) * spd, sin(ang) * spd * 0.85 + 0.10, (hash11(rnd + 3.9) - 0.5) * 0.25, 0.0032 + hash11(rnd + 5.1) * 0.0032);
                        p.color = float4(uBurstColor.rgb, 0.72);
                    }
                }
            } else {
                // Only first 320 slots are calm subtle stardust (rest stay parked!)
                if (idx >= 320) {
                    p.posLife.w = 0.0;
                    uParticles[idx] = p;
                    return;
                }
                p.posLife.x += p.velSize.x * dt;
                p.posLife.y += p.velSize.y * dt + sin(t * 0.6 + idx * 0.04) * 0.002 * dt;
                float bx = aspect * 0.96;
                if (p.posLife.x < -bx) p.posLife.x = bx;
                if (p.posLife.x > bx) p.posLife.x = -bx;
                if (p.posLife.y < -0.90) p.posLife.y = 0.90;
                if (p.posLife.y > 0.90) p.posLife.y = -0.90;
                p.posLife.w = 0.32 + 0.25 * sin(t * 1.4 + idx * 0.77);
            }

            uParticles[idx] = p;
        }
        """;

    public const string ParticleVS = """
        struct Particle {
            float4 posLife;
            float4 velSize;
            float4 color;
        };
        StructuredBuffer<Particle> uParticles : register(t0);
        cbuffer Params : register(b0) {
            float4 uResTime;
            float4 uArenaInfo; // z = aspect
        };
        struct VSOut {
            float4 pos : SV_POSITION;
            float2 uv  : TEXCOORD0;
            float4 col : COLOR0;
        };

        static const float2 kCorners[6] = {
            float2(-1, -1), float2(-1,  1), float2( 1,  1),
            float2(-1, -1), float2( 1,  1), float2( 1, -1)
        };

        VSOut main(uint vid : SV_VertexID) {
            VSOut o;
            uint pid = vid / 6;
            uint cid = vid % 6;
            Particle p = uParticles[pid];
            float2 corner = kCorners[cid];
            o.uv = corner;

            bool alive = p.posLife.w > 0.001;
            if (!alive) {
                o.pos = float4(2, 2, 0, 1);
                o.col = float4(0, 0, 0, 0);
                return o;
            }

            // Velocity-aligned Billboard light streak!
            float2 vel = p.velSize.xy;
            float spd = length(vel);
            float2 fwd = spd > 0.02 ? (vel / spd) : float2(1, 0);
            float2 right = float2(-fwd.y, fwd.x);
            float stretch = 1.0 + min(2.4, spd * 1.5);
            float sz = p.velSize.w;
            float2 offset = fwd * (corner.x * sz * stretch) + right * (corner.y * sz);
            float2 wp = p.posLife.xy + offset;
            o.pos = float4(wp.x / uArenaInfo.z, wp.y, 0.5, 1.0);

            float alpha = saturate(p.posLife.w * 1.5) * p.color.a * 0.48;
            o.col = float4(p.color.rgb * 0.92, alpha);
            return o;
        }
        """;

    public const string ParticlePS = """
        struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 col : COLOR0; };
        float4 main(VSOut i) : SV_TARGET {
            float d = dot(i.uv, i.uv);
            float glow = exp(-d * 3.8);
            return float4(i.col.rgb * glow, i.col.a * glow);
        }
        """;

    public const string ZeroVbCubeVS = """
        struct CubeInst {
            float4 posScale;
            float4 rotGlow;
            float4 color;
        };
        StructuredBuffer<CubeInst> uCubes : register(t0);
        cbuffer Params : register(b0) {
            float4 uResTime;
            float4 uArenaInfo; // z = aspect
        };
        struct VSOut {
            float4 pos   : SV_POSITION;
            float3 norm  : TEXCOORD0;
            float3 local : TEXCOORD1;
            float4 col   : COLOR0;
            float  glow  : TEXCOORD2;
        };

        static const float3 kPos[36] = {
            float3(-1,-1,-1),float3(-1,1,-1),float3(1,1,-1), float3(-1,-1,-1),float3(1,1,-1),float3(1,-1,-1),
            float3(1,-1,1),float3(1,1,1),float3(-1,1,1),     float3(1,-1,1),float3(-1,1,1),float3(-1,-1,1),
            float3(-1,1,-1),float3(-1,1,1),float3(1,1,1),    float3(-1,1,-1),float3(1,1,1),float3(1,-1+2,-1),
            float3(-1,-1,1),float3(-1,-1,-1),float3(1,-1,-1),float3(-1,-1,1),float3(1,-1,-1),float3(1,-1,1),
            float3(1,-1,-1),float3(1,1,-1),float3(1,1,1),    float3(1,-1,-1),float3(1,1,1),float3(1,-1,1),
            float3(-1,-1,1),float3(-1,1,1),float3(-1,1,-1),  float3(-1,-1,1),float3(-1,1,-1),float3(-1,-1,-1)
        };
        static const float3 kNorm[6] = {
            float3(0,0,-1), float3(0,0,1), float3(0,1,0), float3(0,-1,0), float3(1,0,0), float3(-1,0,0)
        };

        float3 rotXYZ(float3 p, float3 a) {
            float cx = cos(a.x), sx = sin(a.x), cy = cos(a.y), sy = sin(a.y), cz = cos(a.z), sz = sin(a.z);
            float3 p1 = float3(p.x, p.y * cx - p.z * sx, p.y * sx + p.z * cx);
            float3 p2 = float3(p1.x * cy + p1.z * sy, p1.y, -p1.x * sy + p1.z * cy);
            return float3(p2.x * cz - p2.y * sz, p2.x * sz + p2.y * cz, p2.z);
        }

        VSOut main(uint vid : SV_VertexID) {
            uint iid = vid / 36;
            uint cid = vid % 36;
            CubeInst ins = uCubes[iid];
            float3 lp = kPos[cid];
            float3 ln = kNorm[cid / 6];
            float3 rp = rotXYZ(lp * ins.posScale.w, ins.rotGlow.xyz);
            float3 wp = rp + ins.posScale.xyz;
            float persp = 1.0 / (1.0 + wp.z * 0.25);

            VSOut o;
            o.pos = float4(wp.x / uArenaInfo.z * persp, wp.y * persp, saturate(0.5 + wp.z * 0.08), 1.0);
            o.norm = normalize(rotXYZ(ln, ins.rotGlow.xyz));
            o.local = lp;
            o.col = ins.color;
            o.glow = ins.rotGlow.w;
            return o;
        }
        """;

    public const string ZeroVbWireVS = """
        struct CubeInst { float4 posScale; float4 rotGlow; float4 color; };
        StructuredBuffer<CubeInst> uWires : register(t0);
        cbuffer Params : register(b0) { float4 uResTime; float4 uArenaInfo; };
        struct VSOut { float4 pos : SV_POSITION; float4 col : COLOR0; };

        static const float3 kWire[24] = {
            float3(-1,-1,-1),float3(1,-1,-1), float3(1,-1,-1),float3(1,1,-1),
            float3(1,1,-1),float3(-1,1,-1),   float3(-1,1,-1),float3(-1,-1,-1),
            float3(-1,-1,1),float3(1,-1,1),   float3(1,-1,1),float3(1,1,1),
            float3(1,1,1),float3(-1,1,1),     float3(-1,1,1),float3(-1,-1,1),
            float3(-1,-1,-1),float3(-1,-1,1), float3(1,-1,-1),float3(1,-1,1),
            float3(1,1,-1),float3(1,1,1),     float3(-1,1,-1),float3(-1,1,1)
        };

        float3 rotXYZ(float3 p, float3 a) {
            float cx = cos(a.x), sx = sin(a.x), cy = cos(a.y), sy = sin(a.y), cz = cos(a.z), sz = sin(a.z);
            float3 p1 = float3(p.x, p.y * cx - p.z * sx, p.y * sx + p.z * cx);
            float3 p2 = float3(p1.x * cy + p1.z * sy, p1.y, -p1.x * sy + p1.z * cy);
            return float3(p2.x * cz - p2.y * sz, p2.x * sz + p2.y * cz, p2.z);
        }

        VSOut main(uint vid : SV_VertexID) {
            CubeInst ins = uWires[vid / 24];
            float3 wp = rotXYZ(kWire[vid % 24] * ins.posScale.w, ins.rotGlow.xyz) + ins.posScale.xyz;
            float persp = 1.0 / (1.0 + wp.z * 0.25);
            VSOut o;
            o.pos = float4(wp.x / uArenaInfo.z * persp, wp.y * persp, saturate(0.5 + wp.z * 0.08), 1.0);
            o.col = float4(ins.color.rgb * (1.15 + ins.rotGlow.w * 0.35), ins.color.a);
            return o;
        }
        """;

    public const string WirePS = """
        struct VSOut { float4 pos : SV_POSITION; float4 col : COLOR0; };
        float4 main(VSOut i) : SV_TARGET { return i.col; }
        """;

    public const string CubePS = """
        struct VSOut {
            float4 pos   : SV_POSITION;
            float3 norm  : TEXCOORD0;
            float3 local : TEXCOORD1;
            float4 col   : COLOR0;
            float  glow  : TEXCOORD2;
        };
        float4 main(VSOut i) : SV_TARGET {
            float3 n = normalize(i.norm);
            float3 lightDir = normalize(float3(0.42, 0.72, -0.88));
            float diff = 0.74 + 0.26 * saturate(dot(n, lightDir));
            float3 h = normalize(lightDir + float3(0, 0, -1));
            float spec = pow(saturate(dot(n, h)), 34.0);

            float ax = abs(i.local.x), ay = abs(i.local.y), az = abs(i.local.z);
            float mid = ax + ay + az - max(ax, max(ay, az)) - min(ax, min(ay, az));
            float edgeLine = smoothstep(0.86, 0.99, mid);
            float3 base = i.col.rgb * diff * (0.86 + i.glow * 0.16);
            base += lerp(i.col.rgb, float3(1, 1, 1), 0.65) * (edgeLine * 0.52) + float3(1, 1, 1) * (spec * 0.22);
            return float4(base, i.col.a);
        }
        """;

    public const string BgPS = """
        cbuffer Params : register(b0) {
            float4 uResTime;
            float4 uArenaInfo;
            float4 uPortal0; // xy = A uv, zw = B uv
            float4 uPortal1; // xy = A uv, zw = B uv
            float4 uPortalMeta; // x = count, y = aspect, zw = unused
            float4 uRipple;     // xy = impact center uv, z = radius/age (0..1), w = strength (0..1)
        };

        float drawPortalRing(float2 uv, float2 center, float aspect, float t, float3 baseCol) {
            float2 d = (uv - center) * float2(aspect, 1.0);
            float r = length(d);
            float outer = smoothstep(0.0055, 0.0012, abs(r - 0.032));
            float ang = atan2(d.y, d.x) + t * 2.2;
            float dash = step(0.0, sin(ang * 8.0));
            float inner = smoothstep(0.0038, 0.0008, abs(r - 0.021)) * dash;
            return outer + inner * 0.85;
        }

        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            // Exact deep velvet cyber-black matching Screenshot #1!
            float3 col = float3(0.011, 0.016, 0.044);

            // Subtle faint 5-cell reference grid inside arena + real-time GPU Impact Grid Ripples!
            float2 auv = (uv - float2(0.03, 0.06)) / float2(0.94, 0.88);
            float2 gridAuv = auv;
            float rippleGlow = 0.0;
            if (uRipple.w > 0.005) {
                float2 rd = (uv - uRipple.xy) * float2(uPortalMeta.y, 1.0);
                float rDist = length(rd);
                float waveRadius = uRipple.z * 0.85;
                float ringDelta = rDist - waveRadius;
                float band = exp(-ringDelta * ringDelta * 260.0) * uRipple.w;
                float2 rDir = rDist > 0.001 ? (rd / rDist) : float2(0.0, 0.0);
                gridAuv += rDir * sin(ringDelta * 75.0) * band * 0.018;
                rippleGlow = band;
            }
            if (auv.x >= 0.0 && auv.x <= 1.0 && auv.y >= 0.0 && auv.y <= 1.0) {
                float2 df = abs(frac(gridAuv * float2(uArenaInfo.x / 5.0, uArenaInfo.y / 5.0)) - 0.5);
                float majLine = 1.0 - max(1.0 - smoothstep(0.45, 0.498, df.x), 1.0 - smoothstep(0.45, 0.498, df.y));
                col += float3(0.0, 0.65, 0.85) * (1.0 - majLine) * (0.055 + rippleGlow * 0.55);
                col += float3(0.25, 0.95, 1.0) * rippleGlow * 0.28;
            }

            // Calm, sleek radial perspective rays (matching Screenshot #1!)
            float2 d = uv - float2(0.50, 0.48);
            if (abs(d.y) > 0.08) {
                float rayIdx = atan2(d.x, abs(d.y)) * 5.2;
                float ray = smoothstep(0.018, 0.002, abs(frac(rayIdx) - 0.5));
                float fade = smoothstep(0.08, 0.25, abs(d.y)) * smoothstep(0.56, 0.14, abs(d.x));
                float isWarm = step(0.5, frac(floor(rayIdx + 0.5) * 0.5));
                float3 rCol = lerp(float3(0.0, 0.78, 0.72), float3(0.95, 0.36, 0.14), isWarm);
                col += rCol * ray * (0.12 + 0.11 * fade);
            }

            // Crisp razor-sharp glowing black-hole portal rings (zero cube clutter!)
            if (uPortalMeta.x >= 1.0) {
                float ringA = drawPortalRing(uv, uPortal0.xy, uPortalMeta.y, uResTime.z, float3(0, 1, 1));
                float ringB = drawPortalRing(uv, uPortal0.zw, uPortalMeta.y, -uResTime.z, float3(0, 1, 1));
                col += float3(0.05, 0.96, 1.0) * (ringA + ringB);
            }
            if (uPortalMeta.x >= 2.0) {
                float ringC = drawPortalRing(uv, uPortal1.xy, uPortalMeta.y, uResTime.z, float3(1, 0, 1));
                float ringD = drawPortalRing(uv, uPortal1.zw, uPortalMeta.y, -uResTime.z, float3(1, 0, 1));
                col += float3(1.0, 0.18, 0.86) * (ringC + ringD);
            }

            // Soft low-profile coral-magenta bottom horizon glow
            float fog = pow(saturate((uv.y - 0.91) / 0.09), 2.2);
            col += lerp(float3(0.95, 0.26, 0.20), float3(1.0, 0.18, 0.48), fog) * fog * 0.52;

            // Thin crisp cyan arena border
            float edge = min(min(abs(uv.x - 0.03), abs(uv.x - 0.97)), min(abs(uv.y - 0.06), abs(uv.y - 0.94)));
            if (auv.x >= -0.004 && auv.x <= 1.004 && auv.y >= -0.004 && auv.y <= 1.004)
                col += float3(0.0, 0.90, 1.0) * smoothstep(0.0022, 0.0005, edge) * 0.82;

            return float4(col, 1.0);
        }
        """;

    public const string TrailPS = """
        Texture2D uPrev : register(t0);
        Texture2D uCurr : register(t1);
        SamplerState uSamp : register(s0);
        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            float3 p = uPrev.Sample(uSamp, uv).rgb * 0.52;
            float3 c = uCurr.Sample(uSamp, uv).rgb * 0.28;
            return float4(p + c, 1.0);
        }
        """;

    public const string BloomBrightPS = """
        Texture2D uTex : register(t0);
        SamplerState uSamp : register(s0);
        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            float3 c = uTex.Sample(uSamp, uv).rgb;
            float m = smoothstep(0.58, 1.30, dot(c, float3(0.299, 0.587, 0.114)));
            return float4(c * m * 0.68, 1.0);
        }
        """;

    public const string BloomBlurPS = """
        Texture2D uTex : register(t0);
        SamplerState uSamp : register(s0);
        cbuffer BlurCB : register(b0) { float4 uDir; };
        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            float w[5] = { 0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216 };
            float3 res = uTex.Sample(uSamp, uv).rgb * w[0];
            [unroll] for (int i = 1; i < 5; i++) {
                float2 off = uDir.xy * (i * 1.55);
                res += uTex.Sample(uSamp, uv + off).rgb * w[i];
                res += uTex.Sample(uSamp, uv - off).rgb * w[i];
            }
            return float4(res, 1.0);
        }
        """;

    public const string CompositePS = """
        Texture2D uScene   : register(t0);
        Texture2D uTrail   : register(t1);
        Texture2D uBloomH  : register(t2);
        Texture2D uBloomQ  : register(t3);
        SamplerState uSamp : register(s0);
        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            float3 s  = uScene.Sample(uSamp, uv).rgb;
            float3 tr = uTrail.Sample(uSamp, uv).rgb;
            float3 b1 = uBloomH.Sample(uSamp, uv).rgb;
            float3 b2 = uBloomQ.Sample(uSamp, uv).rgb;
            return float4(saturate(s * 0.94 + tr * 0.14 + b1 * 0.22 + b2 * 0.20), 1.0);
        }
        """;
}
