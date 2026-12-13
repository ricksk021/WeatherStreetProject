// 自写 Bloom（计划书 §5.1 / Phase 2 的 2.2）：13-tap 降采样 + 3×3 tent 升采样金字塔。
//
// 为什么不直接用 URP 的 Bloom：
//   1. URP 的 Bloom 是 Volume 体系里的黑盒，讲不出内部结构；
//   2. 它和我们的风格化需求不完全匹配（我们要更硬的阈值、更"块状"的光晕）。
//
// 四个 Pass：
//   Pass 0  Prefilter  相机颜色 -> 半分辨率，按阈值 + 软膝提取高光
//   Pass 1  Downsample 13-tap 平均，逐级降一半
//   Pass 2  Upsample   3×3 tent 模糊后**加法**叠回上一级（Blend One One）
//   Pass 3  Composite  bloom 链头 × 强度，**加法**叠到相机颜色上
//
// 关键点：整个链在 HDR 空间做（RT 为 DefaultHDR），所以在色调映射之前合成，
// 霓虹和灯管才会自然"晕开"，而不是先被 tonemap 压扁再泛光。

Shader "WeatherStreet/StylizedBloom"
{
    Properties
    {
        _Threshold ("亮度阈值", Float) = 0.9
        _Knee ("软膝宽度", Range(0, 1)) = 0.5
        _Intensity ("合成强度", Float) = 1.1
        _Clamp ("高光上限（防单点烧屏）", Float) = 60
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        ZWrite Off
        ZTest Always
        Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_MainTex);
        SAMPLER(sampler_MainTex);
        TEXTURE2D(_HistoryTex);
        SAMPLER(sampler_HistoryTex);

        float4 _BloomTexelSize;   // xy = 1/w, 1/h
        float  _Threshold;
        float  _Knee;
        float  _Intensity;
        float  _Clamp;
        float  _HistoryWeight;    // 时间累积里"历史帧"的权重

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
        ENDHLSL

        // ---------------------------------------------------------------
        // Pass 0：按阈值 + 软膝提取高光
        // ---------------------------------------------------------------
        Pass
        {
            Name "Prefilter"
            Blend Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half4 frag(Varyings IN) : SV_Target
            {
                // 4-tap 盒式采样（不是单点）：
                // 远处路灯在屏幕上只有一两像素，单点采样会让它的贡献随相机移动跳变 → 闪烁。
                // 先用 2×2 盒平均，等于对亮点做了一次"时间稳定"的预滤波。
                float2 o = _BloomTexelSize.xy * 0.5;
                half3 c = (SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv + float2(-o.x, -o.y)).rgb
                         + SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv + float2( o.x, -o.y)).rgb
                         + SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv + float2(-o.x,  o.y)).rgb
                         + SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv + float2( o.x,  o.y)).rgb) * 0.25;
                c = min(c, _Clamp);

                half brightness = max(c.r, max(c.g, c.b));
                // 软膝：在 [threshold-knee, threshold+knee] 之间平滑过渡，避免硬切边
                half soft = clamp(brightness - _Threshold + _Knee, 0.0, 2.0 * _Knee);
                soft = soft * soft / (4.0 * _Knee + 1e-4);
                half contribution = max(soft, brightness - _Threshold) / max(brightness, 1e-4);

                return half4(c * contribution, 1.0);
            }
            ENDHLSL
        }

        // ---------------------------------------------------------------
        // Pass 1：13-tap 降采样
        // 采样点分布（相对 uv 的 texel 偏移）：
        //        J           K
        //     A  B  C
        //     D  E  F
        //     G  H  I
        //        L           M
        // 权重内部归一化，保证平均值不为暗。
        // ---------------------------------------------------------------
        Pass
        {
            Name "Downsample"
            Blend Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half3 Fetch(float2 uv) { return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).rgb; }

            half4 frag(Varyings IN) : SV_Target
            {
                float2 t = _BloomTexelSize.xy;
                float2 uv = IN.uv;

                half3 A = Fetch(uv + t * float2(-1, -1));
                half3 B = Fetch(uv + t * float2( 0, -1));
                half3 C = Fetch(uv + t * float2( 1, -1));
                half3 D = Fetch(uv + t * float2(-1,  0));
                half3 E = Fetch(uv);
                half3 F = Fetch(uv + t * float2( 1,  0));
                half3 G = Fetch(uv + t * float2(-1,  1));
                half3 H = Fetch(uv + t * float2( 0,  1));
                half3 I = Fetch(uv + t * float2( 1,  1));
                half3 J = Fetch(uv + t * float2(-2, -2));
                half3 K = Fetch(uv + t * float2( 2, -2));
                half3 L = Fetch(uv + t * float2(-2,  2));
                half3 M = Fetch(uv + t * float2( 2,  2));

                // 权重：内圈 4 个 0.125、中线 4 个 0.0625、中心 0.125、外圈 4 个 0.03125
                half3 sum = (A + E + I) * 0.125
                          + (B + D + F + H) * 0.0625
                          + (C + G) * 0.0625
                          + (J + K + L + M) * 0.03125;
                // 权重合计 0.875，归一化回 1
                return half4(sum / 0.875, 1.0);
            }
            ENDHLSL
        }

        // ---------------------------------------------------------------
        // Pass 2：3×3 tent 升采样，加法叠回上一级
        // ---------------------------------------------------------------
        Pass
        {
            Name "Upsample"
            Blend One One

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half3 Fetch(float2 uv) { return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).rgb; }

            half4 frag(Varyings IN) : SV_Target
            {
                float2 t = _BloomTexelSize.xy;
                float2 uv = IN.uv;

                // 1-2-1 tent：中心 4、上下左右 2、四角 1，合计 16
                half3 sum = Fetch(uv) * 4.0;
                sum += (Fetch(uv + t * float2(-1, 0)) + Fetch(uv + t * float2(1, 0))
                      + Fetch(uv + t * float2(0, -1)) + Fetch(uv + t * float2(0, 1))) * 2.0;
                sum += (Fetch(uv + t * float2(-1, -1)) + Fetch(uv + t * float2(1, -1))
                      + Fetch(uv + t * float2(-1, 1))  + Fetch(uv + t * float2(1, 1)));
                return half4(sum / 16.0, 1.0);
            }
            ENDHLSL
        }

        // ---------------------------------------------------------------
        // Pass 3：合成（加法），乘强度
        // ---------------------------------------------------------------
        Pass
        {
            Name "Composite"
            Blend One One

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half4 frag(Varyings IN) : SV_Target
            {
                half3 c = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv).rgb;
                return half4(c * _Intensity, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
