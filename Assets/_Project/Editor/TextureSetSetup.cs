using UnityEditor;
using UnityEngine;

namespace WeatherStreet.EditorTools
{
    /// <summary>
    /// 材质贴图接入（计划书 2.7）：ambientCG 的 CC0 沥青 / 混凝土，triplanar 采样。
    ///
    /// 为什么必须在这里改导入设置：
    ///   法线贴图如果按默认的 sRGB 颜色导入，会被当成颜色数据做 gamma 解码，光照直接是错的；
    ///   粗糙度是线性数据，也不能走 sRGB。这两条只能靠 TextureImporter 设，无法在 shader 里补救。
    ///
    /// 亮度归一（_TextureTint）：
    ///   贴图不能直接乘到 _BaseColor 上（两张图均值 0.47 / 0.72，画面对不上），
    ///   所以按 1/均值 归一 —— 这样 _TextureStrength 从 0 到 1 只增加细节、不改整体亮度，
    ///   做消融对比（"开/关贴图"）时才有意义。
    /// </summary>
    public static class TextureSetSetup
    {
        const string ThirdPartyRoot = "Assets/ThirdParty/ambientCG";
        const string MaterialFolder = "Assets/_Project/Materials";

        enum TextureKind { Color, Normal, Linear }

        public static void ApplyToMaterials(Material road, Material sidewalk)
        {
            // 均值是用离线脚本量出来的（Asphalt 0.471 / Concrete 0.723），见提交说明
            Apply(road, "Asphalt031", "Asphalt031_1K-JPG", 3.5f, 1f / 0.471f);
            Apply(sidewalk, "Concrete034", "Concrete034_1K-JPG", 4.5f, 1f / 0.723f);
        }

        static void Apply(Material mat, string folder, string prefix, float tiling, float tint)
        {
            if (mat == null) return;

            var albedo = EnsureTexture(folder, prefix + "_Color", TextureKind.Color);
            var normal = EnsureTexture(folder, prefix + "_NormalGL", TextureKind.Normal);
            var roughness = EnsureTexture(folder, prefix + "_Roughness", TextureKind.Linear);

            mat.SetTexture("_BaseMap", albedo);
            mat.SetTexture("_NormalMap", normal);
            mat.SetTexture("_RoughnessMap", roughness);
            mat.SetFloat("_Tiling", tiling);
            mat.SetFloat("_TextureStrength", 1f);
            mat.SetFloat("_TextureTint", tint);
            EditorUtility.SetDirty(mat);
        }

        static Texture2D EnsureTexture(string folder, string fileName, TextureKind kind)
        {
            string path = $"{ThirdPartyRoot}/{folder}/{fileName}.jpg";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex == null)
            {
                Debug.LogError($"[WeatherStreet] 找不到贴图 {path}");
                return null;
            }

            if (AssetImporter.GetAtPath(path) is TextureImporter importer)
            {
                bool dirty = false;

                var wantType = kind == TextureKind.Normal
                    ? TextureImporterType.NormalMap
                    : TextureImporterType.Default;
                if (importer.textureType != wantType) { importer.textureType = wantType; dirty = true; }

                bool wantSrgb = kind == TextureKind.Color;     // 法线 / 粗糙度是线性数据
                if (importer.sRGBTexture != wantSrgb) { importer.sRGBTexture = wantSrgb; dirty = true; }

                if (importer.wrapMode != TextureWrapMode.Repeat) { importer.wrapMode = TextureWrapMode.Repeat; dirty = true; }
                if (!importer.mipmapEnabled) { importer.mipmapEnabled = true; dirty = true; }

                if (dirty) importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        [MenuItem("Tools/WeatherStreet/⑥ 接入材质贴图（沥青 / 混凝土，不重建场景）", priority = 6)]
        public static void ApplyToSceneMaterials()
        {
            var road = AssetDatabase.LoadAssetAtPath<Material>(MaterialFolder + "/M_Road_Wet.mat");
            var sidewalk = AssetDatabase.LoadAssetAtPath<Material>(MaterialFolder + "/M_Sidewalk_Wet.mat");
            if (road == null || sidewalk == null)
            {
                EditorUtility.DisplayDialog("找不到湿面材质",
                    "需要先跑一次 Tools > WeatherStreet > ① 生成场景（会产出 M_Road_Wet / M_Sidewalk_Wet）。", "知道了");
                return;
            }

            ApplyToMaterials(road, sidewalk);
            AssetDatabase.SaveAssets();
            Debug.Log("[WeatherStreet] 湿面材质已接入 ambientCG 贴图（triplanar）。场景不用改，直接 Play 就能看；" +
                      "面板里把 fogStrength 或天气切到雨天对比最明显。");
        }
    }
}
