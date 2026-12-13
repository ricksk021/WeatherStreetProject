using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using WeatherStreet.Rendering;

namespace WeatherStreet.EditorTools
{
    /// <summary>
    /// 路灯光晕的生成与补挂。
    ///
    /// 为什么单独一个文件：光晕要在两个地方产生 ——
    ///   1. `DemoSceneBuilder` 重建整条街时（否则重建一次光晕就没了）；
    ///   2. "只给现有路灯补光晕"菜单（不重建场景就能验证，也就不用再吃一次 5 万行的场景 diff）。
    /// 两边必须生成一模一样的东西，所以实现只留这一份。
    /// </summary>
    public static class LampGlowSetup
    {
        const string MaterialFolder = "Assets/_Project/Materials";
        const string MaterialPath = MaterialFolder + "/M_LampGlow.mat";
        const string LampsRootName = "StreetLamps";
        const string GlowName = "Glow";

        /// <summary>取/建路灯光晕材质，并把参数显式写一遍（改 shader 默认值不会更新已存在的材质）。</summary>
        public static Material EnsureMaterial()
        {
            var shader = Shader.Find("WeatherStreet/LampGlow");
            if (shader == null)
            {
                Debug.LogError("[WeatherStreet] 找不到 WeatherStreet/LampGlow 着色器，路灯光晕没有生成。");
                return null;
            }

            var mat = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (mat == null)
            {
                mat = new Material(shader) { name = "M_LampGlow" };
                if (!AssetDatabase.IsValidFolder(MaterialFolder))
                    AssetDatabase.CreateFolder("Assets/_Project", "Materials");
                AssetDatabase.CreateAsset(mat, MaterialPath);
            }

            mat.SetColor("_Color", new Color(1.0f, 0.80f, 0.55f));
            mat.SetFloat("_Intensity", 3.0f);
            mat.SetFloat("_Fade", 1f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>
        /// 在灯头上挂一个光晕面片。幂等：已经有 Glow 就复用（只更新位置与材质）。
        /// </summary>
        public static GameObject AttachTo(Transform lampRoot, Vector3 localPos, Material material)
        {
            if (lampRoot == null || material == null) return null;

            Transform existing = lampRoot.Find(GlowName);
            GameObject glow = existing != null ? existing.gameObject : null;

            if (glow == null)
            {
                glow = GameObject.CreatePrimitive(PrimitiveType.Quad);
                glow.name = GlowName;
                glow.transform.SetParent(lampRoot, false);

                // 面片自带的碰撞体会变成一堵看不见的墙，必须去掉
                var collider = glow.GetComponent<Collider>();
                if (collider != null) Object.DestroyImmediate(collider);

                var mr = glow.GetComponent<MeshRenderer>();
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;

                if (glow.GetComponent<LampGlow>() == null) glow.AddComponent<LampGlow>();
            }

            glow.GetComponent<MeshRenderer>().sharedMaterial = material;
            glow.transform.localPosition = localPos;
            glow.transform.localScale = Vector3.one;   // 运行时由 LampGlow 按距离改写
            glow.layer = lampRoot.gameObject.layer;
            return glow;
        }

        [MenuItem("Tools/WeatherStreet/② 只给现有路灯补光晕（不重建场景）", priority = 2)]
        public static void PatchCurrentScene()
        {
            if (Application.isPlaying)
            {
                EditorUtility.DisplayDialog("请先退出 Play 模式", "补光晕要改场景，请在编辑模式下执行。", "知道了");
                return;
            }

            var lampsRoot = GameObject.Find(LampsRootName);
            if (lampsRoot == null)
            {
                EditorUtility.DisplayDialog("找不到路灯",
                    "场景里没有名为 " + LampsRootName + " 的物体。\n\n" +
                    "请先用 Tools > WeatherStreet > ① 一键搭建演示场景 生成街道。", "知道了");
                return;
            }

            var material = EnsureMaterial();
            if (material == null) return;

            int created = 0, reused = 0;
            foreach (Transform lamp in lampsRoot.transform)
            {
                bool hadGlow = lamp.Find(GlowName) != null;

                // 光晕放在灯头位置（灯头是 lamp 的子物体，localPosition 已包含朝向马路的偏移）
                Transform head = lamp.Find("Head");
                Vector3 localPos = head != null ? head.localPosition : new Vector3(0f, 4.66f, 0f);

                if (AttachTo(lamp, localPos, material) == null) continue;
                if (hadGlow) reused++; else created++;
            }

            EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
            AssetDatabase.SaveAssets();

            Debug.Log($"[WeatherStreet] 路灯光晕已补：新建 {created} 个，复用 {reused} 个（共 {created + reused} 盏）。" +
                      "场景已标脏，Ctrl+S 保存后可提交；直接 Play 就能看效果。");
        }
    }
}
