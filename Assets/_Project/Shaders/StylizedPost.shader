// 风格化后处理（计划书 2.3 + 2.4）：3D LUT 调色 + 色差 + 颗粒 + 暗角，一条 uber pass 做完。
//
// 位置：挂在 AfterRenderingPostProcessing(600)。
//   为什么是 600 而不是跟 Bloom 一样 550：
//     URP 的内置后处理（ACES 色调映射、Volume 调色）也在 550，而 URP 先跑自定义 Feature 的
//     AddRenderPasses 再入队内置 pass，队列又是稳定排序 —— 所以在 550 我们会跑在色调映射**之前**（HDR）。
//     3D LUT 是按"显示空间 0~1"设计的，必须在色调映射**之后**（LDR）采样，所以放 600。
//   另外 URP 在 UniversalRenderer.cs 里有一句 hasPassesAfterPostProcessing 判断：只要检测到
//   600 事件有 pass，它就不会提前 resolve 到屏幕，把颜色留在相机颜色附件里给我们改，
//   最后由 1001 的 FinalBlitPass 收尾 —— 600 正是官方留的扩展点。
//
// 顺序（很重要）：色差 -> 色调映射 -> LUT -> 暗角 -> 颗粒
//   色差要作用在"采样相机颜色"这一步，所以最先；
//   色调映射必须在 LUT 之前：LUT 是按显示空间 0~1 设计的，喂给它 HDR 值没有意义；
//   暗角是乘性压暗，放在调色之后才对（否则会被 LUT 的对比/抬暗部重新拉回来）；
//   颗粒必须最后加，否则会被对比和暗角吃掉。
//
// 为什么自己带一个色调映射：
//   现场发现这个工程的 Volume 是空的（sharedProfile = 0，profile 资产 components = []），
//   所以 URP 的 ACES 从来没有生效过，高光是直接裁掉的。
//   _Tonemap 做成 0~1：0 = 直通（保持现有观感），1 = 完整 ACES（计划书 §4.8 要求的曲线）。
Shader "WeatherStreet/StylizedPost"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        ZWrite Off
        ZTest Always
        Cull Off
        Blend Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_MainTex);
        SAMPLER(sampler_MainTex);
        TEXTURE3D(_LutTex);
        SAMPLER(sampler_LutTex);

        float4 _PostTexelSize;   // xy = 1/w,1/h   zw = w,h
        float  _Tonemap;         // 0 = 直通，1 = ACES
        float  _LutBlend;
        float  _LutSize;
        float  _Chroma;
        float  _Grain;
        float  _Vignette;
        float  _VignetteStart;

        struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
        struct Varyings   { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

        Varyings vert(Attributes IN)
        {
            Varyings OUT;
            float2 uv = IN.uv;
            float4 cs = float4(uv * 2.0 - 1.0, UNITY_NEAR_CLIP_VALUE, 1.0);
            #if UNITY_UV_STARTS_AT_TOP
                cs.y = -cs.y;
            #endif
            OUT.positionCS = cs;
            OUT.uv = uv;
            return OUT;
        }

        // 便宜的哈希（不用 sin，避免不同驱动上的精度差异导致的条纹）
        float Hash21(float2 p)
        {
            p = frac(p * float2(443.8975, 397.2973));
            p += dot(p, p.yx + 19.19);
            return frac((p.x + p.y) * p.x);
        }

        // Narkowicz 的 ACES 拟合（业界通用的一行版），输入线性、输出显示线性，
        // 之后由 URP 的 final blit 做 sRGB 编码。
        half3 ACESFilm(half3 x)
        {
            const float a = 2.51, b = 0.03, c = 2.43, d = 0.59, e = 0.14;
            return saturate((x * (a * x + b)) / (x * (c * x + d) + e));
        }
        ENDHLSL

        // ---------------------------------------------------------------
        // Pass 0：纯拷贝。用于把相机颜色先拷到临时 RT ——
        // 同一次 draw 不能既采样又写同一张 RT。
        // ---------------------------------------------------------------
        Pass
        {
            Name "Copy"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half4 frag(Varyings IN) : SV_Target
            {
                return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv);
            }
            ENDHLSL
        }

        // ---------------------------------------------------------------
        // Pass 1：色差 -> LUT -> 暗角 -> 颗粒
        // ---------------------------------------------------------------
        Pass
        {
            Name "Post"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half4 frag(Varyings IN) : SV_Target
            {
                float2 uv = IN.uv;
                float2 centered = uv - 0.5;

                // ---- 1) 色差：以屏幕中心为原点做径向偏移，只有边缘明显（§4.8：仅边缘、强度 ≤0.3）----
                half3 col;
                if (_Chroma > 1e-4)
                {
                    float2 offset = centered * _Chroma * 10.0 * _PostTexelSize.xy;
                    col.r = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + offset).r;
                    col.g = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).g;
                    col.b = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv - offset).b;
                }
                else
                {
                    col = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).rgb;
                }

                // ---- 2) 色调映射（可选）----
                if (_Tonemap > 1e-4)
                {
                    half3 tone = ACESFilm(max(col, 0.0));
                    col = lerp(col, tone, saturate(_Tonemap));
                }

                // ---- 3) 3D LUT ----
                if (_LutBlend > 1e-4)
                {
                    // 半格收缩：把 [0,1] 映射到第一格/最后一格的中心，
                    // 否则 0 和 1 会被硬件插值到表外的相邻格（边缘出现一层怪色）。
                    float3 lutUV = saturate(col) * ((_LutSize - 1.0) / _LutSize) + (0.5 / _LutSize);
                    half3 graded = SAMPLE_TEXTURE3D(_LutTex, sampler_LutTex, lutUV).rgb;
                    col = lerp(col, graded, saturate(_LutBlend));
                }

                // ---- 4) 暗角：径向平滑压暗，start 之外才开始压 ----
                if (_Vignette > 1e-4)
                {
                    float r = min(length(centered) * 1.41421356, 1.0);   // 归一化到"角落 = 1"
                    float t = saturate((r - _VignetteStart) / max(1.0 - _VignetteStart, 1e-3));
                    half darken = 1.0 - smoothstep(0.0, 1.0, t);
                    col *= lerp(1.0, darken, saturate(_Vignette));
                }

                // ---- 5) 颗粒：按屏幕像素取哈希，24 Hz 换一次（像胶片，不是每帧满屏噪点）----
                if (_Grain > 1e-4)
                {
                    float2 px = floor(uv * _PostTexelSize.zw);
                    float seed = floor(_Time.y * 24.0);
                    float n = Hash21(px + seed * 17.0);
                    col += (n - 0.5) * _Grain;
                }

                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
