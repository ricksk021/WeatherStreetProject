// 远景城市剪影板（计划书 2.10 / §5.2.6 手段 B）
//
// 定位：150~250 m 处的一层"城市轮廓背板"，把楼群天际线收掉，让远景不是虚空。
// 按 §10 的三条硬要求：**不受光、不写深度、不投影**；另外还要**不参与平面反射**
// （由 SkylineCardSetup 把它放到 Skyline 层、反射相机剔除该层实现）。
//
// 为什么用 alpha 混合而不是 AlphaClip：
//   剪影板本来就是"背景板"，半透明边缘让它和雾自然融合；它只有 1~2 块，不存在排序压力。
//   不写深度（ZWrite Off）+ 队列 Transparent，保证它永远被真正的前景遮住。
Shader "WeatherStreet/SkylineCard"
{
    Properties
    {
        _MainTex ("城市剪影", 2D) = "white" {}
        _Color ("剪影颜色（很暗的冷色）", Color) = (0.02, 0.025, 0.04, 1)
        _Opacity ("不透明度", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
            "PreviewType" = "Plane"
        }

        ZWrite Off
        Cull Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            Name "SkylineCard"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _Color;
                float  _Opacity;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings   { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = TRANSFORM_TEX(IN.uv, _MainTex);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                half a = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv).a;
                return half4(_Color.rgb, a * _Opacity);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
