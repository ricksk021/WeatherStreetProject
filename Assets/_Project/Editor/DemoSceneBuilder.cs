using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using WeatherStreet.Character;
using WeatherStreet.Debugging;
using WeatherStreet.Rendering;
using WeatherStreet.Weather;

namespace WeatherStreet.EditorTools
{
    /// <summary>
    /// 一键生成演示场景：整条街都是代码搭出来的灰盒（greybox），零素材依赖，
    /// 打开工程就能跑、能看，换成正式模型时只替换几何体即可。
    ///
    /// 为什么这么设计：三周的大作业里，最容易被"找素材/搭场景"吃掉一半时间。
    /// 先用代码生成一个能看、能调参、能录屏的灰盒世界，把渲染管线打通，
    /// 之后所有时间都可以花在 shader 上 —— 这是这个骨架最重要的价值。
    /// </summary>
    public static class DemoSceneBuilder
    {
        const string ProjectFolder = "Assets/_Project";
        const string MaterialFolder = ProjectFolder + "/Materials";
        const string SceneFolder = ProjectFolder + "/Scenes";
        const string ScenePath = SceneFolder + "/Demo.unity";

        static bool s_Interactive = true;

        [MenuItem("Tools/WeatherStreet/① 一键搭建演示场景（灰盒街道）", priority = 1)]
        public static void BuildDemoScene()
        {
            s_Interactive = true;
            BuildInternal();
        }

        /// <summary>命令行 / CI 入口：跳过所有对话框，供 Unity -executeMethod 调用。</summary>
        public static void BuildDemoSceneBatch()
        {
            s_Interactive = false;
            BuildInternal();
        }

        static void BuildInternal()
        {
            if (GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset == null)
            {
                if (s_Interactive)
                    EditorUtility.DisplayDialog("还没切换到 URP",
                        "这个工程当前的渲染管线不是 URP（Universal Render Pipeline）。\n\n" +
                        "请先：Edit > Project Settings > Graphics > Scriptable Render Pipeline Settings 里选一个 URP Asset。",
                        "知道了");
                else
                    Debug.LogError("[WeatherStreet] 当前工程没有指派 URP Asset，场景无法生成。");
                return;
            }

            if (s_Interactive && !EditorUtility.DisplayDialog("重建演示场景",
                    "会在当前打开的工程里新建一个场景，并覆盖：\n" + ScenePath +
                    "\n\n场景里所有物体都是脚本生成的，重复执行会重建一遍。继续？", "开始", "取消"))
                return;

            EnsureFolder(MaterialFolder);
            EnsureFolder(SceneFolder);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // 关掉 Unity 自带的雾：我们用自己的全屏雾 pass，避免两套雾叠加
            RenderSettings.fog = false;

            // ================= 风格化穹顶天空（Phase 2 · 2.1）=================
            // 这里只给初始值；运行时的颜色由 WeatherController 按天气派生量每帧推送。
            Shader skyShader = Shader.Find("WeatherStreet/StylizedSky");
            if (skyShader == null)
            {
                Debug.LogWarning("[WeatherStreet] 找不到 WeatherStreet/StylizedSky，天空保持默认。");
            }
            else
            {
                var skyMat = CreateMaterialAsset("M_Sky", skyShader);
                skyMat.SetColor("_ZenithColor", new Color(0.020f, 0.025f, 0.045f));
                skyMat.SetColor("_HorizonColor", new Color(0.100f, 0.080f, 0.120f));
                skyMat.SetColor("_GroundColor", new Color(0.010f, 0.010f, 0.015f));
                skyMat.SetColor("_GlowColor", new Color(0.950f, 0.350f, 0.550f));
                skyMat.SetFloat("_GlowIntensity", 0.80f);
                skyMat.SetFloat("_Haze", 0.50f);
                skyMat.SetFloat("_Exposure", 1.00f);
                EditorUtility.SetDirty(skyMat);
                RenderSettings.skybox = skyMat;
            }

            var root = new GameObject("WeatherStreet_Demo");

            // ================= 材质 =================
            Shader wetShader = Shader.Find("WeatherStreet/WetSurface");
            Shader neonShader = Shader.Find("WeatherStreet/NeonSign");
            Shader litShader = Shader.Find("Universal Render Pipeline/Lit");

            if (wetShader == null || neonShader == null)
            {
                Debug.LogError("[WeatherStreet] 找不到 WeatherStreet/WetSurface 或 WeatherStreet/NeonSign 这两个 shader，" +
                               "请确认 Assets/_Project/Shaders 下的 .shader 文件已导入且没有编译错误。");
                return;
            }

            Material roadMat = MakeWetMaterial("M_Road_Wet", wetShader,
                new Color(0.095f, 0.095f, 0.105f), 0.10f, 0.94f, 0.30f);
            Material sidewalkMat = MakeWetMaterial("M_Sidewalk_Wet", wetShader,
                new Color(0.28f, 0.28f, 0.30f), 0.16f, 0.86f, 0.20f);
            Material buildingMat = MakeLitMaterial("M_Building", litShader, new Color(0.14f, 0.14f, 0.155f), 0.25f);
            Material buildingMat2 = MakeLitMaterial("M_Building2", litShader, new Color(0.20f, 0.19f, 0.19f), 0.2f);
            Material poleMat = MakeLitMaterial("M_Metal", litShader, new Color(0.055f, 0.055f, 0.06f), 0.65f);
            Material lampMat = MakeEmissiveMaterial("M_LampHead", litShader, new Color(1.0f, 0.82f, 0.55f), 3.0f);
            Material neonPink = MakeNeonMaterial("M_Neon_Pink", neonShader, new Color(1.0f, 0.16f, 0.62f), 2.4f, 0.3f);
            Material neonCyan = MakeNeonMaterial("M_Neon_Cyan", neonShader, new Color(0.15f, 0.82f, 1.0f), 2.2f, 1.7f);
            Material neonAmber = MakeNeonMaterial("M_Neon_Amber", neonShader, new Color(1.0f, 0.55f, 0.10f), 2.0f, 3.1f);

            // ================= 路面 =================
            const float roadWidth = 12f;
            const float streetLength = 90f;

            var road = Box(root.transform, "Road", new Vector3(0f, -0.1f, 0f),
                           new Vector3(roadWidth, 0.2f, streetLength), roadMat);
            road.isStatic = true;

            // 人行道
            Box(root.transform, "Sidewalk_L", new Vector3(-(roadWidth * 0.5f + 1.6f), 0.06f, 0f),
                new Vector3(3.2f, 0.28f, streetLength), sidewalkMat).isStatic = true;
            Box(root.transform, "Sidewalk_R", new Vector3(roadWidth * 0.5f + 1.6f, 0.06f, 0f),
                new Vector3(3.2f, 0.28f, streetLength), sidewalkMat).isStatic = true;

            // 路缘石
            Box(root.transform, "Curb_L", new Vector3(-(roadWidth * 0.5f + 0.1f), 0.11f, 0f),
                new Vector3(0.2f, 0.34f, streetLength), sidewalkMat).isStatic = true;
            Box(root.transform, "Curb_R", new Vector3(roadWidth * 0.5f + 0.1f, 0.11f, 0f),
                new Vector3(0.2f, 0.34f, streetLength), sidewalkMat).isStatic = true;

            // ================= 两侧建筑（程序化模块化街区，§5.2）=================
            // 全部逻辑在 StreetGenerator：天际线噪声包络 + 模块拼接 10 条规则
            // + 招牌密度函数 + 第二排补洞 + 两端封口与跨街天桥。
            Material corniceMat = MakeLitMaterial("M_Cornice", litShader, new Color(0.10f, 0.10f, 0.12f), 0.35f);
            Material windowWarm = MakeEmissiveMaterial("M_Window_Warm", litShader, new Color(1.00f, 0.72f, 0.42f), 1.8f);
            Material windowCool = MakeEmissiveMaterial("M_Window_Cool", litShader, new Color(0.45f, 0.85f, 1.00f), 1.4f);

            var streetSettings = new StreetGenerator.Settings
            {
                roadHalfWidth = roadWidth * 0.5f,
                sidewalkWidth = 3.2f,
                streetLength = streetLength - 4f,
                seed = 20241212,
                depth = 8f,
                groundFloor = 4.5f,
                floorHeight = 4f,
                cornice = 0.6f,
                minHeight = 15f,
                maxHeight = 45f,
                landmarkHeight = 60f,
                gapMin = 0.4f,
                gapMax = 1.2f,
                windowFloors = 6,
            };
            var streetMaterials = new StreetGenerator.Materials
            {
                wall = buildingMat,
                wallAlt = buildingMat2,
                metal = poleMat,
                cornice = corniceMat,
                neonPink = neonPink,
                neonCyan = neonCyan,
                neonAmber = neonAmber,
                windowWarm = windowWarm,
                windowCool = windowCool,
            };
            StreetGenerator.Build(root.transform, streetSettings, streetMaterials);

            // ================= 路灯 =================
            var lampsRoot = new GameObject("StreetLamps").transform;
            lampsRoot.SetParent(root.transform, false);

            // 路灯光晕材质（方案 A：让灯头在屏幕上不小于 N 像素，消除远处的子像素闪烁）
            Material glowMat = LampGlowSetup.EnsureMaterial();

            for (float z = -streetLength * 0.5f + 8f; z <= streetLength * 0.5f - 8f; z += 15f)
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    float baseX = side * (roadWidth * 0.5f + 1.0f);
                    var lamp = new GameObject($"Lamp_{side}_{z:F0}");
                    lamp.transform.SetParent(lampsRoot, false);
                    lamp.transform.position = new Vector3(baseX, 0f, z);

                    // 灯杆
                    var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    pole.name = "Pole";
                    pole.transform.SetParent(lamp.transform, false);
                    pole.transform.localPosition = new Vector3(0f, 2.4f, 0f);
                    pole.transform.localScale = new Vector3(0.13f, 2.4f, 0.13f);
                    pole.GetComponent<MeshRenderer>().sharedMaterial = poleMat;
                    pole.isStatic = true;

                    // 灯臂朝向马路中间
                    var arm = Box(lamp.transform, "Arm", new Vector3(-side * 1.0f, 4.75f, 0f),
                                  new Vector3(2.1f, 0.1f, 0.1f), poleMat);
                    arm.isStatic = true;

                    // 灯头
                    var head = Box(lamp.transform, "Head", new Vector3(-side * 2.0f, 4.66f, 0f),
                                   new Vector3(0.55f, 0.16f, 0.7f), lampMat);
                    head.isStatic = true;

                    // 路灯光晕：始终朝向相机、屏幕上保持 ≥4 像素（治"远处路灯忽明忽暗"）
                    LampGlowSetup.AttachTo(lamp.transform, new Vector3(-side * 2.0f, 4.66f, 0f), glowMat);

                    AddPointLight(lamp.transform, "LampLight",
                        new Vector3(-side * 2.0f, 4.4f, 0f),
                        new Color(1.0f, 0.80f, 0.55f), 6.5f, 18f, false);
                }
            }

            // ================= 太阳 =================
            var sunGO = new GameObject("Sun");
            var sun = sunGO.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.85f;
            sun.intensity = 1.2f;
            sunGO.transform.rotation = Quaternion.Euler(40f, 200f, 0f);
            sunGO.transform.SetParent(root.transform, true);
            RenderSettings.sun = sun;

            // ================= 玩家（第一人称，无可见模型）=================
            // 计划书 D2 / §5.3：不做角色模型，只保留 CharacterController 负责碰撞
            var player = new GameObject("Player");
            player.tag = "Player";
            // 放到 IgnoreRaycast 层：避免反射/镜头射线撞到角色自己
            int ignoreRaycast = LayerMask.NameToLayer("Ignore Raycast");
            if (ignoreRaycast >= 0) player.layer = ignoreRaycast;
            player.transform.position = new Vector3(0f, 0.05f, -streetLength * 0.5f + 12f);

            var controller = player.AddComponent<CharacterController>();
            controller.height = 1.8f;
            controller.radius = 0.33f;
            controller.center = new Vector3(0f, 0.9f, 0f);
            controller.slopeLimit = 50f;
            controller.stepOffset = 0.35f;

            // ================= 相机（第一人称）=================
            var camGO = new GameObject("PlayerCamera");
            camGO.tag = "MainCamera";
            var cam = camGO.AddComponent<Camera>();
            cam.fieldOfView = 62f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 400f;
            cam.allowHDR = true;
            camGO.transform.position = player.transform.position + Vector3.up * 1.60f;
            camGO.transform.SetParent(root.transform, true);
            camGO.AddComponent<AudioListener>();

            var camData = cam.GetUniversalAdditionalCameraData();
            camData.renderPostProcessing = true;
            // 用 SMAA 而不是 FXAA：远处只有 1~2 像素的自发光路灯，FXAA 会随亚像素位置
            // 反复把它抹掉/保留，表现为"远处路灯忽明忽暗"；SMAA 对细小高光稳定得多。
            camData.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;

            var fpCamera = camGO.AddComponent<FirstPersonCamera>();
            fpCamera.follow = player.transform;
            fpCamera.eyeHeight = 1.60f;
            fpCamera.fieldOfView = 62f;
            fpCamera.minPitch = -60f;
            fpCamera.maxPitch = 80f;

            var walker = player.AddComponent<FirstPersonWalker>();
            walker.yawSource = camGO.transform;
            walker.moveSpeed = 1.3f;
            fpCamera.walker = walker;

            // ================= 平面反射（§5.1 P0）=================
            var reflGO = new GameObject("PlanarReflection");
            reflGO.transform.SetParent(root.transform, false);
            var reflection = reflGO.AddComponent<PlanarReflectionRenderer>();
            reflection.sourceCamera = cam;
            reflection.planeHeight = 0f;
            reflection.resolutionScale = 0.5f;
            reflection.strength = 1f;

            // ================= 雨 =================
            var rainGO = new GameObject("Rain");
            rainGO.transform.SetParent(camGO.transform, false);
            rainGO.transform.localPosition = new Vector3(0f, 9f, 0f);

            var ps = rainGO.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.startLifetime = 1.5f;
            main.startSpeed = 0f;
            main.startSize = 0.025f;
            main.startColor = new Color(0.75f, 0.80f, 0.88f, 0.35f);
            main.maxParticles = 20000;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.prewarm = true;

            var emission = ps.emission;
            emission.rateOverTime = 3000f;

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(28f, 2f, 28f);

            // 用一个恒定向下的速度场，保证雨是"落下来"而不是向四面八方喷
            var velocity = ps.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.x = 1.2f;
            velocity.y = -16f;
            velocity.z = 0f;

            var psr = rainGO.GetComponent<ParticleSystemRenderer>();
            // 注意：API 里这个枚举叫 Stretch（Inspector 上显示为 "Stretched Billboard"）
            psr.renderMode = ParticleSystemRenderMode.Stretch;
            psr.lengthScale = 2.4f;
            psr.velocityScale = 0.09f;

            Shader particleShader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (particleShader != null)
            {
                // 注意：材质必须存成资产，否则保存场景后引用丢失（重启工程雨就变粉了）
                var rainMat = CreateMaterialAsset("M_Rain", particleShader);
                if (rainMat.HasProperty("_BaseColor")) rainMat.SetColor("_BaseColor", new Color(0.80f, 0.85f, 0.95f, 0.45f));
                if (rainMat.HasProperty("_Surface")) rainMat.SetFloat("_Surface", 1f);                      // 1 = Transparent
                if (rainMat.HasProperty("_Blend")) rainMat.SetFloat("_Blend", 0f);                         // 0 = Alpha
                if (rainMat.HasProperty("_SrcBlend")) rainMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                if (rainMat.HasProperty("_DstBlend")) rainMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                if (rainMat.HasProperty("_ZWrite")) rainMat.SetFloat("_ZWrite", 0f);
                rainMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                rainMat.renderQueue = (int)RenderQueue.Transparent;
                EditorUtility.SetDirty(rainMat);
                psr.sharedMaterial = rainMat;
            }

            // ================= 后处理 =================
            var volumeGO = new GameObject("PostProcessVolume");
            volumeGO.transform.SetParent(root.transform, false);
            var volume = volumeGO.AddComponent<Volume>();
            volume.isGlobal = true;

            var profilePath = MaterialFolder + "/DemoVolumeProfile.asset";
            if (AssetDatabase.LoadAssetAtPath<VolumeProfile>(profilePath) != null)
                AssetDatabase.DeleteAsset(profilePath);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.name = "DemoVolumeProfile";
            AssetDatabase.CreateAsset(profile, profilePath);

            // 注意：这里**不再添加 URP 自带的 Bloom**（Phase 2 · 2.2 改用自写的 StylizedBloomFeature）。
            // 两套 Bloom 同时开会导致双重泛光、画面糊掉。
            // 自写 Bloom 需要手动挂一次：选中 URP Renderer Data → Add Renderer Feature → Weather Stylized Bloom。

            var colorAdjust = profile.Add<ColorAdjustments>(true);
            colorAdjust.postExposure.Override(0f);
            colorAdjust.contrast.Override(12f);
            colorAdjust.saturation.Override(8f);

            var tonemapping = profile.Add<Tonemapping>(true);
            tonemapping.mode.Override(TonemappingMode.ACES);

            var vignette = profile.Add<Vignette>(true);
            vignette.intensity.Override(0.26f);
            vignette.smoothness.Override(0.45f);

            volume.profile = profile;

            // ================= 天气控制器 =================
            var weather = root.AddComponent<WeatherController>();
            weather.presets = WeatherPresets.CreateDefault();
            weather.startPreset = 0;
            weather.sun = sun;
            weather.rainParticles = ps;
            weather.postVolume = volume;

            var panel = root.AddComponent<WeatherDebugPanel>();
            panel.controller = weather;
            panel.reflection = reflection;
            panel.visible = false;   // 开局是游戏模式，F1 才开面板
            reflection.weather = weather;

            // ================= 雾 Renderer Feature =================
            TryInstallFogFeature();

            // ================= 保存 =================
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Debug.Log($"[WeatherStreet] 演示场景已生成：{ScenePath}。按 Play，用数字键 1-6 切换天气，F1 打开调参面板。");
            Selection.activeObject = root;
        }

        // ------------------------------------------------------------------
        // 工具函数
        // ------------------------------------------------------------------
        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
            string leaf = Path.GetFileName(path);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(leaf)) return;
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, leaf);
        }

        static GameObject Box(Transform parent, string name, Vector3 localCenter, Vector3 size, Material material)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            // 必须用 localPosition：父物体（如路灯）本身就在世界某处，
            // 若用 position 会把局部偏移当成世界坐标，导致灯臂/灯头全堆到原点附近。
            go.transform.localPosition = localCenter;
            go.transform.localScale = size;
            go.GetComponent<MeshRenderer>().sharedMaterial = material;
            return go;
        }

        static void AddPointLight(Transform parent, string name, Vector3 localPos, Color color, float intensity, float range, bool shadows)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            light.shadows = shadows ? LightShadows.Soft : LightShadows.None;
            // 附加光太贵，路灯/霓虹不投射阴影
        }

        static Material MakeWetMaterial(string name, Shader shader, Color baseColor,
                                        float smoothnessDry, float smoothnessWet, float detail)
        {
            var mat = CreateMaterialAsset(name, shader);
            mat.SetColor("_BaseColor", baseColor);
            mat.SetFloat("_SmoothnessDry", smoothnessDry);
            mat.SetFloat("_SmoothnessWet", smoothnessWet);
            mat.SetFloat("_DetailStrength", detail);
            // 涟漪与反射参数直接写进材质。
            // 注意：改 shader 里的默认值不会更新已存在的材质，所以这里必须显式设置。
            mat.SetFloat("_RippleScale", 3.2f);
            mat.SetFloat("_RippleStrength", 0.7f);
            mat.SetFloat("_ReflectionStrength", 1f);
            mat.SetFloat("_ReflectionDistort", 0.03f);
            mat.SetFloat("_ReflectionFlipY", 0f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        static Material MakeLitMaterial(string name, Shader shader, Color baseColor, float smoothness)
        {
            var mat = CreateMaterialAsset(name, shader);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseColor);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        static Material MakeEmissiveMaterial(string name, Shader shader, Color color, float intensity)
        {
            var mat = CreateMaterialAsset(name, shader);
            mat.EnableKeyword("_EMISSION");
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", color * intensity);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        static Material MakeNeonMaterial(string name, Shader shader, Color color, float intensity, float seed)
        {
            var mat = CreateMaterialAsset(name, shader);
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Intensity", intensity);
            mat.SetFloat("_Seed", seed);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        static Material CreateMaterialAsset(string name, Shader shader)
        {
            string path = MaterialFolder + "/" + name + ".mat";
            if (AssetDatabase.LoadAssetAtPath<Material>(path) != null) AssetDatabase.DeleteAsset(path);
            var mat = new Material(shader) { name = name };
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        /// <summary>
        /// 把 WeatherFogFeature 挂到当前 URP Asset 的 Renderer Data 上。
        /// URP 没有公开的 API 做这件事，所以用 SerializedObject 改序列化字段；
        /// 失败就打印手动操作步骤，不影响其它功能。
        /// </summary>
        static void TryInstallFogFeature()
        {
            try
            {
                var rp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                if (rp == null) return;

                var rpSO = new SerializedObject(rp);
                var rendererList = rpSO.FindProperty("m_RendererDataList");
                if (rendererList == null || rendererList.arraySize == 0)
                {
                    LogManualFogSteps("找不到 Renderer Data 列表");
                    return;
                }

                var rendererData = rendererList.GetArrayElementAtIndex(0).objectReferenceValue as ScriptableRendererData;
                if (rendererData == null)
                {
                    LogManualFogSteps("Renderer Data 为空");
                    return;
                }

                var dataSO = new SerializedObject(rendererData);
                var features = dataSO.FindProperty("m_RendererFeatures");
                if (features == null)
                {
                    LogManualFogSteps("找不到 m_RendererFeatures 字段");
                    return;
                }

                for (int i = 0; i < features.arraySize; i++)
                {
                    if (features.GetArrayElementAtIndex(i).objectReferenceValue is WeatherFogFeature)
                    {
                        Debug.Log("[WeatherStreet] 雾 Renderer Feature 已经装好了，跳过。");
                        return;
                    }
                }

                var feature = ScriptableObject.CreateInstance<WeatherFogFeature>();
                feature.name = "WeatherFog";
                AssetDatabase.AddObjectToAsset(feature, rendererData);
                AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(rendererData));

                dataSO.Update();
                features = dataSO.FindProperty("m_RendererFeatures");
                int index = features.arraySize;
                features.arraySize = index + 1;
                features.GetArrayElementAtIndex(index).objectReferenceValue = feature;
                dataSO.ApplyModifiedPropertiesWithoutUndo();

                EditorUtility.SetDirty(rendererData);
                AssetDatabase.SaveAssets();

                Debug.Log("[WeatherStreet] 已自动把 WeatherFog 挂到 URP Renderer 上。");
            }
            catch (System.Exception e)
            {
                LogManualFogSteps(e.Message);
            }
        }

        static void LogManualFogSteps(string reason)
        {
            Debug.LogWarning(
                "[WeatherStreet] 没能自动安装雾效 Renderer Feature（" + reason + "）。\n" +
                "手动安装（30 秒）：\n" +
                "  1. 在 Project 窗口选中你的 URP Renderer Data 资产\n" +
                "     （一般在 Assets/Settings/ 下，名字类似 UniversalRenderPipelineAsset_Renderer）\n" +
                "  2. Inspector 底部点 Add Renderer Feature\n" +
                "  3. 选 Weather Fog Feature\n" +
                "没装它的话，其它一切正常，只是没有全屏雾。");
        }
    }
}
