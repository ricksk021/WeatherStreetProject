// 全息广告（计划书 2.6 / §5.2.2 S3 / §5.2.7）
//
// 为什么用 ZWrite On + AlphaClip 做"伪透明"，而不是常规半透明（Blend SrcAlpha OneMinusSrcAlpha）：
//   街上有雨粒子、霓虹、湿地面反射，透明物体一多就会撞排序问题（§5.2.7 的"透明排序"代价）。
//   全息广告按计划书只放 1~2 个，用 AlphaTest + 写深度就没有排序问题，
//   代价是边缘有一点点硬 —— 对"扫描线 + 故障抖动"的全息反而更像设备。
//
// 视觉构成（全部在 shader 里用 _Time 驱动，不需要脚本）：
//   竖向无缝滚动 + 逐行块状故障抖动 + 扫描线 + 青/洋红双色带 + 边缘渐隐 + 轻微呼吸闪
//   画面里那些"字"来自程序化假广告贴图（ProceduralAdTexture），不依赖任何字体文件。
Shader "WeatherStreet/HoloSign"
{
    Properties
    {
        _MainTex ("假广告图案", 2D) = "white" {}
        _ColorA ("主色（青）", Color) = (0.10, 0.85, 1.00, 1)
        _ColorB ("副色（洋红）", Color) = (1.00, 0.18, 0.62, 1)
        _Intensity ("强度（HDR，>1 会进 Bloom）", Float) = 2.6
        _ScrollSpeed ("竖向滚动速度", Float) = 0.055
        _Glitch ("故障强度", Range(0, 1)) = 0.35
        _ScanlineDensity ("扫描线密度", Float) = 110
        _AlphaClip ("透明裁剪阈值", Range(0, 1)) = 0.30
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "TransparentCutout"
            "Queue" = "AlphaTest"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        ZWrite On
        Cull Off
        Blend Off

        Pass
        {
            Name "HoloSign"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _ColorA;
                float4 _ColorB;
                float  _Intensity;
                float  _ScrollSpeed;
                float  _Glitch;
                float  _ScanlineDensity;
                float  _AlphaClip;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings   { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            float Hash11(float n)
            {
                return frac(sin(n * 127.1) * 43758.5453);
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = TRANSFORM_TEX(IN.uv, _MainTex);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float t = _Time.y;
                float2 uv = IN.uv;

                // 1) 竖向无缝滚动（贴图是 Repeat，frac 保证不越界）
                uv.y = frac(uv.y + t * _ScrollSpeed);

                // 2) 逐行块状故障：每 1/48 屏高为一行，随机横移一点点
                float row = floor(uv.y * 48.0);
                float g = Hash11(row + floor(t * 8.0) * 13.7);
                uv.x = frac(uv.x + (g - 0.5) * _Glitch * 0.05 * step(0.72, g));

                // 3) 采样假广告图案
                half3 ad = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).rgb;
                half lum = max(ad.r, max(ad.g, ad.b));

                // 4) 双色带：按图案红色分量在青/洋红之间过渡
                half3 col = lerp(_ColorA.rgb, _ColorB.rgb, saturate(ad.r * 1.6 + 0.15)) * ad * _Intensity;

                // 5) 扫描线（和时间一起走，形成"刷新"感）
                half scan = 0.55 + 0.45 * sin(uv.y * _ScanlineDensity - t * 18.0);
                col *= scan;

                // 6) 边缘渐隐 + 轻微呼吸闪
                half border = smoothstep(0.0, 0.05, IN.uv.x) * smoothstep(1.0, 0.95, IN.uv.x)
                            * smoothstep(0.0, 0.04, IN.uv.y) * smoothstep(1.0, 0.96, IN.uv.y);
                half breathe = 0.88 + 0.12 * sin(t * 11.0 + row * 0.3);

                half alpha = border * (0.45 + 0.55 * lum) * breathe;
                clip(alpha - _AlphaClip);

                return half4(col * border * breathe, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
