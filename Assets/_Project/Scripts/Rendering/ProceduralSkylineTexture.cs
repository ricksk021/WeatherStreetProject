using UnityEngine;

namespace WeatherStreet.Rendering
{
    /// <summary>
    /// 远景城市剪影贴图（计划书 2.10 / §5.2.6 手段 B）。
    ///
    /// 只用一张程序化生成的"城市轮廓条"：下方是不透明的楼群剪影（高低起伏 + 天线 + 水箱），
    /// 上方全透明。渲染时只做一层很暗的自发光，被全屏雾吃掉 30~70%，于是远景有了层次而不是虚空。
    ///
    /// 为什么不用贴图资产：这份轮廓用固定 seed 生成即可，几 KB 的 PNG 省不来多少事，
    /// 而程序化生成让"城市剪影"变成可讲的一步（噪声 + 天际线规则），也不占仓库体积。
    /// </summary>
    public static class ProceduralSkylineTexture
    {
        public static Texture2D Build(int width = 1024, int height = 256, int seed = 20241213)
        {
            var rng = new System.Random(seed);
            var px = new Color32[width * height];

            // 透明起始
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 0);

            // 楼群：从左到右按随机宽度铺，高度用"低频噪声 + 偶发尖峰"（对应 §5.2.5 的天际线节奏）
            int x = 0;
            float prevH = 0.22f;
            while (x < width)
            {
                int w = rng.Next(width / 60, width / 22);            // 楼的宽度
                // 高度：在上一栋附近游走 + 偶发 landmark 尖峰
                float h = Mathf.Clamp(prevH + (float)(rng.NextDouble() - 0.5) * 0.18f, 0.10f, 0.62f);
                if (rng.NextDouble() < 0.08) h = Mathf.Min(0.72f, h + 0.22f);
                prevH = h;

                int top = Mathf.RoundToInt(height * (1f - h));
                int right = Mathf.Min(width, x + w);
                for (int yy = top; yy < height; yy++)
                    for (int xx = x; xx < right; xx++)
                        px[yy * width + xx] = new Color32(255, 255, 255, 255);

                // 屋顶设备：天线 / 水箱（§5.2.6 手段 C：轮廓要"毛"）
                int cx = x + w / 2;
                if (rng.NextDouble() < 0.45 && cx + 2 < width)
                {
                    int mast = rng.Next(6, Mathf.Max(7, height / 12));
                    for (int k = 1; k <= mast; k++)
                    {
                        int yy = top - k;
                        if (yy < 0) break;
                        px[yy * width + cx] = new Color32(255, 255, 255, 255);
                    }
                }
                if (rng.NextDouble() < 0.35)
                {
                    int bw = Mathf.Max(4, w / 5), bh = Mathf.Max(4, height / 26);
                    int bx0 = Mathf.Clamp(cx - bw / 2, 0, width - bw);
                    int by0 = Mathf.Max(0, top - bh);
                    for (int yy = by0; yy < top; yy++)
                        for (int xx = bx0; xx < bx0 + bw; xx++)
                            px[yy * width + xx] = new Color32(255, 255, 255, 255);
                }

                x = right;
            }

            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = "M_SkylineSilhouette",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 0,
            };
            tex.SetPixels32(px);
            tex.Apply(false, false);
            return tex;
        }
    }
}
