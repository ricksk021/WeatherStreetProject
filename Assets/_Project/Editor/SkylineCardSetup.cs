using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using WeatherStreet.Rendering;

namespace WeatherStreet.EditorTools
{
    /// <summary>
    /// 远景城市剪影板的生成（计划书 2.10 / §5.2.6 手段 B）。
    ///
    /// 三条硬约束（§10）：不写深度、不受光、不投影；另外还要**不参与平面反射** ——
    /// 做法是把它放到 Skyline 层（工程里已把第 8 层命名为 Skyline），
    /// PlanarReflectionRenderer 会把该层从反射相机的 cullingMask 里剔掉。
    ///
    /// 形状用程序生成的"弧形条带"（§5.2.6 原文就是弧形 quad）：
    /// 正面在局部原点，向两侧与后方弯过去，比一块平板更像背景。
    /// </summary>
    public static class SkylineCardSetup
    {
        /// <summary>与 TagManager 里第 8 层 "Skyline" 对应。</summary>
        public const int SkylineLayer = 8;

        const string TextureFolder = "Assets/_Project/Textures";
        const string MeshFolder = "Assets/_Project/Meshes";
        const string MaterialPath = "Assets/_Project/Materials/M_SkylineCard.mat";
        const string MeshPath = MeshFolder + "/SkylineArc.asset";
        const string TexturePath = TextureFolder + "/M_SkylineSilhouette.png";
        const string RootName = "SkylineCards";

        // 弧形参数：半径 220 m、张角 110°、高 80 m
        const float ArcRadius = 220f;
        const float ArcDegrees = 110f;
        const float ArcHeight = 80f;
        const int ArcSegments = 24;

        public static Texture2D EnsureTexture()
        {
            EnsureFolder(TextureFolder);
            var tex = ProceduralSkylineTexture.Build();
            File.WriteAllBytes(TexturePath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(TexturePath, ImportAssetOptions.ForceUpdate);

            if (AssetImporter.GetAtPath(TexturePath) is TextureImporter importer)
            {
                bool dirty = false;
                if (!importer.alphaIsTransparency) { importer.alphaIsTransparency = true; dirty = true; }
                if (importer.mipmapEnabled) { importer.mipmapEnabled = false; dirty = true; }   // 剪影板不需要 mip，避免边缘发灰
                if (importer.wrapMode != TextureWrapMode.Clamp) { importer.wrapMode = TextureWrapMode.Clamp; dirty = true; }
                if (importer.filterMode != FilterMode.Bilinear) { importer.filterMode = FilterMode.Bilinear; dirty = true; }
                if (dirty) importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(TexturePath);
        }

        public static Material EnsureMaterial()
        {
            var shader = Shader.Find("WeatherStreet/SkylineCard");
            if (shader == null)
            {
                Debug.LogError("[WeatherStreet] 找不到 WeatherStreet/SkylineCard 着色器，剪影板没有生成。");
                return null;
            }

            var mat = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (mat == null)
            {
                mat = new Material(shader) { name = "M_SkylineCard" };
                AssetDatabase.CreateAsset(mat, MaterialPath);
            }
            mat.SetTexture("_MainTex", EnsureTexture());
            mat.SetColor("_Color", new Color(0.020f, 0.025f, 0.040f));   // 很暗的冷色：靠雾把它提亮
            mat.SetFloat("_Opacity", 1f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        public static Mesh EnsureMesh()
        {
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(MeshPath);
            if (existing != null) return existing;

            EnsureFolder(MeshFolder);
            var mesh = BuildArcMesh(ArcRadius, ArcDegrees, ArcHeight, ArcSegments);
            mesh.name = "SkylineArc";
            AssetDatabase.CreateAsset(mesh, MeshPath);
            return AssetDatabase.LoadAssetAtPath<Mesh>(MeshPath);
        }

        /// <summary>
        /// 弧形条带：正面在局部原点（局部 z=0），向 ±x 与 +z 方向弯过去。
        /// 顶点按 (t, 0/1) 铺 UV，横向刚好铺满一张剪影贴图。
        /// </summary>
        static Mesh BuildArcMesh(float radius, float degrees, float height, int segments)
        {
            var verts = new Vector3[(segments + 1) * 2];
            var uvs = new Vector2[(segments + 1) * 2];
            var tris = new int[segments * 6];

            for (int i = 0; i <= segments; i++)
            {
                float t = i / (float)segments;
                float a = Mathf.Lerp(-degrees * 0.5f, degrees * 0.5f, t) * Mathf.Deg2Rad;
                // 圆心在 (0, *, +radius)：正面点 x=0,z=0；越往两边越往 +z 退
                var bottom = new Vector3(Mathf.Sin(a) * radius, 0f, radius - Mathf.Cos(a) * radius);
                verts[i * 2] = bottom;
                verts[i * 2 + 1] = bottom + Vector3.up * height;
                uvs[i * 2] = new Vector2(t, 0f);
                uvs[i * 2 + 1] = new Vector2(t, 1f);
            }

            for (int i = 0; i < segments; i++)
            {
                int b = i * 2;
                tris[i * 6 + 0] = b;
                tris[i * 6 + 1] = b + 1;
                tris[i * 6 + 2] = b + 2;
                tris[i * 6 + 3] = b + 2;
                tris[i * 6 + 4] = b + 1;
                tris[i * 6 + 5] = b + 3;
            }

            var mesh = new Mesh();
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>街道两端各放一块。zFront 是剪影板正面到原点的距离。</summary>
        public static GameObject BuildInto(Transform parent, float zFront)
        {
            var material = EnsureMaterial();
            var mesh = EnsureMesh();
            if (material == null || mesh == null) return null;

            var root = new GameObject(RootName);
            if (parent != null) root.transform.SetParent(parent, false);
            root.layer = SkylineLayer;

            AddCard(root.transform, "Skyline_ZPlus", new Vector3(0f, 0f, zFront), Quaternion.identity, mesh, material);
            AddCard(root.transform, "Skyline_ZMinus", new Vector3(0f, 0f, -zFront), Quaternion.Euler(0f, 180f, 0f), mesh, material);

            return root;
        }

        static void AddCard(Transform parent, string name, Vector3 position, Quaternion rotation,
                            Mesh mesh, Material material)
        {
            var go = new GameObject(name);
            go.layer = SkylineLayer;
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(position, rotation);

            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            mr.shadowCastingMode = ShadowCastingMode.Off;   // §10：不投影
            mr.receiveShadows = false;                       // §10：不受光（unlit shader，也就不用收阴影）
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        [MenuItem("Tools/WeatherStreet/⑦ 添加远景剪影板（不重建场景）", priority = 7)]
        public static void AddToCurrentScene()
        {
            if (Application.isPlaying)
            {
                EditorUtility.DisplayDialog("请先退出 Play 模式", "添加剪影板要改场景，请在编辑模式下执行。", "知道了");
                return;
            }

            var old = GameObject.Find(RootName);
            if (old != null) Object.DestroyImmediate(old);

            Transform parent = null;
            var demoRoot = GameObject.Find("WeatherStreet_Demo");
            if (demoRoot != null) parent = demoRoot.transform;

            BuildInto(parent, 215f);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            AssetDatabase.SaveAssets();

            Debug.Log("[WeatherStreet] 已添加 2 块远景剪影板（215 m，Skyline 层：不参与平面反射、不投影）。" +
                      "场景已标脏，Ctrl+S 保存后可提交。");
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
