// 霓虹招牌：HDR 自发光 + 闪烁。
// 它本身很简单，真正的效果来自后面 Bloom 的泛光 + 湿地面上的高光 —
// 这也说明"一个 pass 的效果往往由另一个 pass 决定"，是讲管线顺序的好例子。

Shader "WeatherStreet/NeonSign"
{
    Properties
    {
        _BaseColor ("颜色", Color) = (1.0, 0.20, 0.75, 1)
        _Intensity ("亮度（HDR，>1 才会泛光）", Float) = 4.5
        _FlickerAmount ("闪烁强度", Range(0, 1)) = 0.15
        _FlickerSpeed ("闪烁速度", Float) = 11
        _Seed ("随机种子（让每块招牌不同步）", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "Unlit"
            Tags { "LightMode" = "UniversalForward" }

            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float  _Intensity;
                float  _FlickerAmount;
                float  _FlickerSpeed;
                float  _Seed;
            CBUFFER_END

            float _WeatherNeon;

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);

                // 用物体空间的 xz/xy 做 uv，方便以后贴文字贴图
                OUT.uv = IN.positionOS.xy + 0.5;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float t = _Time.y * _FlickerSpeed + _Seed * 37.0;

                // 两个不同频率的正弦相乘，做出"老化灯管"那种不规则闪烁
                float flick = 1.0 - _FlickerAmount * (0.5 + 0.5 * sin(t) * sin(t * 0.37 + 1.7));

                // 白天霓虹基本不亮，夜里才抢眼
                float nightMask = saturate(_WeatherNeon * 1.4);

                float3 color = _BaseColor.rgb * _Intensity * flick * (0.35 + 0.65 * nightMask);
                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
