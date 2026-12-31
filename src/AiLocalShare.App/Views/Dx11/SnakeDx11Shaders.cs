namespace AiLocalShare.App.Views.Dx11;

/// <summary>
/// HLSL Shader Model 5.0 sources tuned to match the crisp velvet-black neon aesthetic
/// of SnakeNeonCanvas (deep #030510 space, thin radial perspective rays, faint 5-cell grid,
/// tiny sparse pinpoint stardust, subtle bottom coral-pink horizon glow, crisp white-rimmed
/// pastel-bright 3D cubes, glowing dual-layer wireframe treasures, and silky quarter-res Bloom).
/// </summary>
internal static class SnakeDx11Shaders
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

    public const string BackgroundPS = """
        cbuffer Params : register(b0) {
            float4 uResTime;   // xy = width, height; z = time; w = shake
            float4 uArenaInfo; // x = cols, y = rows, z = aspect, w = unused
        };

        float hash21(float2 p) {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }

        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            // Deep velvet cyber-black matching WPF Screenshot #1!
            float3 col = float3(0.012, 0.018, 0.048);

            // 1. Subtle faint 5-cell reference grid inside arena
            float2 arenaMin = float2(0.03, 0.06);
            float2 arenaMax = float2(0.97, 0.94);
            float2 auv = (uv - arenaMin) / (arenaMax - arenaMin);
            if (auv.x >= 0.0 && auv.x <= 1.0 && auv.y >= 0.0 && auv.y <= 1.0) {
                float2 maj = auv * float2(uArenaInfo.x / 5.0, uArenaInfo.y / 5.0);
                float2 df = abs(frac(maj) - 0.5);
                float gx = 1.0 - smoothstep(0.45, 0.498, df.x);
                float gy = 1.0 - smoothstep(0.45, 0.498, df.y);
                float majLine = max(gx, gy);
                col += float3(0.0, 0.65, 0.85) * (1.0 - majLine) * 0.065;
            }

            // 2. Razor-thin perspective converging rays (alternating subtle teal & warm orange!)
            float2 vc = float2(0.50, 0.48);
            float2 d = uv - vc;
            if (abs(d.y) > 0.065) {
                float ang = atan2(d.x, abs(d.y));
                float rayIdx = ang * 11.5;
                float rayDist = abs(frac(rayIdx) - 0.5);
                float ray = smoothstep(0.022, 0.002, rayDist);
                float fade = smoothstep(0.065, 0.22, abs(d.y)) * smoothstep(0.58, 0.14, abs(d.x));
                float isWarm = step(0.5, frac(floor(rayIdx + 0.5) * 0.5));
                float3 rCol = lerp(float3(0.0, 0.78, 0.72), float3(0.95, 0.36, 0.14), isWarm);
                col += rCol * ray * (0.20 + 0.16 * fade);

                // Very thin depth horizontal rings
                float depthRing = 0.065 / abs(d.y);
                float hDist = abs(frac(depthRing * 1.4) - 0.5);
                float hLine = smoothstep(0.020, 0.002, hDist) * smoothstep(0.08, 0.38, abs(d.y));
                col += rCol * hLine * 0.10;
            }

            // 3. Tiny, sparse, delicate pinpoint stardust (NOT fat polka dots!)
            float2 starUv = uv * float2(185.0, 104.0);
            float2 cell = floor(starUv);
            float2 f = frac(starUv) - 0.5;
            float rnd = hash21(cell);
            if (rnd > 0.925) {
                float twinkle = 0.55 + 0.45 * sin(uResTime.z * 2.1 + rnd * 62.0);
                float dist = length(f);
                float star = smoothstep(0.18, 0.015, dist) * twinkle;
                float3 sCol = uv.x < 0.50
                    ? lerp(float3(0.0, 0.85, 1.0), float3(0.35, 0.60, 1.0), frac(rnd * 13.7))
                    : lerp(float3(1.0, 0.40, 0.25), float3(1.0, 0.28, 0.72), frac(rnd * 19.3));
                col += sCol * star * 0.78;
            }

            // 4. Soft low-profile coral-magenta bottom horizon glow matching Screenshot #1
            float fog = pow(saturate((uv.y - 0.90) / 0.10), 2.1);
            col += lerp(float3(0.95, 0.26, 0.20), float3(1.0, 0.18, 0.48), fog) * fog * 0.65;

            return float4(col, 1.0);
        }
        """;

    public const string CubeVS = """
        cbuffer Params : register(b0) {
            float4 uResTime;   // xy = width, height; z = time; w = shake
            float4 uArenaInfo; // x = cols, y = rows, z = aspect, w = unused
        };

        struct VSIn {
            float3 lPos   : POSITION;
            float3 lNorm  : NORMAL;
            float4 iPosSc : INST_POS_SCALE; // xyz = world pos, w = scale
            float4 iRot   : INST_ROT;       // xyz = Euler angles, w = emissive boost
            float4 iCol   : INST_COLOR;     // rgba
        };

        struct VSOut {
            float4 pos   : SV_POSITION;
            float3 norm  : TEXCOORD0;
            float3 local : TEXCOORD1;
            float4 col   : COLOR0;
            float  glow  : TEXCOORD2;
        };

        float3 rotXYZ(float3 p, float3 a) {
            float cx = cos(a.x), sx = sin(a.x);
            float cy = cos(a.y), sy = sin(a.y);
            float cz = cos(a.z), sz = sin(a.z);
            float3 p1 = float3(p.x, p.y * cx - p.z * sx, p.y * sx + p.z * cx);
            float3 p2 = float3(p1.x * cy + p1.z * sy, p1.y, -p1.x * sy + p1.z * cy);
            return float3(p2.x * cz - p2.y * sz, p2.x * sz + p2.y * cz, p2.z);
        }

        VSOut main(VSIn v) {
            VSOut o;
            float3 rp = rotXYZ(v.lPos * v.iPosSc.w, v.iRot.xyz);
            float3 rn = normalize(rotXYZ(v.lNorm, v.iRot.xyz));
            float3 wp = rp + v.iPosSc.xyz;
            float persp = 1.0 / (1.0 + wp.z * 0.25);
            o.pos = float4(wp.x / uArenaInfo.z * persp, wp.y * persp, saturate(0.5 + wp.z * 0.08), 1.0);
            o.norm = rn;
            o.local = v.lPos;
            o.col = v.iCol;
            o.glow = v.iRot.w;
            return o;
        }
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
            float3 viewDir = float3(0, 0, -1);
            float3 h = normalize(lightDir + viewDir);
            float spec = pow(saturate(dot(n, h)), 34.0);

            // Crisp razor-thin white glass edge border matching WPF Screenshot #1!
            float ax = abs(i.local.x), ay = abs(i.local.y), az = abs(i.local.z);
            float hi = max(ax, max(ay, az));
            float lo = min(ax, min(ay, az));
            float mid = ax + ay + az - hi - lo;
            float edgeLine = smoothstep(0.86, 0.99, mid);

            // Subtle inner glass pane highlight
            float innerPane = smoothstep(0.62, 0.68, mid) * (1.0 - smoothstep(0.68, 0.74, mid));

            float3 base = i.col.rgb * diff * (0.96 + i.glow * 0.22);
            base += lerp(i.col.rgb, float3(1, 1, 1), 0.75) * (edgeLine * 0.72 + innerPane * 0.14) + float3(1, 1, 1) * (spec * 0.28);
            return float4(base, i.col.a);
        }
        """;

    public const string WirePS = """
        struct VSOut {
            float4 pos   : SV_POSITION;
            float3 norm  : TEXCOORD0;
            float3 local : TEXCOORD1;
            float4 col   : COLOR0;
            float  glow  : TEXCOORD2;
        };
        float4 main(VSOut i) : SV_TARGET {
            return float4(i.col.rgb * (1.10 + i.glow * 0.35), i.col.a);
        }
        """;

    public const string BloomBrightPS = """
        Texture2D uTex : register(t0);
        SamplerState uSamp : register(s0);
        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            float3 c = uTex.Sample(uSamp, uv).rgb;
            float lum = dot(c, float3(0.299, 0.587, 0.114));
            float m = smoothstep(0.68, 1.35, lum);
            return float4(c * m * 0.65, 1.0);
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
                float2 off = uDir.xy * (i * 1.45);
                res += uTex.Sample(uSamp, uv + off).rgb * w[i];
                res += uTex.Sample(uSamp, uv - off).rgb * w[i];
            }
            return float4(res, 1.0);
        }
        """;

    public const string BloomCompositePS = """
        Texture2D uScene : register(t0);
        Texture2D uBloom : register(t1);
        SamplerState uSamp : register(s0);
        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            float3 s = uScene.Sample(uSamp, uv).rgb;
            float3 b = uBloom.Sample(uSamp, uv).rgb;
            // True jet velvet black stays crisp; gentle silky glow on bright rims & treasures!
            return float4(saturate(s + b * 0.48), 1.0);
        }
        """;
}
