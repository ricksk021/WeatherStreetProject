// 风格化穹顶天空（计划书 §5.2.7 / Phase 2 的 2.1）
//
// 不追求物理大气散射，而是做"城市光污染下的夜空"：
//   1. 地平线到天顶的两段渐变（地平线暖、天顶冷）
//   2. 地平线辉光：城市灯光被雾散射后在地平线堆积，指数衰减
//   3. 地面以下压暗：平面反射的镜像相机会看到"天空下半部分"，不压暗会露馅
//   4. 极稀薄的星点：强度很低，只为打破纯色，避免"写实"
//   5. 霾：整体压向地平线色，让天空永远不"干净"（符合 §4.7）
//
// 所有颜色由 WeatherController 每帧按天气派生量推送，所以 hour/cloud/neon 滑杆
// 会直接改变天空 —— 这是"参数化天气"在天空上的延伸。

Shader "WeatherStreet/StylizedSky"
{
    Properties
    {
        _ZenithColor ("天顶颜色", Color) = (0.02, 0.025, 0.045, 1)
        _HorizonColor ("地平线颜色", Color) = (0.10, 0.08, 0.12, 1)
        _GroundColor ("地平线以下颜色", Color) = (0.01, 0.01, 0.015, 1)
        _GlowColor ("光污染辉光颜色", Color) = (0.95, 0.35, 0.55, 1)
        _GlowIntensity ("辉光强度", Range(0, 4)) = 0.8
        _Haze ("霾厚度", Range(0, 1)) = 0.5
        _Exposure ("曝光", Range(0, 4)) = 1
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Background"
            "RenderType" = "Background"
            "PreviewType" = "Skybox"
        }

        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _ZenithColor;
                float4 _HorizonColor;
                float4 _GroundColor;
                float4 _GlowColor;
                float  _GlowIntensity;
                float  _Haze;
                float  _Exposure;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 dirOS      : TEXCOORD0;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.dirOS = IN.positionOS.xyz;   // 天空盒网格：物体空间方向即视线方向
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float3 dir = normalize(IN.dirOS);
                float up = dir.y;

                // 1. 渐变：地平线 -> 天顶
                float t = pow(saturate(up), 0.35);
                float3 col = lerp(_HorizonColor.rgb, _ZenithColor.rgb, t);

                // 2. 地平线光污染辉光：两层指数 —— 近地平线很亮、向上缓慢衰减。
                //    只留一层的话，地平线被高楼挡住后辉光就完全看不见了。
                float nearGlow = exp(-abs(up) * 3.2);
                float broadGlow = 0.18 * exp(-abs(up) * 1.2);
                col += _GlowColor.rgb * (nearGlow + broadGlow) * _GlowIntensity;

                // 3. 地平线以下压暗（平面反射会看到这一半）
                col = lerp(_GroundColor.rgb, col, smoothstep(-0.08, 0.02, up));

                // 5. 霾：整体向地平线色收，天空永远带一点脏
                col = lerp(col, _HorizonColor.rgb, _Haze * 0.35 * (1.0 - saturate(up)));

                return half4(col * _Exposure, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
