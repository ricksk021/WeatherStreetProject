// 招牌广告面板（计划书 2.5）：把纯色自发光招牌升级成"程序化假广告面板"。
//
// 设计取舍：
//   不改 NeonSign.shader（它负责霓虹灯管，已经调好观感），而是新加一个**不发光管、只发光面**的
//   unlit 面板着色器：贴图 * 颜色 * 强度，直接输出 HDR（>1 会进 Bloom）。
//   面板是实体（ZWrite On / Queue Geometry），不参与半透明排序。
//
// 贴图由 ProceduralSignTexture 生成（伪汉字笔画 + 边框 + 竖条纹），不依赖任何字体，
// 所以仓库里没有任何字体文件、也没有授权风险。
Shader "WeatherStreet/SignPanel"
{
    Properties
    {
        _MainTex ("广告面板", 2D) = "white" {}
        _BaseColor ("染色", Color) = (1, 1, 1, 1)
        _Intensity ("强度（HDR，§4.5 建议 1~8）", Float) = 2.2
        _Flicker ("闪烁强度", Range(0, 0.4)) = 0.08
        _Seed ("闪烁种子", Float) = 0.5
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        ZWrite On
        Cull Back

        Pass
        {
            Name "SignPanel"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _BaseColor;
                float  _Intensity;
                float  _Flicker;
                float  _Seed;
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
                half3 c = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv).rgb;
                c *= _BaseColor.rgb * _Intensity;

                // 极轻的接触不良闪烁：按 18 Hz 抽样，偶尔压暗一下（像老灯箱）
                float t = floor(_Time.y * 18.0 + _Seed * 97.0);
                float n = frac(sin(t * 12.9898) * 43758.5453);
                c *= 1.0 - _Flicker * step(0.985, n);

                return half4(c, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
