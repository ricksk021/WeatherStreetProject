// 路灯光晕（计划书 §4.2 V2"人工光源可见"）：一个始终朝向相机、屏幕上保持最小尺寸的加色面片。
//
// 它解决的是"远处路灯忽明忽暗"（子像素闪烁），而不是把灯做亮：
//   远处路灯在屏幕上只占 1~2 个像素，相机一动，它落在哪个像素上就变，
//   Bloom 的 Prefilter 采到的亮度就跟着跳。这是采样问题，不是 Bloom 参数问题，
//   所以 4-tap 预滤波、SMAA 都压不住（都试过了）。
//   做法见 Scripts/Rendering/LampGlow.cs 与 StylizedBloom.shader 的 16-tap 预滤波：
//   让"光源"在屏幕上至少占 6 个像素，覆盖率随相机移动变成连续变化，跳变就消失。
//
// 加色混合（Blend One One）：不需要排序，也不会把背后的像素擦掉。
// ZTest LEqual：被建筑挡住就老实不画，不能穿过楼板发光。
// Cull Off：面片朝向相机时正反两面都可能是正面，省得纠结。
Shader "WeatherStreet/LampGlow"
{
    Properties
    {
        [HDR] _Color ("光晕颜色（HDR）", Color) = (1, 0.80, 0.55, 1)
        _Intensity ("强度", Float) = 1.2
        _Fade ("近距淡出（运行时由 LampGlow 写入）", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Blend One One
        ZWrite Off
        ZTest LEqual
        Cull Off

        Pass
        {
            Name "LampGlow"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings   { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            float4 _Color;
            float  _Intensity;
            float  _Fade;

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                // 径向软衰减：中心 1 → 边缘 0，再平方一次让边缘更柔（没有硬边，也就不吃 AA）
                float2 p = IN.uv * 2.0 - 1.0;
                half a = saturate(1.0 - dot(p, p));
                a *= a;

                half3 c = _Color.rgb * _Intensity * a * saturate(_Fade);
                return half4(c, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
