// 湿地面材质：这个项目最"出片"的一个 shader，也是最能讲的一块。
//
// 核心观察：路面"湿"的视觉本质有三层，按重要性排序是
//   (1) 吸水变暗   —— 孔隙材质吸水后多次散射减弱，反照率下降（Jensen 1999）
//   (2) 粗糙度骤降 —— 水膜填平微观凹凸，高光变成清晰的光斑/拖影
//   (3) 菲涅尔增强 —— 掠射角反射率趋近 1，所以远处路面比近处更亮
//   (4) 积水与水波 —— 低频噪声出的水洼 + 雨滴涟漪法线
// 很多人以为"湿"就是加反射，其实前两条才是关键；这也是我们和"网上调包"的差别。

Shader "WeatherStreet/WetSurface"
{
    Properties
    {
        [Header(Base)]
        _BaseColor ("基础颜色", Color) = (0.10, 0.10, 0.115, 1)
        _SmoothnessDry ("干燥光滑度", Range(0, 1)) = 0.12
        _SmoothnessWet ("湿润光滑度", Range(0, 1)) = 0.93
        _WetDarken ("吸水变暗系数", Range(0.1, 1)) = 0.62
        _SpecularIntensity ("高光强度", Range(0, 6)) = 1.6

        [Header(Textures)]
        _BaseMap ("反照率贴图（triplanar，CC0）", 2D) = "white" {}
        _NormalMap ("法线贴图（triplanar）", 2D) = "bump" {}
        _RoughnessMap ("粗糙度贴图", 2D) = "white" {}
        _Tiling ("贴图尺寸（米 / 一张贴图）", Float) = 4
        _TextureStrength ("贴图强度（0 = 纯程序化；默认 0，跑 ⑥ 才置 1）", Range(0, 1)) = 0
        _TextureTint ("贴图亮度归一（1/贴图均值）", Float) = 2.12

        [Header(Detail)]
        _DetailStrength ("沥青颗粒细节", Range(0, 1)) = 0.22
        _DetailScale ("细节频率", Float) = 6

        [Header(Puddle)]
        _PuddleAmount ("积水强度", Range(0, 1)) = 1
        _PuddleScale ("积水噪声频率", Float) = 0.28
        _PuddleLow ("积水下限", Range(0, 1)) = 0.34
        _PuddleHigh ("积水上限", Range(0, 1)) = 0.72

        [Header(Ripple)]
        _RippleScale ("涟漪密度", Float) = 3.2
        _RippleSpeed ("涟漪速度", Float) = 0.9
        _RippleStrength ("涟漪法线强度", Range(0, 4)) = 0.7
        _RippleFreq ("涟漪波数", Float) = 28

        [Header(Reflection)]
        _ReflectionStrength ("反射强度", Range(0, 2)) = 1
        _ReflectionDistort ("反射扰动", Range(0, 0.5)) = 0.03
        _ReflectionFlipY ("反射上下翻转（0/1，出问题时改）", Range(0, 1)) = 0
        _ReflectionMinFresnel ("最小反射率（低头看地面也要有反射）", Range(0, 0.5)) = 0.10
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
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float  _SmoothnessDry;
                float  _SmoothnessWet;
                float  _WetDarken;
                float  _SpecularIntensity;
                float4 _BaseMap_ST;
                float4 _NormalMap_ST;
                float4 _RoughnessMap_ST;
                float  _Tiling;
                float  _TextureStrength;
                float  _TextureTint;
                float  _DetailStrength;
                float  _DetailScale;
                float  _PuddleAmount;
                float  _PuddleScale;
                float  _PuddleLow;
                float  _PuddleHigh;
                float  _RippleScale;
                float  _RippleSpeed;
                float  _RippleStrength;
                float  _RippleFreq;
                float  _ReflectionStrength;
                float  _ReflectionDistort;
                float  _ReflectionFlipY;
                float  _ReflectionMinFresnel;
            CBUFFER_END

            // ---- 天气全局量（WeatherController 每帧推送）----
            float  _WeatherWetness;
            float  _WeatherNeon;
            float  _WeatherRain;
            float4 _WeatherAmbientSky;
            float4 _WeatherAmbientGround;
            float4 _WeatherFogColor;      // 反射兜底色用雾色（§5.2.7）：ambientSky 夜里接近黑，会留下黑洞

            // ---- 平面反射（PlanarReflectionRenderer 每帧推送）----
            TEXTURE2D(_PlanarReflectionTex);
            SAMPLER(sampler_PlanarReflectionTex);
            float4x4 _PlanarReflectionVP;
            float _PlanarReflectionStrength;

            // ---- 材质贴图（ambientCG CC0 沥青/混凝土；triplanar 采样，不做手工 UV 对齐）----
            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            TEXTURE2D(_NormalMap);
            SAMPLER(sampler_NormalMap);
            TEXTURE2D(_RoughnessMap);
            SAMPLER(sampler_RoughnessMap);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS  : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float4 shadowCoord : TEXCOORD2;
            };

            // -----------------------------------------------------------------
            // 程序化噪声（不依赖任何贴图，所以整个骨架零素材依赖）
            // -----------------------------------------------------------------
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
                for (int k = 0; k < 3; k++)
                {
                    sum += amp * ValueNoise(p);
                    p *= 2.03;
                    amp *= 0.5;
                }
                return sum;
            }

            // -----------------------------------------------------------------
            // Triplanar 采样（§5.2 的约定：不做手工 UV 对齐，全部 box / triplanar 投影）
            // 按法线权重混合 X/Y/Z 三个投影面：地面（法线朝上）几乎全走 XZ，
            // 路缘石/墙脚这类侧面会自动切到 XY/ZY，不会被拉花。
            // -----------------------------------------------------------------
            float3 TriplanarWeights(float3 N)
            {
                float3 w = pow(abs(N), 6.0);
                return w / max(w.x + w.y + w.z, 1e-4);
            }

            float3 SampleAlbedoTriplanar(float3 P, float3 w)
            {
                float s = max(_Tiling, 0.01);
                float3 px = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, P.zy / s).rgb;
                float3 py = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, P.xz / s).rgb;
                float3 pz = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, P.xy / s).rgb;
                return px * w.x + py * w.y + pz * w.z;
            }

            float SampleRoughnessTriplanar(float3 P, float3 w)
            {
                float s = max(_Tiling, 0.01);
                float px = SAMPLE_TEXTURE2D(_RoughnessMap, sampler_RoughnessMap, P.zy / s).r;
                float py = SAMPLE_TEXTURE2D(_RoughnessMap, sampler_RoughnessMap, P.xz / s).r;
                float pz = SAMPLE_TEXTURE2D(_RoughnessMap, sampler_RoughnessMap, P.xy / s).r;
                return px * w.x + py * w.y + pz * w.z;
            }

            // 雨滴涟漪：把地面切成网格，每格随机一个落点，产生向外扩散的环
            // 返回的是高度场梯度（xz 方向），直接加到法线上
            float2 RippleGradient(float2 p, float time, float amount)
            {
                float2 scaled = p * _RippleScale;
                float2 cell = floor(scaled);
                float2 f = frac(scaled);

                float2 center = float2(Hash21(cell), Hash21(cell + 17.31));
                float2 d = f - center;
                float r = length(d) + 1e-4;

                float phase = frac(time + Hash21(cell + 3.71));
                float envelope = saturate(1.0 - phase) * saturate(1.0 - r * 1.7) * amount;

                float wave = cos(r * _RippleFreq - phase * 6.2831853);
                return (d / r) * wave * envelope;
            }

            // GGX 高光
            float3 SpecularGGX(float3 N, float3 V, float3 L, float roughness, float3 lightColor, float3 f0)
            {
                float3 H = normalize(L + V);
                float NdotL = saturate(dot(N, L));
                float NdotV = saturate(dot(N, V));
                float NdotH = saturate(dot(N, H));
                float LdotH = saturate(dot(L, H));

                float a = max(roughness * roughness, 1e-3);
                float a2 = a * a;
                float denom = NdotH * NdotH * (a2 - 1.0) + 1.0;
                float D = a2 / max(PI * denom * denom, 1e-5);

                float k = a2 * 0.5;
                float G = (NdotL / (NdotL * (1.0 - k) + k)) * (NdotV / (NdotV * (1.0 - k) + k));

                float3 F = f0 + (1.0 - f0) * pow(1.0 - LdotH, 5.0);

                return lightColor * (D * G * F / max(4.0 * NdotV * NdotL, 1e-4)) * NdotL;
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                VertexPositionInputs posInputs = GetVertexPositionInputs(IN.positionOS.xyz);
                VertexNormalInputs nInputs = GetVertexNormalInputs(IN.normalOS);

                OUT.positionWS = posInputs.positionWS;
                OUT.normalWS = nInputs.normalWS;
                OUT.positionCS = posInputs.positionCS;
                OUT.shadowCoord = GetShadowCoord(posInputs);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float3 P = IN.positionWS;
                float3 N = normalize(IN.normalWS);
                float3 V = normalize(_WorldSpaceCameraPos.xyz - P);
                float NdotV = saturate(dot(N, V));

                // -------------------------------------------------------
                // 1. 湿度场：天气给的全局湿度 × 地表积水分布
                // -------------------------------------------------------
                float weatherWet = saturate(_WeatherWetness) * saturate(_PuddleAmount);
                float puddleNoise = Fbm(P.xz * _PuddleScale);
                float puddle = smoothstep(_PuddleLow, _PuddleHigh, puddleNoise);
                float wet = saturate(weatherWet * (0.70 + 0.55 * puddle));
                float waterFilm = wet * puddle;

                // -------------------------------------------------------
                // 2. 涟漪法线（只在水洼里出现）
                // -------------------------------------------------------
                if (waterFilm > 0.001)
                {
                    float2 grad = RippleGradient(P.xz, _Time.y * _RippleSpeed, waterFilm * _WeatherRain);
                    N = normalize(N + float3(grad.x, 0.0, grad.y) * _RippleStrength * 0.06);
                }

                // 2.5 贴图法线：只做"细节叠加"，不整个替换法线
                //    （湿面的关键是平滑的高光拖影，法线换太狠会让反射碎掉）
                float3 triW = TriplanarWeights(N);
                if (_TextureStrength > 1e-4)
                {
                    float s = max(_Tiling, 0.01);
                    real3 tn = UnpackNormalScale(
                        SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, P.xz / s), 1.0);
                    // 水平面的切线空间近似：T=(1,0,0) B=(0,0,1) N=(0,1,0)，解包后世界法线 = (x, z, y)
                    float3 nTex = normalize(float3(tn.x, tn.z, tn.y));
                    N = normalize(lerp(N, nTex, _TextureStrength * 0.55));
                }

                // -------------------------------------------------------
                // 3. 反照率：吸水变暗 + 沥青颗粒 + 贴图细节
                // -------------------------------------------------------
                float3 albedo = _BaseColor.rgb;
                if (_TextureStrength > 1e-4)
                {
                    // 贴图当"反照率的相对变化"用：乘 1/均值(_TextureTint) 之后，
                    // _TextureStrength 从 0 到 1 只增加细节，整体亮度不变（方便 A/B 消融）。
                    albedo *= lerp(1.0, SampleAlbedoTriplanar(P, triW) * _TextureTint, _TextureStrength);
                }
                float grain = ValueNoise(P.xz * _DetailScale);
                albedo *= 1.0 + (grain - 0.5) * _DetailStrength * (1.0 - _TextureStrength * 0.6);
                albedo *= lerp(1.0, _WetDarken, wet);

                // -------------------------------------------------------
                // 4. 粗糙度与菲涅尔
                // -------------------------------------------------------
                float smoothness = lerp(_SmoothnessDry, _SmoothnessWet, wet);
                float roughness = max(1.0 - smoothness, 0.02);
                if (_TextureStrength > 1e-4)
                {
                    // 贴图粗糙度只做微调：湿面整体仍要很光滑，否则反射变糊、失去"水面"感
                    float rTex = SampleRoughnessTriplanar(P, triW);
                    roughness = lerp(roughness, roughness * (0.70 + 0.60 * rTex), _TextureStrength * 0.75);
                }
                float fresnel = 0.04 + 0.96 * pow(1.0 - NdotV, 5.0);

                // -------------------------------------------------------
                // 5. 直射光
                // -------------------------------------------------------
                Light mainLight = GetMainLight(IN.shadowCoord);

                float3 diffuse = albedo * saturate(dot(N, mainLight.direction))
                               * mainLight.color * mainLight.shadowAttenuation;
                float3 specular = SpecularGGX(N, V, mainLight.direction, roughness,
                                              mainLight.color * mainLight.shadowAttenuation,
                                              float3(0.04, 0.04, 0.04))
                                * _SpecularIntensity * (0.35 + 2.2 * wet);

                // -------------------------------------------------------
                // 6. 附加光（路灯、霓虹招牌的补光）—— 湿地面此时会拉出长长的高光
                // -------------------------------------------------------
                #ifdef _ADDITIONAL_LIGHTS
                uint lightCount = GetAdditionalLightsCount();
                for (uint li = 0u; li < lightCount; ++li)
                {
                    Light add = GetAdditionalLight(li, P);
                    float ndl = saturate(dot(N, add.direction));
                    diffuse += albedo * ndl * add.color * add.distanceAttenuation;
                    specular += SpecularGGX(N, V, add.direction, roughness,
                                            add.color * add.distanceAttenuation,
                                            float3(0.04, 0.04, 0.04))
                              * _SpecularIntensity * (0.35 + 2.2 * wet);
                }
                #endif

                // -------------------------------------------------------
                // 7. 环境项：自己的半球模型 + 天空镜面反射 + 霓虹染色
                // -------------------------------------------------------
                float3 ambient = lerp(_WeatherAmbientGround.rgb, _WeatherAmbientSky.rgb,
                                      N.y * 0.5 + 0.5) * albedo;

                float3 R = reflect(-V, N);
                // 兜底环境色用"雾色"而不是 ambientSky：
                // ambientSky 是环境光的颜色，夜里只有 0.0x，拿它当反射的天空 =
                // 地面上一大块近黑（屏幕上的"黑洞"就是这么来的）。
                // 雾色就是这个场景里"远处天空/霾"的观感色，用它兜底才和画面一致。
                float3 skyRefl = lerp(_WeatherAmbientGround.rgb, _WeatherFogColor.rgb,
                                      saturate(R.y * 0.5 + 0.5));

                // -------------------------------------------------------
                // 8. 平面反射：把镜像相机渲染的结果贴回湿地面
                //    reflBlend = 镜面强度 × 湿度；干燥处退回天空环境色（§5.1 第 7 步）
                // -------------------------------------------------------
                float reflStrength = saturate(_PlanarReflectionStrength) * _ReflectionStrength;
                float reflBlend = saturate(reflStrength * saturate(wet * 1.35));

                float3 envColor = skyRefl;
                if (reflBlend > 0.001)
                {
                    // 用镜像相机的视投影矩阵把像素投到反射 RT 上
                    float4 clipPos = mul(_PlanarReflectionVP, float4(P + N * 0.05, 1.0));
                    float2 uv = clipPos.xy / max(clipPos.w, 1e-4) * 0.5 + 0.5;
                    uv.y = lerp(uv.y, 1.0 - uv.y, saturate(_ReflectionFlipY));

                    // 涟漪扰动：用扰动后法线的切向分量偏移采样，水洼处更强
                    uv += N.xz * _ReflectionDistort * (0.35 + 0.65 * waterFilm);

                    // 有效性判定：w > 0 且 UV 落在 [0,1] 内。
                    // 近处地面在镜像相机视锥之外（w 会 <= 0），不能硬采样边缘像素，
                    // 否则会拉出"斜着的假反射"。边界做软过渡，避免出现一条硬边。
                    float2 edge = smoothstep(0.0, 0.06, uv) * smoothstep(1.0, 0.94, uv);
                    float valid = step(1e-4, clipPos.w) * edge.x * edge.y;

                    float3 reflColor = SAMPLE_TEXTURE2D(_PlanarReflectionTex, sampler_PlanarReflectionTex,
                                                        saturate(uv)).rgb;
                    envColor = lerp(skyRefl, reflColor, reflBlend * valid);
                }

                // 菲涅尔在正对视线时只有 4%（物理上没错），但"湿地面是最好的第二个屏幕"（§5.2 V3），
                // 低头看脚下也该看到反射。所以给环境反射一个下限，只影响环境项，不碰直射高光。
                float envFresnel = max(fresnel, _ReflectionMinFresnel);
                float3 envSpec = envColor * envFresnel * smoothness * (0.4 + 1.6 * wet);

                // 霓虹夜景：湿地面会把洋红色溅得到处都是（真实城市夜雨的观感）
                // 有真实反射时减弱，避免和反射里的霓虹重复计一次
                float3 neonSheen = float3(0.95, 0.30, 0.60)
                                 * (_WeatherNeon * fresnel * wet * 0.30 * (1.0 - reflBlend));

                float3 color = ambient + diffuse + specular + envSpec + neonSheen;
                return half4(color, 1.0);
            }
            ENDHLSL
        }

    }

    FallBack "Universal Render Pipeline/Lit"
}
