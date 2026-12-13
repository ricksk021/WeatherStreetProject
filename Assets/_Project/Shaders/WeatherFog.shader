// 全屏体积雾：深度重建 -> 指数高度雾解析积分 -> 前向散射 -> 预乘 alpha 合成
//
// 算法概要（答辩时这页要能手推）：
//   1. 从 _CameraDepthTexture 取深度，用逆视投影矩阵重建像素的世界坐标 p，
//      得到相机到该像素的视线方向 d 和距离 L。
//   2. 设雾密度随高度指数衰减： rho(y) = rho0 * exp(-b * y)
//      沿视线做积分  tau = ∫0^L rho(y(s)) ds
//      令 y1-y0 = Δy，可解析求得：
//        tau = rho0 * exp(-b*y0) * L * (1 - exp(-b*Δy)) / (b*Δy)   (Δy != 0)
//        tau = rho0 * exp(-b*y0) * L                                (Δy == 0)
//      于是透射率 T = exp(-tau)，雾的贡献就是 1 - T。这就是 Beer-Lambert 定律。
//   3. 前向散射：视线越接近太阳方向，雾越亮（雾中的丁达尔效应），
//      用 pow(cos, 8) 做一个廉价的相函数近似，比真实 HG 相函数好调参。
//   4. 输出预乘颜色，Blend One OneMinusSrcAlpha 直接叠在原图上，不需要中间 RT。

Shader "WeatherStreet/WeatherFog"
{
    Properties
    {
        _FogNoiseScale ("噪声频率", Float) = 0.02
        _FogNoiseStrength ("噪声强度", Range(0, 1)) = 0.55
        _FogScatterPower ("散射锐度", Range(1, 64)) = 8
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Overlay"
        }

        ZWrite Off
        ZTest Always
        Cull Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            Name "WeatherFog"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            // ---- 由 C# 每帧设置（相机相关）----
            float4x4 _Fog_InvViewProj;
            float4   _Fog_CameraPosition;
            float    _Fog_FlipDepthY;
            float    _Fog_FarPlane;
            float    _Fog_SkyFogScale;

            // ---- 由 WeatherController 设置的天气全局量 ----
            float    _WeatherFogDensity;    // 1/m
            float    _WeatherFogFalloff;    // 1/m
            float    _WeatherFogInscatter;  // 0..1
            float    _WeatherFogStrength;   // 0..1（消融开关）
            float4   _WeatherFogColor;
            float4   _WeatherSunColor;
            float4   _WeatherSunDir;
            float    _WeatherWind;
            float    _WeatherFlash;
            float    _WeatherVapor;     // 贴地水汽在地面处的密度（1/m）
            static const float kVaporHeight = 0.5;   // 尺度高度（§4.7：离地 0.5 m 以内那层）

            float _FogNoiseScale;
            float _FogNoiseStrength;
            float _FogScatterPower;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                // uv 直接映射到裁剪空间；UNITY_UV_STARTS_AT_TOP 保证四边
                // 在 D3D / OpenGL 下都正好铺满屏幕（否则会上下翻转）
                float2 uv = IN.uv;
                float4 cs = float4(uv * 2.0 - 1.0, UNITY_NEAR_CLIP_VALUE, 1.0);
                #if UNITY_UV_STARTS_AT_TOP
                    cs.y = -cs.y;
                #endif
                OUT.positionCS = cs;
                OUT.uv = uv;
                return OUT;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1.0, 0.0));
                float c = Hash21(i + float2(0.0, 1.0));
                float d = Hash21(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            float Fbm(float2 p)
            {
                float sum = 0.0;
                float amp = 0.5;
                [unroll]
                for (int i = 0; i < 3; i++)
                {
                    sum += amp * ValueNoise(p);
                    p *= 2.03;
                    amp *= 0.5;
                }
                return sum;
            }

            float3 WorldPositionFromDepth(float2 uv, float deviceDepth)
            {
                float2 ndc = uv * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                    ndc.y = -ndc.y;
                #endif
                float4 clip = float4(ndc, deviceDepth, 1.0);
                float4 world = mul(_Fog_InvViewProj, clip);
                return world.xyz / world.w;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float2 uv = IN.uv;

                // 不同图形 API 的深度纹理可能上下相反：给一个开关，出问题时勾一下即可
                if (_Fog_FlipDepthY > 0.5) uv.y = 1.0 - uv.y;

                float rawDepth = SampleSceneDepth(uv);

                float3 worldPos = WorldPositionFromDepth(uv, rawDepth);
                float3 cameraPos = _Fog_CameraPosition.xyz;
                float3 toPixel = worldPos - cameraPos;
                float dist = length(toPixel);
                float3 dir = toPixel / max(dist, 1e-4);

                // 天空：真实雾会把天空整个吃掉，这里只让它累积一小段距离
                float isSky = step(_Fog_FarPlane * 0.999, dist);
                float effectiveDist = lerp(dist, _Fog_FarPlane * _Fog_SkyFogScale, isSky);

                // ---------------- 雾密度（含噪声团块与消融强度）----------------
                float2 noiseUV = (cameraPos.xz + dir.xz * effectiveDist * 0.5) * _FogNoiseScale
                                 + _Time.y * _WeatherWind * 0.03;
                float noise = lerp(1.0, 0.35 + 1.3 * Fbm(noiseUV), _FogNoiseStrength);

                float density0 = _WeatherFogDensity * _WeatherFogStrength * noise;

                // ---------------- Beer-Lambert 解析积分 ----------------
                float b = max(_WeatherFogFalloff, 1e-4);
                float y0 = cameraPos.y;
                float y1 = cameraPos.y + dir.y * effectiveDist;
                float dy = y1 - y0;

                float rhoAtCamera = density0 * exp(-b * y0);
                float tau;
                if (abs(dy) < 0.01)
                    tau = rhoAtCamera * effectiveDist;
                else
                    tau = rhoAtCamera * (1.0 - exp(-b * dy)) * effectiveDist / (b * dy);

                tau = max(tau, 0.0);

                // ---------------- 贴地水汽（§4.7：雨后离地 0.5 m 内一层极薄的雾）----------------
                // 和上面完全同一个 Beer-Lambert 解析积分，只是把尺度高度换成 kVaporHeight，
                // 并且密度以地面 y=0 为基准。噪声用更细的频率（薄层里的团块更碎）。
                float bv = 1.0 / max(kVaporHeight, 0.05);
                float2 vaporUV = noiseUV * 3.7 + 11.0;
                float vaporNoise = lerp(1.0, 0.45 + 1.1 * Fbm(vaporUV), _FogNoiseStrength);
                float vaporBase = _WeatherVapor * _WeatherFogStrength * vaporNoise;
                float rhoVapor = vaporBase * exp(-bv * max(y0, 0.0));
                float tauVapor;
                if (abs(dy) < 0.01)
                    tauVapor = rhoVapor * effectiveDist;
                else
                    tauVapor = rhoVapor * (1.0 - exp(-bv * dy)) * effectiveDist / (bv * dy);
                tauVapor = max(tauVapor, 0.0);

                float transmittance = exp(-(tau + tauVapor));
                float alpha = saturate(1.0 - transmittance);

                // ---------------- 散射：视线越靠近太阳越亮 ----------------
                float cosTheta = saturate(dot(dir, normalize(_WeatherSunDir.xyz)));
                float scatter = pow(cosTheta, _FogScatterPower) * _WeatherFogInscatter;

                float3 fogLit = _WeatherFogColor.rgb * (1.0 + 2.5 * scatter)
                              + _WeatherSunColor.rgb * (0.65 * scatter)
                              + float3(0.9, 0.93, 1.0) * (_WeatherFlash * 0.6); // 闪电照亮雾体

                // 水汽层更亮一点（离镜头近、被地面反射的霓虹照亮得更足）
                float3 vaporLit = fogLit * 1.25;

                // 两种介质按各自的消光量加权：谁贡献的 alpha 多，颜色就更偏谁
                float tauAll = max(tau + tauVapor, 1e-4);
                float3 inColor = (fogLit * tau + vaporLit * tauVapor) / tauAll;

                // 预乘 alpha（配合 Blend One OneMinusSrcAlpha）
                return half4(inColor * alpha, alpha);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
