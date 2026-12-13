using UnityEngine;

namespace WeatherStreet.Rendering
{
    /// <summary>
    /// 3D LUT 调色（计划书 2.3）：把一组"调色参数"烘成 32³ 的查找表，运行时由 shader 采样。
    ///
    /// 为什么用 LUT 而不是直接在 shader 里算：调色是**逐通道非线性**的（对比、饱和、分离色调都会
    /// 让 R 受到 G/B 的影响），在 shader 里实时算每个像素要十几条指令；烘成 LUT 后每个像素只剩
    /// 一次三线性插值采样。这也是 DAW/调色台的通用做法：一次烘焙，到处复用。
    ///
    /// 空间约定（这一条最容易错，写清楚）：
    ///   1. 我们的后处理 pass 跑在 URP 的 ACES 色调映射**之后**，拿到的颜色仍是**线性**的；
    ///   2. 但"对比以 0.5 为支点""饱和度"这些概念是按**人眼感受（显示空间）**定的，
    ///      在线性空间里直接做会明显偏暗、偏死；
    ///   3. 所以：线性 -> 显示空间 -> 调色 -> 显示空间 -> 线性 -> 存进 LUT。
    ///      shader 那边直接采到线性值，不需要再做任何空间转换。
    ///   4. 表本身用 RGBAHalf（浮点、线性、无 sRGB 转换），避免 8 位 sRGB 采样带来的双重转换与色带。
    /// </summary>
    public static class StylizedColorGrade
    {
        /// <summary>每个通道的格数。32 足够平滑（三次插值后肉眼看不出来），烘焙 3.3 万个像素也够快。</summary>
        public const int LutSize = 32;

        [System.Serializable]
        public struct Params
        {
            [Tooltip("曝光（EV 级缩放，0 = 不变；每 +1 亮一倍）")]
            [Range(-2f, 2f)] public float exposure;

            [Tooltip("对比（以 0.5 为支点，0 = 不变）")]
            [Range(-1f, 1f)] public float contrast;

            [Tooltip("饱和（0 = 不变，负值去色）")]
            [Range(-1f, 1f)] public float saturation;

            [Tooltip("抬起暗部（0 = 不变，正值让黑位发灰一些，避免死黑）")]
            [Range(-1f, 1f)] public float lift;

            [Tooltip("暗部偏青（赛博朋克冷光落在暗部）")]
            [Range(-1f, 1f)] public float shadowsTeal;

            [Tooltip("高光偏暖（路灯/招牌的暖色落在高光）")]
            [Range(-1f, 1f)] public float highlightsWarm;

            public static Params Default => new Params
            {
                exposure = 0f,
                contrast = 0.06f,
                saturation = 0.10f,
                lift = 0.04f,
                shadowsTeal = 0.16f,
                highlightsWarm = 0.12f,
            };
        }

        /// <summary>把参数烘成一张 Texture3D。调用方负责在参数变化时重建。</summary>
        public static Texture3D Build(Params p, string name = "_WeatherColorLUT")
        {
            var tex = new Texture3D(LutSize, LutSize, LutSize, TextureFormat.RGBAHalf, false)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,     // 边界必须 Clamp，配合 shader 里的半格收缩
                filterMode = FilterMode.Bilinear,     // 硬件三线性
                hideFlags = HideFlags.HideAndDontSave,
                anisoLevel = 0,
            };

            var colors = new Color[LutSize * LutSize * LutSize];
            int i = 0;
            for (int b = 0; b < LutSize; b++)
            {
                for (int g = 0; g < LutSize; g++)
                {
                    for (int r = 0; r < LutSize; r++)
                    {
                        colors[i++] = Grade(new Color(r / (LutSize - 1f),
                                                      g / (LutSize - 1f),
                                                      b / (LutSize - 1f)), p);
                    }
                }
            }

            tex.SetPixels(colors, 0);
            tex.Apply(false, false);
            return tex;
        }

        /// <summary>单点调色：输入线性色，输出线性色。LUT 的每一格都是它算出来的。</summary>
        public static Color Grade(Color linear, Params p)
        {
            // 线性 -> 显示空间（近似 sRGB 的 1/2.2）
            float r = Mathf.LinearToGammaSpace(Mathf.Clamp01(linear.r));
            float g = Mathf.LinearToGammaSpace(Mathf.Clamp01(linear.g));
            float b = Mathf.LinearToGammaSpace(Mathf.Clamp01(linear.b));

            // 1) 曝光：显示空间里等比缩放
            float ev = Mathf.Pow(2f, p.exposure);
            r *= ev; g *= ev; b *= ev;

            // 2) 对比：以 0.5 为支点
            float c = 1f + p.contrast;
            r = (r - 0.5f) * c + 0.5f;
            g = (g - 0.5f) * c + 0.5f;
            b = (b - 0.5f) * c + 0.5f;

            // 3) 饱和：向感知亮度靠拢（Rec.709 权重）
            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            float s = 1f + p.saturation;
            r = lum + (r - lum) * s;
            g = lum + (g - lum) * s;
            b = lum + (b - lum) * s;

            // 4) 分离色调：暗部往青、高光往暖。权重按亮度平滑分配，中间调不受影响。
            float wShadow = Mathf.Clamp01(1f - lum * 2f);
            float wHigh = Mathf.Clamp01(lum * 2f - 1f);
            r += 0.10f * wShadow * p.shadowsTeal + 0.14f * wHigh * p.highlightsWarm;
            g += 0.35f * wShadow * p.shadowsTeal + 0.07f * wHigh * p.highlightsWarm;
            b += 0.45f * wShadow * p.shadowsTeal - 0.05f * wHigh * p.highlightsWarm;

            // 5) 抬暗部：让黑位保留一点色（§4.4 "暗部不死黑"）
            float lift = p.lift * 0.10f;
            r += lift * (1f - r);
            g += lift * (1f - g);
            b += lift * (1f - b);

            // 显示空间 -> 线性
            return new Color(
                Mathf.GammaToLinearSpace(Mathf.Clamp01(r)),
                Mathf.GammaToLinearSpace(Mathf.Clamp01(g)),
                Mathf.GammaToLinearSpace(Mathf.Clamp01(b)),
                1f);
        }

        /// <summary>参数签名：用来判断"要不要重建 LUT"（每帧重建 3.3 万次太浪费）。</summary>
        public static string Signature(Params p)
        {
            return $"{p.exposure:F3}|{p.contrast:F3}|{p.saturation:F3}|{p.lift:F3}|{p.shadowsTeal:F3}|{p.highlightsWarm:F3}";
        }
    }
}
