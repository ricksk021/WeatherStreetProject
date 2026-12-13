using UnityEngine;

namespace WeatherStreet.Rendering
{
    /// <summary>
    /// 程序化招牌面板贴图（计划书 2.5，方案 A：不依赖任何字体）。
    ///
    /// 为什么不放真汉字：真中文需要 CJK 字体文件，本机唯一的 OFL 中文字体 Noto Sans SC 单个 17 MB，
    /// 超过 §8.2 定的"单文件 5 MB"上限；商用字体（微软雅黑/等线/黑体）在 §9.1 是红线。
    /// 赛博朋克招牌本来就是"看不懂的假广告"，所以用**笔画拼字**：看起来像字，读不出来。
    ///
    /// 版式按"能抗拉伸"设计（招牌盒子的长宽比从 1:1 到 1:5 都有）：
    ///   细边框 + 中间一条字带（伪汉字笔画）+ 两侧竖条纹 + 一条亮饰线。
    /// 横向拉伸时只是字带变长，不会把字压扁。
    /// </summary>
    public static class ProceduralSignTexture
    {
        /// <summary>
        /// 生成一块招牌面板。
        /// vertical = true 时字带是竖排（给悬挑竖招），否则横排。
        /// </summary>
        public static Texture2D Build(int width, int height, Color color, int seed, bool vertical)
        {
            var rng = new System.Random(seed);
            var px = new Color[width * height];

            // ---- 1) 底色：灯箱的"点亮的面"，整块都发光 ----
            // 这里是最关键的一条：早期版本做成了"深底 + 几条亮笔画"，
            // 等于把招牌的发光面积从"整块面"缩到"几条线"，屏幕上绝大多数像素掉到 Bloom 阈值以下，
            // 观感就是"灯不透光、Bloom 没了"（而且 16-tap 预滤波会把亚像素细线直接滤掉）。
            // 所以现在的逻辑是：整块面板 = 灯箱的亮面，字只是版式细节（比亮面更亮或更暗）。
            for (int y = 0; y < height; y++)
            {
                float ty = y / (float)(height - 1);
                for (int x = 0; x < width; x++)
                {
                    float tx = x / (float)(width - 1);
                    // 亮面取 0.82~0.88：×_Intensity(3) 后在 [2.5, 2.6]，远高于 Bloom 阈值 0.9，
                    // 整块面板都会泛光（这是"灯箱感"的来源）。
                    float l = 0.82f + 0.06f * (ty * 0.6f + tx * 0.4f);
                    px[y * width + x] = new Color(color.r * l, color.g * l, color.b * l, 1f);
                }
            }

            // ---- 2) 细边框 ----
            int border = Mathf.Max(2, Mathf.RoundToInt(Mathf.Min(width, height) * 0.035f));
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    bool onEdge = x < border || y < border || x >= width - border || y >= height - border;
                    if (onEdge) px[y * width + x] = color * 1.00f;
                }

            // ---- 3) 两侧竖条纹（让拉伸看起来像设计，而不是被拉长）----
            int bandStart, bandEnd;
            if (vertical)
            {
                bandStart = Mathf.RoundToInt(height * 0.18f);
                bandEnd = Mathf.RoundToInt(height * 0.86f);
            }
            else
            {
                bandStart = Mathf.RoundToInt(width * 0.14f);
                bandEnd = Mathf.RoundToInt(width * 0.86f);
            }

            int stripeStep = Mathf.Max(6, Mathf.RoundToInt((vertical ? height : width) * 0.06f));
            for (int i = 0; i < (vertical ? height : width); i += stripeStep)
            {
                bool insideBand = i >= bandStart && i < bandEnd;
                if (insideBand) continue;
                for (int j = 0; j < (vertical ? width : height); j++)
                {
                    int x = vertical ? j : i;
                    int y = vertical ? i : j;
                    px[y * width + x] *= 0.80f;
                }
            }

            // ---- 4) 字带：横排/竖排的伪汉字 ----
            int span = bandEnd - bandStart;
            int cell = Mathf.Max(14, span / Mathf.Max(1, 4));       // 字格边长（4 个字更像一行词）
            int count = Mathf.Clamp(span / cell, 1, 5);
            int used = count * cell;
            int offset = bandStart + (span - used) / 2;

            for (int k = 0; k < count; k++)
            {
                int gx, gy, gw, gh;
                if (vertical)
                {
                    gx = Mathf.RoundToInt(width * 0.5f - cell * 0.42f);
                    gw = Mathf.RoundToInt(cell * 0.84f);
                    gy = offset + k * cell + Mathf.RoundToInt(cell * 0.08f);
                    gh = Mathf.RoundToInt(cell * 0.84f);
                }
                else
                {
                    gx = offset + k * cell + Mathf.RoundToInt(cell * 0.08f);
                    gw = Mathf.RoundToInt(cell * 0.84f);
                    gy = Mathf.RoundToInt(height * 0.5f - cell * 0.42f);
                    gh = Mathf.RoundToInt(cell * 0.84f);
                }

                // 字是灯箱上的"暗色涂料"：直接覆盖成 color*0.22。
                // 为什么不是"更亮"：底色 ×3 已经裁白到 1.0，字如果也 >1 就一起变白、字就没了；
                // 让字的亮度留在 1.0 以下，裁白后才有 暗字 / 亮底 的对比。
                DrawGlyph(px, width, height, gx, gy, gw, gh, color * 0.22f, rng);
            }

            // ---- 5) 亮饰线：底部（横招）或右侧（竖招）一条高亮，读起来像 logo 区 ----
            if (vertical)
            {
                int x0 = Mathf.RoundToInt(width * 0.72f);
                for (int y = border; y < height - border; y++)
                    px[y * width + x0] = color;
            }
            else
            {
                int y0 = Mathf.RoundToInt(height * 0.82f);
                for (int x = border; x < width - border; x++)
                    px[y0 * width + x] = color;
            }

            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = vertical ? "Sign_V" : "Sign_H",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 0,
            };
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        /// <summary>一个字 = 3~5 条随机横竖笔画（粗细 2~3 px）。</summary>
        static void DrawGlyph(Color[] px, int width, int height, int x0, int y0, int w, int h,
                              Color color, System.Random rng)
        {
            int strokes = rng.Next(6, 10);   // 6~9 条笔画才读得出"字"，3~5 条只是划痕
            for (int s = 0; s < strokes; s++)
            {
                bool horizontal = rng.NextDouble() < 0.55;
                int thickness = Mathf.Max(2, Mathf.RoundToInt(w * 0.09f)) + rng.Next(0, 2);
                if (horizontal)
                {
                    int yy = y0 + rng.Next(2, Mathf.Max(3, h - 2));
                    int xs = x0 + rng.Next(0, Mathf.Max(1, w / 4));
                    int len = rng.Next(Mathf.Max(3, w / 2), Mathf.Max(4, w - (xs - x0)));
                    for (int t = 0; t < thickness; t++)
                        for (int x = xs; x < xs + len; x++)
                        {
                            int y = yy + t;
                            if (x < 0 || x >= width || y < 0 || y >= height) continue;
                            px[y * width + x] = color;
                        }
                }
                else
                {
                    int xx = x0 + rng.Next(2, Mathf.Max(3, w - 2));
                    int ys = y0 + rng.Next(0, Mathf.Max(1, h / 4));
                    int len = rng.Next(Mathf.Max(3, h / 2), Mathf.Max(4, h - (ys - y0)));
                    for (int t = 0; t < thickness; t++)
                        for (int y = ys; y < ys + len; y++)
                        {
                            int x = xx + t;
                            if (x < 0 || x >= width || y < 0 || y >= height) continue;
                            px[y * width + x] = color;
                        }
                }
            }
        }
    }
}
