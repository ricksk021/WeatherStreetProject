using System.IO;
using UnityEditor;
using UnityEngine;
using WeatherStreet.Rendering;

namespace WeatherStreet.EditorTools
{
    /// <summary>
    /// 招牌广告面板的材质与换料（计划书 2.5，方案 A：程序化假文字，不使用任何字体）。
    ///
    /// 产出 3 色 × 2 版式 = 6 个材质（横招用 H，悬挑竖招用 V）。
    /// 颜色与 §4.3 的三种霓虹色一一对应（洋红/青/琥珀），招牌的颜色轮换规则 R8 不变 ——
    /// 生成器仍然先选"霓虹色"，再映射到同色的面板材质。
    ///
    /// 两个入口，保证"重建"和"不重建"两条路一致：
    ///   - DemoSceneBuilder 重建街道时调用 Ensure 系列并塞进 StreetGenerator.Materials
    ///   - 菜单 ⑤ 直接给当前场景里已有的招牌换材质
    /// </summary>
    public static class SignageSetup
    {
        const string TextureFolder = "Assets/_Project/Textures";
        const string MaterialFolder = "Assets/_Project/Materials";

        /// <summary>与 StreetGenerator 的 PickNeon 顺序一致：0=洋红 1=青 2=琥珀。</summary>
        static readonly string[] ColorKeys = { "Pink", "Cyan", "Amber" };
        static readonly Color[] Colors =
        {
            new Color(1.00f, 0.18f, 0.62f),
            new Color(0.10f, 0.85f, 1.00f),
            new Color(1.00f, 0.62f, 0.12f),
        };

        public static Material[] EnsureHorizontal() => EnsureSet(false);
        public static Material[] EnsureVertical() => EnsureSet(true);

        static Material[] EnsureSet(bool vertical)
        {
            var result = new Material[3];
            for (int i = 0; i < 3; i++) result[i] = EnsureOne(vertical, i);
            return result;
        }

        static Material EnsureOne(bool vertical, int colorIndex)
        {
            var shader = Shader.Find("WeatherStreet/SignPanel");
            if (shader == null)
            {
                Debug.LogError("[WeatherStreet] 找不到 WeatherStreet/SignPanel 着色器，招牌面板没有生成。");
                return null;
            }

            string suffix = vertical ? "V" : "H";
            string texPath = $"{TextureFolder}/Sign_{suffix}_{ColorKeys[colorIndex]}.png";
            string matPath = $"{MaterialFolder}/M_Sign_{ColorKeys[colorIndex]}_{suffix}.mat";

            // ---- 贴图：**每次调用都重生** ----
            // 只做"不存在才生成"的话，改完 ProceduralSignTexture 之后旧 PNG 会一直留在工程里，
            // 表现为"代码改了、画面没变"（这个项目已经踩过好几次类似的坑）。
            // 贴图很小（横招 256x96、竖招 96x256），重生成+重导入的代价可以忽略。
            EnsureFolder(TextureFolder);
            int w = vertical ? 96 : 256;
            int h = vertical ? 256 : 96;
            int seed = 20241213 + colorIndex * 977 + (vertical ? 131 : 17);
            var generated = ProceduralSignTexture.Build(w, h, Colors[colorIndex], seed, vertical);
            File.WriteAllBytes(texPath, generated.EncodeToPNG());
            Object.DestroyImmediate(generated);
            AssetDatabase.ImportAsset(texPath, ImportAssetOptions.ForceUpdate);
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);

            // ---- 材质 ----
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null)
            {
                EnsureFolder(MaterialFolder);
                mat = new Material(shader) { name = Path.GetFileNameWithoutExtension(matPath) };
                AssetDatabase.CreateAsset(mat, matPath);
            }

            // 参数显式写（改 shader 默认值不会更新已存在的材质）
            mat.SetTexture("_MainTex", tex);
            mat.SetColor("_BaseColor", Color.white);      // 颜色已经烘进贴图，这里不再二次染色
            mat.SetFloat("_Intensity", 3.0f);   // 灯箱：底色 0.6 × 3.0 ≈ 1.8，字 ≈ 3.0，和原来霓虹整块 2.4 相当
            mat.SetFloat("_Flicker", 0.08f);
            mat.SetFloat("_Seed", 0.13f + colorIndex * 0.31f + (vertical ? 0.5f : 0f));
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>把当前场景里已有的招牌（名字以 Sign 开头）换成广告面板。幂等。</summary>
        [MenuItem("Tools/WeatherStreet/⑤ 给现有招牌换广告面板（不重建场景）", priority = 5)]
        public static void PatchCurrentScene()
        {
            if (Application.isPlaying)
            {
                EditorUtility.DisplayDialog("请先退出 Play 模式", "换材质要改场景，请在编辑模式下执行。", "知道了");
                return;
            }

            var horizontal = EnsureHorizontal();
            var vertical = EnsureVertical();
            if (horizontal[0] == null || vertical[0] == null) return;

            int swapped = 0, skipped = 0;
            var renderers = Object.FindObjectsOfType<MeshRenderer>(true);
            foreach (var mr in renderers)
            {
                if (mr == null || !mr.gameObject.name.StartsWith("Sign")) continue;

                int colorIndex = ColorIndexOf(mr.sharedMaterial);
                if (colorIndex < 0) { skipped++; continue; }          // 不是霓虹材质的，不动

                bool isVertical = mr.gameObject.name == "SignV";
                var target = (isVertical ? vertical : horizontal)[colorIndex];
                if (target == null) { skipped++; continue; }

                mr.sharedMaterial = target;
                swapped++;
            }

            if (swapped > 0)
            {
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                    UnityEngine.SceneManagement.SceneManager.GetActiveScene());
                AssetDatabase.SaveAssets();
            }

            Debug.Log($"[WeatherStreet] 招牌广告面板：换了 {swapped} 块，跳过 {skipped} 块" +
                      "（跳过的不是霓虹材质的招牌，或场景里没有招牌）。场景已标脏，Ctrl+S 保存后可提交。");
        }

        static int ColorIndexOf(Material mat)
        {
            if (mat == null) return -1;
            string n = mat.name;
            if (n.Contains("Pink")) return 0;
            if (n.Contains("Cyan")) return 1;
            if (n.Contains("Amber")) return 2;
            return -1;
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parentPath = Path.GetDirectoryName(path)?.Replace('\\', '/');
            string leaf = Path.GetFileName(path);
            if (string.IsNullOrEmpty(parentPath) || string.IsNullOrEmpty(leaf)) return;
            EnsureFolder(parentPath);
            AssetDatabase.CreateFolder(parentPath, leaf);
        }
    }
}
