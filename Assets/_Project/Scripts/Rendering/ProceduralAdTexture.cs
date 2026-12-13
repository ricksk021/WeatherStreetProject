using UnityEngine;

namespace WeatherStreet.Rendering
{
    /// <summary>
    /// 程序化"假广告"贴图（计划书 V6 + 2.5/2.6 的地基）。
    ///
    /// 为什么不直接用字体：
    ///   真中文需要一个 CJK 字体文件。工程里不允许出现来源不明/商用字体（§9.1 红线），
    ///   而本机可用的 OFL 字体 Noto Sans SC 单个 17 MB，超过 §8.2 自己定的"单文件 5 MB"上限。
    ///   赛博朋克街景里那些招牌本来就是"看不懂的假广告"，所以这里用**程序化笔画**生成
    ///   像文字又不可读的图案：完全不依赖字体、不增加仓库体积、可复现（固定 seed）。
    ///
    /// 生成的图案包含：深色底 + 竖色条 + 伪汉字笔画块 + 扫描线。
    /// 全息（2.6）直接拿它做滚动图案；文字招牌（2.5）可以把它当背景板，再叠真文字。
    /// </summary>
    public static class ProceduralAdTexture
    {
        static readonly Color[] Palette =
        {
            new Color(0.10f, 0.85f, 1.00f),   // 青
            new Color(1.00f, 0.18f, 0.62f),   // 洋红
            new Color(1.00f, 0.62f, 0.12f),   // 琥珀
        };

        public static Texture2D Build(int width = 256, int height = 384, int seed = 20241213)
        {
            var rng = new System.Random(seed);
            var px = new Color[width * height];

            // ---- 1) 底色：上方略亮，模拟灯箱的背光 ----
            for (int y = 0; y < height; y++)
            {
                float ty = y / (float)(height - 1);
                var bg = new Color(0.015f + 0.035f * ty, 0.018f + 0.040f * ty, 0.030f + 0.055f * ty, 1f);
                for (int x = 0; x < width; x++) px[y * width + x] = bg;
            }

            // ---- 2) 竖色条：招牌常见的"色块分区" ----
            int bars = rng.Next(3, 5);
            for (int i = 0; i < bars; i++)
            {
                int x0 = rng.Next(0, width - 8);
                int w = rng.Next(10, 46);
                Color c = Palette[rng.Next(Palette.Length)] * 0.35f;
                for (int y = 0; y < height; y++)
                    for (int x = x0; x < Mathf.Min(width, x0 + w); x++)
                        px[y * width + x] += c;
            }

            // ---- 3) 伪汉字：每个"字"用 3~5 条随机笔画拼出来 ----
            int cell = 26;                       // 字格大小
            int cols = width / cell;
            int rows = height / cell;
            for (int gy = 0; gy < rows; gy++)
            {
                for (int gx = 0; gx < cols; gx++)
                {
                    if (rng.NextDouble() < 0.35) continue;        // 留白，别铺满
                    Color c = Palette[rng.Next(Palette.Length)];
                    float alpha = 0.55f + (float)rng.NextDouble() * 0.45f;

                    int ox = gx * cell + 3, oy = gy * cell + 3;
                    int inner = cell - 6;
                    int strokes = rng.Next(3, 6);
                    for (int s = 0; s < strokes; s++)
                    {
                        bool horizontal = rng.NextDouble() < 0.55;
                        if (horizontal)
                        {
                            int y0 = oy + rng.Next(1, inner - 1);
                            int x0 = ox + rng.Next(0, inner / 3);
                            int len = rng.Next(inner / 2, inner - (x0 - ox));
                            for (int k = 0; k < 2; k++)                 // 2 px 粗
                                DrawLine(px, width, height, x0, y0 + k, x0 + len, y0 + k, c * alpha);
                        }
                        else
                        {
                            int x0 = ox + rng.Next(1, inner - 1);
                            int y0 = oy + rng.Next(0, inner / 3);
                            int len = rng.Next(inner / 2, inner - (y0 - oy));
                            for (int k = 0; k < 2; k++)
                                DrawLine(px, width, height, x0 + k, y0, x0 + k, y0 + len, c * alpha);
                        }
                    }
                }
            }

            // ---- 4) 扫描线：每 3 行压暗一行（贴图里就带上，和 shader 里的扫描线叠加不冲突）----
            for (int y = 0; y < height; y += 3)
                for (int x = 0; x < width; x++)
                    px[y * width + x] *= 0.55f;

            // ---- 5) 品牌条：底部一条亮带（读起来像 logo 区）----
            int bandY0 = Mathf.RoundToInt(height * 0.86f);
            int bandY1 = Mathf.RoundToInt(height * 0.92f);
            for (int y = bandY0; y < bandY1; y++)
                for (int x = 0; x < width; x++)
                    px[y * width + x] += new Color(0.25f, 0.55f, 0.75f);

            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = "M_HoloAd",
                wrapMode = TextureWrapMode.Repeat,     // 全息要竖向无缝滚动
                filterMode = FilterMode.Bilinear,
                anisoLevel = 0,
            };
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        static void DrawLine(Color[] px, int width, int height, int x0, int y0, int x1, int y1, Color c)
        {
            int steps = Mathf.Max(Mathf.Abs(x1 - x0), Mathf.Abs(y1 - y0));
            if (steps <= 0) steps = 1;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                int x = Mathf.RoundToInt(Mathf.Lerp(x0, x1, t));
                int y = Mathf.RoundToInt(Mathf.Lerp(y0, y1, t));
                if (x < 0 || x >= width || y < 0 || y >= height) continue;
                int idx = y * width + x;
                px[idx] += c;
            }
        }
    }
}
