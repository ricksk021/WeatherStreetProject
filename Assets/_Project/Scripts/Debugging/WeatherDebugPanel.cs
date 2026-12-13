using System.IO;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using WeatherStreet.Core;
using WeatherStreet.Rendering;
using WeatherStreet.Weather;

namespace WeatherStreet.Debugging
{
    /// <summary>
    /// 运行时调参面板（IMGUI，零资源依赖）。
    ///
    /// 它有两个用途：
    /// 1. 开发期：实时拖参数找画面，不用反复进 Play 模式。
    /// 2. 答辩期：这就是"消融实验"的操作台 —— 一键关掉湿面 / 雾 / 雨 / 反射，
    ///    把"去掉某一层之后画面变成什么样"当场演示出来。
    ///
    /// 注意：内容比一屏高，所以整块包在 ScrollView 里；「消融」放在预设之后，
    /// 保证打开面板就能看到反射开关与调试开关。
    /// </summary>
    [AddComponentMenu("WeatherStreet/Weather Debug Panel")]
    public class WeatherDebugPanel : MonoBehaviour
    {
        public WeatherController controller;
        public PlanarReflectionRenderer reflection;
        [Tooltip("风格化后处理（2.3/2.4）。留空则运行时自动从 URP Renderer Data 上查找")]
        public StylizedPostFeature post;
        public bool visible = false;
        [Tooltip("面板宽度")]
        public float width = 360f;

        bool m_ShowReflectionTexture;
        Vector2 m_Scroll;

        void Awake()
        {
            if (controller == null) controller = FindObjectOfType<WeatherController>();
            if (reflection == null) reflection = FindObjectOfType<PlanarReflectionRenderer>();
            if (post == null) post = FindRendererFeature<StylizedPostFeature>();
        }

        /// <summary>
        /// Renderer Feature 挂在 URP Renderer Data 资产上，不在场景里，FindObjectOfType 找不到；
        /// 这里扫一遍已加载的 Renderer Data，再翻它公开的 rendererFeatures 列表（不用反射）。
        /// </summary>
        public static T FindRendererFeature<T>() where T : ScriptableRendererFeature
        {
            var datas = Resources.FindObjectsOfTypeAll<ScriptableRendererData>();
            for (int i = 0; i < datas.Length; i++)
            {
                var data = datas[i];
                if (data == null || data.rendererFeatures == null) continue;
                for (int j = 0; j < data.rendererFeatures.Count; j++)
                {
                    if (data.rendererFeatures[j] is T feature) return feature;
                }
            }
            return null;
        }

        void Update()
        {
            if (LegacyInput.TogglePanel) SetVisible(!visible);
            if (LegacyInput.CaptureFrame) CaptureScreenshot();
        }

        /// <summary>
        /// F9：把当前画面存成 PNG，用于 2.9 色板校准的**量化统计**。
        /// 存到工程外的 F:\ComputerGraphicsProject\Captures（不进仓库、不会被 Unity 导入）。
        /// 为什么要这个：色板占比（§4.3 的 70/15/6/6/3）靠肉眼估是估不准的，
        /// 存成图再用脚本统计才有据可依。
        /// </summary>
        static void CaptureScreenshot()
        {
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "../../Captures"));
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"frame_{System.DateTime.Now:yyyyMMdd_HHmmss}.png");
            ScreenCapture.CaptureScreenshot(file);
            Debug.Log($"[WeatherStreet] 已截图：{file}");
        }

        /// <summary>面板可见时释放鼠标（要拖滑杆），隐藏时重新锁定（第一人称要看视角）。</summary>
        public void SetVisible(bool value)
        {
            visible = value;
            Cursor.lockState = value ? CursorLockMode.None : CursorLockMode.Locked;
            Cursor.visible = value;
        }

        void OnGUI()
        {
            if (!visible || controller == null) return;

            var presets = controller.presets;
            var target = controller.Target;
            float fps = Time.smoothDeltaTime > 0f ? 1f / Time.smoothDeltaTime : 0f;

            GUILayout.BeginArea(new Rect(10f, 10f, width, Screen.height - 20f), GUI.skin.box);
            m_Scroll = GUILayout.BeginScrollView(m_Scroll, false, true);

            GUILayout.Label($"<b>WeatherStreet · 参数化天气渲染</b>  {fps:F0} fps", RichLabel());
            GUILayout.Label($"当前：{controller.PresetName}    时刻 {target.hour:F1}h", GUI.skin.label);
            GUILayout.Space(4f);

            // ---------------- 预设 ----------------
            GUILayout.Label("<b>预设（数字键 1-6）</b>", RichLabel());
            for (int row = 0; row < presets.Length; row += 2)
            {
                GUILayout.BeginHorizontal();
                for (int col = 0; col < 2 && row + col < presets.Length; col++)
                {
                    int index = row + col;
                    string text = (index == controller.PresetIndex) ? $"▸ {presets[index].name}" : presets[index].name;
                    if (GUILayout.Button(text, GUILayout.Height(24f))) controller.SetPreset(index);
                }
                GUILayout.EndHorizontal();
            }

            bool auto = GUILayout.Toggle(controller.autoCycle, " 自动循环（延时摄影）");
            if (auto != controller.autoCycle) controller.autoCycle = auto;
            if (GUILayout.Button("立即到位（跳过过渡 / 方便截单帧）")) controller.Snap();

            GUILayout.Space(8f);

            // ---------------- 消融 / 渲染层开关 ----------------
            GUILayout.Label("<b>消融实验（去掉某一层看效果）</b>", RichLabel());
            controller.fogStrength = Slider("雾强度 fogStrength", controller.fogStrength);
            controller.enableWetness = GUILayout.Toggle(controller.enableWetness, " 湿面材质");
            controller.enableRain = GUILayout.Toggle(controller.enableRain, " 雨粒子");

            if (reflection != null)
            {
                bool reflOn = reflection.strength > 0.5f;
                bool newReflOn = GUILayout.Toggle(reflOn, " 平面反射（§5.1）");
                if (newReflOn != reflOn) reflection.strength = newReflOn ? 1f : 0f;
                reflection.strength = Slider("反射强度 reflection", reflection.strength);

                m_ShowReflectionTexture = GUILayout.Toggle(m_ShowReflectionTexture, " 裸看反射贴图（调试 → 右上角）");
                if (m_ShowReflectionTexture && reflection.ReflectionTexture != null)
                    GUILayout.Label("   ↓ 右上角就是镜像相机渲出的原始 RT", GUI.skin.label);
            }
            else
            {
                GUILayout.Label("（场景里没有 PlanarReflectionRenderer）", GUI.skin.label);
            }

            GUILayout.Space(8f);

            // ---------------- 风格化后处理（2.3 + 2.4）----------------
            GUILayout.Label("<b>风格化后处理（2.3 LUT / 2.4 色差·颗粒·暗角）</b>", RichLabel());
            if (post == null) post = FindRendererFeature<StylizedPostFeature>();
            if (post == null)
            {
                GUILayout.Label("（没找到 StylizedPostFeature：Tools > WeatherStreet > ③ 安装）", GUI.skin.label);
            }
            else
            {
                bool postOn = post.enable;
                bool newPostOn = GUILayout.Toggle(postOn, " 启用（消融开关）");
                if (newPostOn != postOn) post.enable = newPostOn;

                post.tonemap = Slider("色调映射 ACES tonemap", post.tonemap);
                post.lutBlend = Slider("LUT 混合 lutBlend", post.lutBlend);
                post.grade.contrast = SliderRange("  对比 contrast", post.grade.contrast, -0.5f, 0.5f);
                post.grade.saturation = SliderRange("  饱和 saturation", post.grade.saturation, -0.6f, 0.6f);
                post.grade.exposure = SliderRange("  曝光 exposure (EV)", post.grade.exposure, -1f, 1f);
                post.grade.lift = SliderRange("  抬暗部 lift", post.grade.lift, -0.2f, 0.5f);
                post.grade.shadowsTeal = SliderRange("  暗部偏青 shadowsTeal", post.grade.shadowsTeal, -0.5f, 1f);
                post.grade.highlightsWarm = SliderRange("  高光偏暖 highlightsWarm", post.grade.highlightsWarm, -0.5f, 1f);
                if (GUILayout.Button("LUT 参数归零（看直通 vs 调色）"))
                {
                    post.grade = new StylizedColorGrade.Params();
                    post.lutBlend = 1f;
                }

                GUILayout.Label("<b>  2.4 单项（0 = 关闭）</b>", RichLabel());
                post.chroma = SliderRange("  色差 chroma", post.chroma, 0f, 0.4f);
                post.grain = SliderRange("  颗粒 grain", post.grain, 0f, 0.08f);
                post.vignette = Slider("  暗角 vignette", post.vignette);
                post.vignetteStart = Slider("  暗角起点 vignetteStart", post.vignetteStart);
            }

            GUILayout.Space(8f);

            // ---------------- 状态向量 ----------------
            GUILayout.Label("<b>状态向量（平滑过渡到这个值）</b>", RichLabel());
            target.rain = Slider("降雨强度 rain", target.rain);
            target.wetness = Slider("地面湿度 wetness", target.wetness);
            target.fog = Slider("雾浓度 fog", target.fog);
            target.cloud = Slider("云量 cloud", target.cloud);
            target.neon = Slider("霓虹 neon", target.neon);
            target.wind = Slider("风力 wind", target.wind);
            target.hour = GUILayout.HorizontalSlider(target.hour, 0f, 24f);
            GUILayout.Label($"时刻 hour = {target.hour:F1}", GUI.skin.label);

            controller.Target = target;

            GUILayout.Space(8f);

            // ---------------- 派生量（只读，解释"状态->物理量"的映射）----------------
            var d = controller.Derived;
            GUILayout.Label("<b>派生量（只读）</b>", RichLabel());
            GUILayout.Label($"日因子 {d.dayFactor:F2}   曝光 {d.postExposure:F2} EV", GUI.skin.label);
            GUILayout.Label($"雾密度 {d.fogDensity * 1000f:F1} ×1e-3 /m   高度衰减 {d.fogFalloff:F3}", GUI.skin.label);
            GUILayout.Label($"湿面粗糙度 {1f - d.smoothnessWet:F2}   反照率 ×{d.albedoDarken:F2}", GUI.skin.label);
            GUILayout.Label($"雨粒子 {d.rainRate:F0} /s", GUI.skin.label);

            GUILayout.Space(8f);
            GUILayout.Label("WASD 走 / 鼠标看 / Esc 锁鼠标 / F1 面板 / F9 截图（色彩校准用）", GUI.skin.label);

            GUILayout.EndScrollView();
            GUILayout.EndArea();

            // 调试：必须在 EndArea 之后画，否则会被面板区域裁掉
            if (m_ShowReflectionTexture && reflection != null && reflection.ReflectionTexture != null)
            {
                var tex = reflection.ReflectionTexture;
                float w = Screen.width * 0.32f;
                float h = w * tex.height / Mathf.Max(1, tex.width);
                GUI.DrawTexture(new Rect(Screen.width - w - 12f, 12f, w, h), tex, ScaleMode.ScaleToFit, false);
            }
        }

        static GUIStyle s_Rich;
        static GUIStyle RichLabel()
        {
            if (s_Rich == null) s_Rich = new GUIStyle(GUI.skin.label) { richText = true };
            return s_Rich;
        }

        static float Slider(string label, float value)
        {
            GUILayout.Label($"{label} = {value:F2}", GUI.skin.label);
            return GUILayout.HorizontalSlider(value, 0f, 1f);
        }

        /// <summary>任意区间的滑杆（调色参数有正负、区间也不在 0~1）。</summary>
        static float SliderRange(string label, float value, float min, float max)
        {
            GUILayout.Label($"{label} = {value:F2}", GUI.skin.label);
            return Mathf.Clamp(GUILayout.HorizontalSlider(value, min, max), min, max);
        }
    }
}
