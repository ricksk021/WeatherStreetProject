using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using WeatherStreet.Rendering;

namespace WeatherStreet.EditorTools
{
    /// <summary>
    /// 全息广告的生成（计划书 2.6）。
    ///
    /// 与路灯光晕同样的分工：生成逻辑只写一份，既能被 DemoSceneBuilder 重建场景时调用，
    /// 也能用菜单单独补到当前场景（不用重建整条街）。
    /// 数量按计划书 §5.2.7 / §10：全息 **≤ 2 个**，多了立刻变噪音。
    /// </summary>
    public static class HoloSignSetup
    {
        const string TextureFolder = "Assets/_Project/Textures";
        const string TexturePath = TextureFolder + "/M_HoloAd.png";
        const string MaterialPath = "Assets/_Project/Materials/M_HoloSign.mat";
        const string RootName = "Holograms";

        /// <summary>生成/取回假广告贴图（程序化，无字体依赖）。</summary>
        public static Texture2D EnsureTexture()
        {
            var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(TexturePath);
            if (existing == null)
            {
                EnsureFolder(TextureFolder);
                var tex = ProceduralAdTexture.Build();
                File.WriteAllBytes(TexturePath, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(TexturePath, ImportAssetOptions.ForceUpdate);

                // 导入设置：必须 Repeat（全息要竖向无缝滚动）
                if (AssetImporter.GetAtPath(TexturePath) is TextureImporter importer)
                {
                    importer.wrapMode = TextureWrapMode.Repeat;
                    importer.filterMode = FilterMode.Bilinear;
                    importer.SaveAndReimport();
                }
                existing = AssetDatabase.LoadAssetAtPath<Texture2D>(TexturePath);
            }
            return existing;
        }

        public static Material EnsureMaterial()
        {
            var shader = Shader.Find("WeatherStreet/HoloSign");
            if (shader == null)
            {
                Debug.LogError("[WeatherStreet] 找不到 WeatherStreet/HoloSign 着色器，全息广告没有生成。");
                return null;
            }

            var mat = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (mat == null)
            {
                mat = new Material(shader) { name = "M_HoloSign" };
                AssetDatabase.CreateAsset(mat, MaterialPath);
            }

            // 参数显式写一遍：改 shader 里的默认值不会更新已存在的材质
            mat.SetTexture("_MainTex", EnsureTexture());
            mat.SetColor("_ColorA", new Color(0.10f, 0.85f, 1.00f));
            mat.SetColor("_ColorB", new Color(1.00f, 0.18f, 0.62f));
            mat.SetFloat("_Intensity", 2.6f);
            mat.SetFloat("_ScrollSpeed", 0.055f);
            mat.SetFloat("_Glitch", 0.35f);
            mat.SetFloat("_ScanlineDensity", 110f);
            mat.SetFloat("_AlphaClip", 0.30f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>
        /// 在给定父节点下布置 2 块全息。位置按 §5.2.2 S3：约 2×3 m，悬空。
        /// 面片默认朝向 ±Z（默认 Quad 就躺在 XY 平面），正好垂直于街道行走方向。
        /// </summary>
        public static GameObject BuildInto(Transform parent, float roadHalfWidth, float zNear, float zFar)
        {
            var material = EnsureMaterial();
            if (material == null) return null;

            var root = new GameObject(RootName);
            if (parent != null) root.transform.SetParent(parent, false);

            // 两块：一块在街心偏左、一块偏右；高度 3 m，底面离地 3 m（不挡第一人称视线的同时抬头能看到）
            AddQuad(root.transform, "Holo_A", new Vector3(-roadHalfWidth * 0.42f, 4.6f, zNear),
                    new Vector3(2.6f, 3.2f, 1f), material);
            AddQuad(root.transform, "Holo_B", new Vector3(roadHalfWidth * 0.42f, 4.6f, zFar),
                    new Vector3(2.6f, 3.2f, 1f), material);

            return root;
        }

        static void AddQuad(Transform parent, string name, Vector3 worldPos, Vector3 size, Material material)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.position = worldPos;
            go.transform.localScale = size;

            // 面片自带碰撞体会挡路，去掉
            var collider = go.GetComponent<Collider>();
            if (collider != null) Object.DestroyImmediate(collider);

            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            // 计划书 §5.2.7：全息不投影，避免把湿地面弄脏
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        /// <summary>当前场景里已经有 Holograms 就删掉重建（幂等）。</summary>
        public static void ReplaceInScene(Transform parent, float roadHalfWidth, float zNear, float zFar)
        {
            var old = GameObject.Find(RootName);
            if (old != null) Object.DestroyImmediate(old);
            BuildInto(parent, roadHalfWidth, zNear, zFar);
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

        [MenuItem("Tools/WeatherStreet/④ 添加全息广告（不重建场景）", priority = 4)]
        public static void AddToCurrentScene()
        {
            if (Application.isPlaying)
            {
                EditorUtility.DisplayDialog("请先退出 Play 模式", "添加全息要改场景，请在编辑模式下执行。", "知道了");
                return;
            }

            // 找演示场景的根：优先挂到 WeatherStreet_Demo 下，让层级干净
            Transform parent = null;
            var demoRoot = GameObject.Find("WeatherStreet_Demo");
            if (demoRoot != null) parent = demoRoot.transform;

            ReplaceInScene(parent, 6f, -12f, 16f);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            AssetDatabase.SaveAssets();

            Debug.Log("[WeatherStreet] 已添加 2 块全息广告（§5.2.7 规定 ≤2 个）。场景已标脏，Ctrl+S 保存后可提交。");
        }
    }
}
