using System;
using UnityEngine;

namespace WeatherStreet.EditorTools
{
    /// <summary>
    /// 程序化赛博街生成器（计划书 §5.2）。
    ///
    /// 模块化思路：一栋楼 = 首层模块 + N 个标准层模块 + 檐口 + 屋顶设备，
    /// 楼层高度严格 4 m、首层 4.5 m，所以任意两栋都能对齐；楼缝用填缝板吃掉。
    ///
    /// 天际线先算、立面后填（规则 R4）：先由噪声 + landmark 决定每栋的高度，
    /// 再决定层数，最后才挂窗与招牌。这样抬头看到的是"设计过的轮廓"，
    /// 而不是一堆随机盒子。
    /// </summary>
    public static class StreetGenerator
    {
        public struct Settings
        {
            public float roadHalfWidth;    // 6
            public float sidewalkWidth;    // 3.2
            public float streetLength;     // 90（沿 Z 的总长）
            public int seed;
            public float depth;            // 建筑进深 8
            public float groundFloor;      // 4.5
            public float floorHeight;      // 4
            public float cornice;          // 0.6
            public float minHeight;        // 15
            public float maxHeight;        // 45（非 landmark）
            public float landmarkHeight;   // 60
            public float gapMin, gapMax;   // 0.4 ~ 1.2
            public int windowFloors;       // 只给下面这几层加亮窗（控制 draw call）
        }

        public struct Materials
        {
            public Material wall, wallAlt, metal, cornice;
            public Material neonPink, neonCyan, neonAmber;
        // 2.5 招牌广告面板（程序化假文字，顺序与 PickNeon 的 0/1/2 一致：洋红/青/琥珀）。
        // 没提供就自动退回 neon* 材质，所以老代码/老场景不会坏。
        public Material[] signHorizontal, signVertical;
            public Material windowWarm, windowCool;
        }

        public struct Stats
        {
            public int buildings, signs, windows, secondRow, roofKits, props;
            public float lowFraction;      // 街长中高度 <=22m 的比例（规则：应 >=20%）
            public int landmarks;          // 高度 >=55m 的楼数
            public float maxAdjacentJump;  // 同侧相邻高差最大值（规则：>=8 或完全相同）
            public float upwardCoverage;   // 抬头 30~60 度方向被建筑挡住的射线比例（1 = 完全不透天）
        }

        public static Stats Build(Transform parent, Settings s, Materials m)
        {
            var stats = new Stats();
            var rng = new System.Random(s.seed);
            var root = new GameObject("Street").transform;
            root.SetParent(parent, false);

            float half = s.streetLength * 0.5f;
            float facade = s.roadHalfWidth + s.sidewalkWidth;   // 9.4：立面线
            float lowSum = 0f;

            // 收集所有"挡视线"的包围盒，供上方的射线覆盖统计使用
            var blockers = new System.Collections.Generic.List<Bounds>();

            for (int side = -1; side <= 1; side += 2)
            {
                float z = -half;
                float prevH = 0f;
                int index = 0;

                while (z < half - 3f)
                {
                    float w = (rng.Next(4) == 0) ? 12f : 8f;    // 宽度 8 为主，12 作变化
                    w = Mathf.Min(w, half - z);
                    if (w < 6f) break;

                    float centerZ = z + w * 0.5f;
                    float h = Skyline(centerZ, s);
                    h = EnforceStep(h, prevH, s, rng);           // 规则 R5

                    // 硬保证（在 EnforceStep 之后再压一遍，避免被错落规则改回去）：
                    //   landmark 位置 >=57 m，低谷位置 <=20 m —— 让"两个锚点 + 两处留天"成为确定结果
                    if (IsNear(centerZ, LandmarkA(s), 7f) || IsNear(centerZ, LandmarkB(s), 7f))
                        h = Mathf.Max(h, 57f);
                    if (IsNear(centerZ, ValleyA(s), 9f) || IsNear(centerZ, ValleyB(s), 9f))
                        h = Mathf.Min(h, 20f);

                    // 统计（供 Validate 用）：landmark 数 / 低谷占比 / 同侧最大相邻高差
                    if (h >= 55f) stats.landmarks++;
                    if (h <= 22f) lowSum += w;
                    if (prevH > 0f) stats.maxAdjacentJump = Mathf.Max(stats.maxAdjacentJump, Mathf.Abs(h - prevH));

                    BuildTower(root, s, m, rng, side, facade, centerZ, w, h, prevH, index, blockers, ref stats);

                    // 楼缝：填缝板挡住视线（规则 R9）
                    float gap = Mathf.Lerp(s.gapMin, s.gapMax, (float)rng.NextDouble());
                    AddFiller(root, s, m, side, facade, z + w + gap * 0.5f, gap);

                    prevH = h;
                    z += w + gap;
                    index++;
                }

                stats.buildings += index;
            }

            // 街道两端封口（R10）+ 上方结构（§5.2.7）：立交桥、细天桥、跨街电缆
            AddEndCaps(root, s, m, half);
            AddOverpass(root, s, m, -half * 0.18f);
            AddCatwalk(root, s, m, half * 0.32f);
            AddCables(root, s, m, rng, 4);

            // 街道道具（§5.2.7 V8 尺度参照物）
            AddProps(root, s, m, rng, ref stats);

            // 上方视线覆盖率（§5.2.6 "射线补洞"的度量）
            stats.upwardCoverage = MeasureUpwardCoverage(blockers, s);

            stats.lowFraction = lowSum / Mathf.Max(1f, s.streetLength * 2f);
            Validate(stats, s);
            return stats;
        }

        // ------------------------------------------------------------------
        // 天际线（规则 R4）：噪声包络 + landmark，先定轮廓再填立面
        // ------------------------------------------------------------------
        static float Skyline(float z, Settings s)
        {
            float n1 = Noise1D(z / 90f + 3.7f);      // 长波：整体起伏
            float n2 = Noise1D(z / 26f + 17.3f);     // 短波：节奏

            // 先夹到普通楼范围（主楼 15–45 m），再叠加 landmark 凸包（只放街口/路口）
            float h = Mathf.Clamp(30f + n1 * 18f + n2 * 7f, s.minHeight, s.maxHeight);
            h += Bump(z, LandmarkA(s), 26f);
            h += Bump(z, LandmarkB(s), 24f);

            return Mathf.Clamp(h, s.minHeight, s.landmarkHeight);
        }

        static float Bump(float z, float center, float amount)
        {
            float d = (z - center) / 9f;
            return amount * Mathf.Exp(-d * d);
        }

        // 天际线锚点（按街长比例）：两个 landmark、两处低谷
        static float LandmarkA(Settings s) => -s.streetLength * 0.34f;
        static float LandmarkB(Settings s) => s.streetLength * 0.30f;
        static float ValleyA(Settings s) => -s.streetLength * 0.05f;
        static float ValleyB(Settings s) => s.streetLength * 0.12f;

        static bool IsNear(float z, float center, float radius) => Mathf.Abs(z - center) <= radius;

        /// <summary>一维平滑噪声，取值 [-1,1]。</summary>
        static float Noise1D(float x)
        {
            int i = Mathf.FloorToInt(x);
            float f = x - i;
            f = f * f * (3f - 2f * f);
            float a = Hash(i), b = Hash(i + 1);
            return Mathf.Lerp(a, b, f) * 2f - 1f;
        }

        static float Hash(int n)
        {
            n = (n << 13) ^ n;
            int v = (n * (n * n * 15731 + 789221) + 1376312589) & 0x7fffffff;
            return v / 2147483647f;
        }

        /// <summary>规则 R5：相邻两栋要么相同（成组），要么相差 >=8 m，禁止 1~7 m 台阶。</summary>
        static float EnforceStep(float h, float prevH, Settings s, System.Random rng)
        {
            if (prevH <= 0f) return h;
            float diff = h - prevH;
            if (Mathf.Abs(diff) >= 8f) return h;
            // 太接近：一半概率并入同高成组，一半概率拉开到 8 m
            if (rng.Next(2) == 0) return prevH;
            return Mathf.Clamp(prevH + (diff >= 0f ? 8f : -8f), s.minHeight, s.landmarkHeight);
        }

        // ------------------------------------------------------------------
        // 单栋楼：首层 + 标准层 + 檐口 + 屋顶设备 + 窗 + 招牌
        // ------------------------------------------------------------------
        static void BuildTower(Transform root, Settings s, Materials m, System.Random rng,
                               int side, float facade, float centerZ, float w, float h,
                               float prevH, int index, System.Collections.Generic.List<Bounds> blockers,
                               ref Stats stats)
        {
            float x = side * (facade + s.depth * 0.5f);
            var tower = new GameObject($"Tower_{side}_{index}");
            tower.transform.SetParent(root, false);
            tower.transform.position = new Vector3(x, 0f, centerZ);

            blockers.Add(new Bounds(new Vector3(x, h * 0.5f, centerZ), new Vector3(s.depth, h, w)));

            // 立面横向朝街，所以占地是（X=进深, Z=宽）
            Material wall = (rng.Next(3) == 0) ? m.wallAlt : m.wall;

            // 首层（带碰撞体：玩家撞不穿墙）
            AddBox(tower.transform, "Base", new Vector3(0f, s.groundFloor * 0.5f, 0f),
                   new Vector3(s.depth, s.groundFloor, w), wall, true);

            // 标准层
            int floors = Mathf.Max(1, Mathf.FloorToInt((h - s.groundFloor - s.cornice) / s.floorHeight));
            for (int f = 0; f < floors; f++)
            {
                float y = s.groundFloor + f * s.floorHeight + s.floorHeight * 0.5f;
                AddBox(tower.transform, "Floor", new Vector3(0f, y, 0f),
                       new Vector3(s.depth, s.floorHeight, w), wall, true);
            }

            float top = s.groundFloor + floors * s.floorHeight;

            // 檐口：让顶部轮廓"毛"起来（规则 C）
            AddBox(tower.transform, "Cornice", new Vector3(0f, top + s.cornice * 0.5f, 0f),
                   new Vector3(s.depth + 0.35f, s.cornice, w + 0.35f), m.cornice, false);

            // 屋顶设备 50%
            if (rng.NextDouble() < 0.5)
            {
                float kitH = 2.4f;
                AddBox(tower.transform, "RoofKit", new Vector3(0f, top + s.cornice + kitH * 0.5f, w * 0.15f),
                       new Vector3(s.depth * 0.5f, kitH, w * 0.35f), m.metal, false);
                // 天线
                AddBox(tower.transform, "Antenna", new Vector3(0f, top + s.cornice + kitH + 2.5f, -w * 0.25f),
                       new Vector3(0.08f, 5f, 0.08f), m.metal, false);
                stats.roofKits++;
            }

            // 亮窗：只给下面几层，控制 draw call（§10 性能预算）
            int winFloors = Mathf.Min(floors, s.windowFloors);
            for (int f = 1; f < winFloors; f++)
            {
                float y = s.groundFloor + f * s.floorHeight + s.floorHeight * 0.5f;
                int count = 1 + rng.Next(2);
                for (int k = 0; k < count; k++)
                {
                    float oz = Mathf.Lerp(-w * 0.35f, w * 0.35f, (float)rng.NextDouble());
                    var winMat = (rng.Next(3) == 0) ? m.windowCool : m.windowWarm;
                    // 贴在立面前方 0.08 m，避免与墙面 z-fighting
                    AddBox(tower.transform, "Window",
                           new Vector3(-side * (s.depth * 0.5f + 0.08f), y, oz),
                           new Vector3(0.06f, 1.3f, 0.85f), winMat, false);
                    stats.windows++;
                }
            }

            // 招牌：密度函数（R7）+ 垂直分带（§5.2.7）。
            // 高度用"游标"分配：同一条立面通道上的招牌依次向上排，
            // 不再各自随机 —— 否则两块招牌会随机到同一位置互相穿插。
            int signCount = SignCount(centerZ, s, rng);
            Material lastSign = null;
            float horizY = 5.2f;        // 低带横招的下一个可用高度
            float vertBottom = 5.8f;    // 竖招通道的下一个可用底部
            float midY = 12.6f;         // 中带的下一个可用高度
            float roofY = top + s.cornice + 1.7f;   // 屋顶广告牌（每栋最多一块，用 -1 标记已用）

            for (int k = 0; k < signCount; k++)
            {
                Material mat = PickNeon(m, rng, lastSign);
                lastSign = mat;

                float roll = (float)rng.NextDouble();
                float oz = Mathf.Lerp(-w * 0.3f, w * 0.3f, (float)rng.NextDouble());

                if (roll < 0.55f)
                {
                    // 低带 5–12 m：招牌森林
                    if (rng.NextDouble() < 0.5)
                    {
                        float sh = Mathf.Lerp(3f, 5f, (float)rng.NextDouble());
                        float y = vertBottom + sh * 0.5f;
                        if (y + sh * 0.5f > top - 0.5f) continue;      // 这栋楼放不下了
                        AddBox(tower.transform, "SignV",
                               new Vector3(-side * (s.depth * 0.5f + 0.55f), y, oz),
                               new Vector3(1.0f, sh, 0.85f), PanelFor(m, mat, true), false);
                        vertBottom = y + sh * 0.5f + 0.9f;
                        stats.signs++;
                    }
                    else
                    {
                        if (horizY > top - 1.2f) continue;
                        AddBox(tower.transform, "SignH",
                               new Vector3(-side * (s.depth * 0.5f + 0.16f), horizY, oz),
                               new Vector3(0.3f, 1.1f, Mathf.Lerp(2f, 5f, (float)rng.NextDouble())),
                               PanelFor(m, mat, false), false);
                        horizY += 1.6f;
                        stats.signs++;
                    }
                }
                else if (roll < 0.85f)
                {
                    // 中带 12–25 m：更大更稀疏
                    if (midY > Mathf.Min(25f, top - 1.5f)) continue;
                    AddBox(tower.transform, "SignMid",
                           new Vector3(-side * (s.depth * 0.5f + 0.30f), midY, oz * 0.6f),
                           new Vector3(0.35f, 1.6f, Mathf.Lerp(3f, 7f, (float)rng.NextDouble())),
                           PanelFor(m, mat, false), false);
                    midY += 2.4f;
                    stats.signs++;
                }
                else
                {
                    // 高带：屋顶广告牌，每栋最多一块
                    if (roofY < 0f) continue;
                    AddBox(tower.transform, "SignRoof",
                           new Vector3(-side * (s.depth * 0.5f + 0.25f), roofY, 0f),
                           new Vector3(0.4f, 3.2f, Mathf.Min(w * 0.8f, 8f)),
                           PanelFor(m, mat, false), false);
                    roofY = -1f;
                    stats.signs++;
                }
            }

            // 第二排盒楼（§5.2.6 手段 A）：补视线空洞，但给几处亮窗与天线，避免远处是"死板"
            if (rng.NextDouble() < 0.5)
            {
                float bx = side * (facade + s.depth + 7f);
                float bh = Mathf.Clamp(h + 6f + (float)rng.NextDouble() * 14f, 35f, 70f);
                AddBox(root, "SecondRow",
                       new Vector3(bx, bh * 0.5f, centerZ),
                       new Vector3(10f, bh, w * 1.1f), m.wallAlt, false);
                stats.secondRow++;
                blockers.Add(new Bounds(new Vector3(bx, bh * 0.5f, centerZ), new Vector3(10f, bh, w * 1.1f)));

                int dots = 2 + rng.Next(3);
                for (int k = 0; k < dots; k++)
                {
                    float dy = Mathf.Lerp(bh * 0.45f, bh * 0.92f, (float)rng.NextDouble());
                    float dz = Mathf.Lerp(-w * 0.4f, w * 0.4f, (float)rng.NextDouble());
                    AddBox(root, "SecondRowWin",
                           new Vector3(bx - side * 5.2f, dy, centerZ + dz),
                           new Vector3(0.06f, 1.2f, 0.8f),
                           (rng.Next(3) == 0) ? m.windowCool : m.windowWarm, false);
                }

                float ah = 4f + (float)rng.NextDouble() * 6f;
                AddBox(root, "SecondRowAntenna",
                       new Vector3(bx, bh + ah * 0.5f, centerZ),
                       new Vector3(0.1f, ah, 0.1f), m.metal, false);
            }
        }

        /// <summary>规则 R7：招牌数量 = 基础值 + 每 24 m 的峰 + 街口加倍。</summary>
        static int SignCount(float z, Settings s, System.Random rng)
        {
            float half = s.streetLength * 0.5f;
            float t = Mathf.Abs(z) / half;                       // 0 中心 1 街口
            float density = 1.2f + 2.6f * t * t;

            // 每 24 m 一个视觉节拍
            float phase = Mathf.Repeat(z + half, 24f) / 24f;
            density += 1.2f * Mathf.Exp(-Mathf.Pow((phase - 0.5f) / 0.22f, 2f));

            int n = Mathf.RoundToInt(density + (float)rng.NextDouble() * 0.8f);
            return Mathf.Clamp(n, 1, 6);
        }

        /// <summary>
        /// 把"选中的霓虹色"映射到同色的广告面板材质（2.5）。
        /// 没有提供面板材质时退回霓虹材质 —— 这样老场景/老调用方不会因为新字段为 null 而变黑。
        /// </summary>
        static Material PanelFor(Materials m, Material neon, bool vertical)
        {
            var set = vertical ? m.signVertical : m.signHorizontal;
            if (set == null || set.Length < 3) return neon;
            if (neon == m.neonPink) return set[0] != null ? set[0] : neon;
            if (neon == m.neonCyan) return set[1] != null ? set[1] : neon;
            if (neon == m.neonAmber) return set[2] != null ? set[2] : neon;
            return neon;
        }

        static Material PickNeon(Materials m, System.Random rng, Material last)
        {
            var pool = new[] { m.neonPink, m.neonCyan, m.neonAmber };
            for (int tries = 0; tries < 6; tries++)
            {
                var pick = pool[rng.Next(pool.Length)];
                if (pick != last) return pick;
            }
            return pool[rng.Next(pool.Length)];
        }

        // ------------------------------------------------------------------
        // 填缝 / 封口 / 天桥
        // ------------------------------------------------------------------
        static void AddFiller(Transform root, Settings s, Materials m, int side, float facade, float z, float gap)
        {
            float x = side * (facade + s.depth * 0.5f);
            AddBox(root, "GapFiller", new Vector3(x, 8f, z),
                   new Vector3(s.depth, 16f, Mathf.Max(0.2f, gap)), m.metal, false);
        }

        static void AddEndCaps(Transform root, Settings s, Materials m, float half)
        {
            for (int dir = -1; dir <= 1; dir += 2)
            {
                float z = dir * (half + 7f);
                AddBox(root, "EndCap", new Vector3(0f, 24f, z),
                       new Vector3(34f, 48f, 10f), m.wallAlt, false);
                // 端头两侧的塔，避免端面像一块平板
                AddBox(root, "EndTowerL", new Vector3(-13f, 30f, z - dir * 6f),
                       new Vector3(10f, 60f, 10f), m.wall, false);
                AddBox(root, "EndTowerR", new Vector3(13f, 26f, z - dir * 6f),
                       new Vector3(10f, 52f, 10f), m.wall, false);
            }
        }

        /// <summary>跨街立交桥（§5.2.7 "抬头的主要结构"）：离地 12 m，带桥墩、护栏、桥底灯管。</summary>
        static void AddOverpass(Transform root, Settings s, Materials m, float z)
        {
            float span = 2f * (s.roadHalfWidth + s.sidewalkWidth) + 5f;   // 约 23.8 m

            const float deckY = 12.0f;      // 桥面中心高度（原来 9.5，抬高 2.5 m）
            const float deckThickness = 1.2f;
            float deckBottom = deckY - deckThickness * 0.5f;             // 11.4
            float deckTop = deckY + deckThickness * 0.5f;                // 12.6

            AddBox(root, "OverpassDeck", new Vector3(0f, deckY, z),
                   new Vector3(span, deckThickness, 9f), m.metal, false);
            AddBox(root, "OverpassRailA", new Vector3(0f, deckTop + 0.45f, z - 4.4f),
                   new Vector3(span, 0.9f, 0.2f), m.wallAlt, false);
            AddBox(root, "OverpassRailB", new Vector3(0f, deckTop + 0.45f, z + 4.4f),
                   new Vector3(span, 0.9f, 0.2f), m.wallAlt, false);

            // 桥墩落在人行道上（带碰撞体，玩家撞得到），高度随桥面自动跟随
            for (int sx = -1; sx <= 1; sx += 2)
                AddBox(root, "Pier", new Vector3(sx * (s.roadHalfWidth + 1.8f), deckBottom * 0.5f, z),
                       new Vector3(1.3f, deckBottom, 1.3f), m.metal, true);

            // 桥底灯管：湿地面会因此出现一条横向亮带（参与平面反射）
            AddBox(root, "OverpassTube", new Vector3(0f, deckBottom - 0.1f, z),
                   new Vector3(span - 5f, 0.16f, 0.5f), m.neonAmber, false);
        }

        /// <summary>细天桥 / 连廊（§5.2.7）：离地 14 m，比立交更轻，制造第二个层次。</summary>
        static void AddCatwalk(Transform root, Settings s, Materials m, float z)
        {
            float span = 2f * (s.roadHalfWidth + s.sidewalkWidth) + 2f;
            AddBox(root, "Catwalk", new Vector3(0f, 14f, z),
                   new Vector3(span, 2.6f, 4f), m.metal, false);
            AddBox(root, "CatwalkTube", new Vector3(0f, 12.6f, z),
                   new Vector3(span - 2f, 0.16f, 0.5f), m.neonCyan, false);
        }

        /// <summary>跨街电缆（§5.2.7）：悬链线，成本几乎为零，但最能"切碎天空"。</summary>
        static void AddCables(Transform root, Settings s, Materials m, System.Random rng, int count)
        {
            float facade = s.roadHalfWidth + s.sidewalkWidth;
            for (int i = 0; i < count; i++)
            {
                float z = Mathf.Lerp(-s.streetLength * 0.42f, s.streetLength * 0.42f, (i + 0.5f) / count);
                float y0 = 12f + (float)rng.NextDouble() * 6f;
                float y1 = 12f + (float)rng.NextDouble() * 6f;
                float sag = 1.2f + (float)rng.NextDouble() * 1.2f;

                var go = new GameObject($"Cable_{i}");
                go.transform.SetParent(root, false);

                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.positionCount = 11;
                lr.widthMultiplier = 0.05f;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.sharedMaterial = m.metal;

                for (int k = 0; k < 11; k++)
                {
                    float t = k / 10f;
                    float x = Mathf.Lerp(-facade, facade, t);
                    float y = Mathf.Lerp(y0, y1, t) - Mathf.Sin(t * Mathf.PI) * sag;
                    lr.SetPosition(k, new Vector3(x, y, z));
                }
            }
        }

        // ------------------------------------------------------------------
        // 生成后校验（§5.2.4：不通过就换 seed）
        // ------------------------------------------------------------------
        static void Validate(Stats stats, Settings s)
        {
            bool ok = true;

            if (stats.lowFraction < 0.2f)
            {
                Debug.LogWarning($"[WeatherStreet] 天际线校验不通过：低谷（<=22m）占比 {stats.lowFraction:P0} < 20%，" +
                                 "天空会被挤掉 —— 考虑换 seed 或降低噪声振幅。");
                ok = false;
            }

            if (stats.landmarks < 2)
            {
                Debug.LogWarning($"[WeatherStreet] 天际线校验不通过：landmark（>=55m）只有 {stats.landmarks} 个，至少要 2 个。");
                ok = false;
            }

            if (stats.maxAdjacentJump > 0.1f && stats.maxAdjacentJump < 8f)
            {
                Debug.LogWarning($"[WeatherStreet] 建筑错落校验不通过：存在 {stats.maxAdjacentJump:F1} m 的台阶（1~7 m 是禁区）。");
                ok = false;
            }

            Debug.Log($"[WeatherStreet] 街区生成完成：{stats.buildings} 栋 / {stats.signs} 块招牌 / {stats.windows} 扇亮窗 / " +
                      $"{stats.secondRow} 栋第二排 / {stats.roofKits} 组屋顶设备 / {stats.props} 件道具；" +
                      $"低谷占比 {stats.lowFraction:P0}、landmark {stats.landmarks} 个、最大相邻高差 {stats.maxAdjacentJump:F1} m、" +
                      $"上方视线覆盖 {stats.upwardCoverage:P0}" +
                      (ok ? "；校验通过。" : "；**有警告**。"));
        }

        // ------------------------------------------------------------------
        // 街道道具（§5.2.7 V8：尺度参照物）与上方视线度量（§5.2.6）
        // ------------------------------------------------------------------
        static void AddProps(Transform root, Settings s, Materials m, System.Random rng, ref Stats stats)
        {
            var propsRoot = new GameObject("Props").transform;
            propsRoot.SetParent(root, false);

            float curb = s.roadHalfWidth + 0.6f;      // 贴着路缘摆放
            for (int side = -1; side <= 1; side += 2)
            {
                for (float z = -s.streetLength * 0.45f; z <= s.streetLength * 0.45f; z += 6.5f)
                {
                    if (rng.NextDouble() < 0.4) continue;                  // 别排太满（§4.9 禁令 10）
                    float x = side * (curb + (float)rng.NextDouble() * 1.9f);
                    float zz = z + ((float)rng.NextDouble() - 0.5f) * 2.5f;

                    // 每个道具一个父节点：随机朝向，避免所有盒子都朝同一方向（"程序生成感"的主要来源）
                    var prop = new GameObject($"Prop_{stats.props:00}");
                    prop.transform.SetParent(propsRoot, false);
                    prop.transform.position = new Vector3(x, 0f, zz);
                    prop.transform.localRotation = Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f);

                    float k = 0.85f + (float)rng.NextDouble() * 0.35f;     // 尺寸抖动 ±20%

                    switch (rng.Next(7))
                    {
                        case 0:   // 垃圾桶
                            AddCylinder(prop.transform, "Bin", new Vector3(0f, 0.5f * k, 0f),
                                        0.55f * k, 1.0f * k, m.metal);
                            break;
                        case 1:   // 消防栓
                            AddCylinder(prop.transform, "Hydrant", new Vector3(0f, 0.35f * k, 0f),
                                        0.24f, 0.7f * k, m.metal);
                            break;
                        case 2:   // 纸箱堆：最容易读出尺度
                            AddBox(prop.transform, "Crate", new Vector3(0f, 0.25f * k, 0f),
                                   new Vector3(0.55f, 0.5f, 0.55f) * k, m.wallAlt, true);
                            AddBox(prop.transform, "Crate", new Vector3(0.12f, 0.7f * k, 0.1f),
                                   new Vector3(0.45f, 0.4f, 0.45f) * k, m.wallAlt, true);
                            break;
                        case 3:   // 自动售货机：自带发光面
                            AddBox(prop.transform, "Vending", new Vector3(0f, 1.0f * k, 0f),
                                   new Vector3(0.75f, 2.0f, 0.9f) * k, m.metal, true);
                            AddBox(prop.transform, "VendingFace", new Vector3(0f, 1.15f * k, -0.47f * k),
                                   new Vector3(0.55f, 1.5f, 0.06f) * k, m.windowCool, false);
                            break;
                        case 4:   // 路障
                            AddBox(prop.transform, "Barrier", new Vector3(0f, 0.45f * k, 0f),
                                   new Vector3(0.35f, 0.9f, 1.3f) * k, m.metal, true);
                            break;
                        case 5:   // 垃圾袋堆：用球体打破"全是盒子"的观感
                            for (int i = 0; i < 3; i++)
                            {
                                var bag = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                                bag.name = "TrashBag";
                                bag.transform.SetParent(prop.transform, false);
                                bag.transform.localPosition = new Vector3(
                                    ((float)rng.NextDouble() - 0.5f) * 0.7f,
                                    0.26f,
                                    ((float)rng.NextDouble() - 0.5f) * 0.7f);
                                bag.transform.localScale = Vector3.one * (0.45f + (float)rng.NextDouble() * 0.25f);
                                bag.GetComponent<MeshRenderer>().sharedMaterial = m.metal;
                                bag.isStatic = true;
                            }
                            break;
                        default:  // 配电箱 + 立管
                            AddBox(prop.transform, "UtilityBox", new Vector3(0f, 0.75f * k, 0f),
                                   new Vector3(0.5f, 1.5f, 0.8f) * k, m.wallAlt, true);
                            AddCylinder(prop.transform, "Pipe", new Vector3(0f, 1.7f, 0.3f),
                                        0.12f, 3.4f, m.metal);
                            break;
                    }
                    stats.props++;
                }
            }
        }

        /// <summary>
        /// 上方视线覆盖：从街道中线每 8 m 取一点，向 30/45/60 度仰角、-45/0/+45 度偏航各打一条射线，
        /// 统计被建筑挡住的概率。这是 §5.2.6 "射线补洞"的度量：覆盖率高 = 抬头不会一片空天。
        /// </summary>
        static float MeasureUpwardCoverage(System.Collections.Generic.List<Bounds> blockers, Settings s)
        {
            if (blockers == null || blockers.Count == 0) return 0f;

            float eye = 1.6f;
            float half = s.streetLength * 0.5f;
            int rays = 0, hits = 0;

            float[] pitches = { 30f, 45f, 60f };
            int[] yaws = { -45, 0, 45 };

            for (float z = -half + 4f; z <= half - 4f; z += 8f)
            {
                Vector3 origin = new Vector3(0f, eye, z);
                for (int pi = 0; pi < pitches.Length; pi++)
                {
                    for (int yi = 0; yi < yaws.Length; yi++)
                    {
                        Vector3 dir = Quaternion.Euler(-pitches[pi], yaws[yi], 0f) * Vector3.forward;
                        var ray = new Ray(origin, dir);
                        rays++;
                        for (int i = 0; i < blockers.Count; i++)
                        {
                            if (blockers[i].IntersectRay(ray)) { hits++; break; }
                        }
                    }
                }
            }
            return rays > 0 ? (float)hits / rays : 0f;
        }

        // ------------------------------------------------------------------
        // 工具
        // ------------------------------------------------------------------
        static GameObject AddCylinder(Transform parent, string name, Vector3 localPos,
                                      float diameter, float height, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            // Cylinder 原型高 2、直径 1：y 缩放要乘 0.5
            go.transform.localScale = new Vector3(diameter, height * 0.5f, diameter);
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
            go.isStatic = true;
            return go;
        }

        static GameObject AddBox(Transform parent, string name, Vector3 localPos, Vector3 size,
                                 Material mat, bool collider = true)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = size;
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
            if (!collider)
            {
                var c = go.GetComponent<Collider>();
                if (c != null) UnityEngine.Object.DestroyImmediate(c);
            }
            go.isStatic = true;
            return go;
        }
    }
}
