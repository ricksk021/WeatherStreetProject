using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using WeatherStreet.Core;

namespace WeatherStreet.Weather
{
    /// <summary>
    /// 天气系统的心脏：持有状态向量，做平滑收敛，并把派生参数推给 GPU。
    ///
    /// 数据流（答辩时画这张图）：
    ///   按键/面板  ->  Target (WeatherState)
    ///                    | 指数平滑插值（与帧率无关）
    ///                    v
    ///                 Current (WeatherState)
    ///                    | WeatherDerived.Evaluate()
    ///                    v
    ///              Derived (物理量)  ->  Shader 全局变量 / 灯光 / 粒子 / 后处理
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("WeatherStreet/Weather Controller")]
    public class WeatherController : MonoBehaviour
    {
        [Header("预设天气（数字键 1..6 切换）")]
        public WeatherPreset[] presets;
        public int startPreset;

        [Header("过渡")]
        [Tooltip("状态向量的收敛速度（1/s）。越大切得越快，2 左右是「慢慢变天」的观感。")]
        public float responseSpeed = 1.8f;

        [Header("自动循环（用来录延时摄影镜头）")]
        public bool autoCycle;
        public float cycleSeconds = 7f;

        [Header("场景引用（留空会自动按名字查找）")]
        public Light sun;
        public ParticleSystem rainParticles;
        public Volume postVolume;

        [Header("消融开关（A/B 对比，答辩时的「证据」）")]
        [Range(0f, 1f)] public float fogStrength = 1f;
        public bool enableWetness = true;
        public bool enableRain = true;

        [Header("顺带同步 Unity 的环境光（让 URP Lit 的建筑也跟着日夜变）")]
        public bool followAmbient = true;

        // ------------------------------------------------------------------
        // 对外只读状态
        // ------------------------------------------------------------------
        public WeatherState Current => m_Current;
        public WeatherDerived Derived => m_Derived;
        public int PresetIndex => m_PresetIndex;
        public string PresetName =>
            (presets != null && presets.Length > 0) ? presets[Mathf.Clamp(m_PresetIndex, 0, presets.Length - 1)].name : "-";

        /// <summary>面板/脚本直接改目标状态（会平滑过渡过去）。</summary>
        public WeatherState Target
        {
            get => m_Target;
            set => m_Target = value;
        }

        WeatherState m_Current;
        WeatherState m_Target;
        WeatherDerived m_Derived;
        int m_PresetIndex;
        float m_CycleTimer;
        float m_Flash;
        float m_FlashTimer;
        float m_AmbientTimer;
        ColorAdjustments m_ColorAdjustments;

        void Awake()
        {
            // 天空材质是**共享资产**（Assets/_Project/Materials/M_Sky.mat）。
            // 每帧往它上面写颜色，Unity 会在播放结束/保存时把运行状态写回资产 ——
            // 表现为"仓库里的天空默认值随最后一次 Play 变化"，换机器打开就和截图不一样。
            // 所以启动时克隆一份实例，之后只写这份实例（HideFlags.DontSave：不参与保存/打包）。
            var sharedSky = RenderSettings.skybox;
            if (sharedSky != null)
            {
                var skyInstance = new Material(sharedSky) { name = sharedSky.name + " (Runtime)" };
                skyInstance.hideFlags = HideFlags.DontSave;
                RenderSettings.skybox = skyInstance;
            }

            if (presets == null || presets.Length == 0)
                presets = WeatherPresets.CreateDefault();

            if (sun == null)
            {
                sun = RenderSettings.sun;
                if (sun == null)
                {
                    var lights = FindObjectsOfType<Light>();
                    foreach (var l in lights)
                    {
                        if (l.type == LightType.Directional) { sun = l; break; }
                    }
                }
            }

            if (rainParticles == null)
                rainParticles = GetComponentInChildren<ParticleSystem>();
            if (postVolume == null)
                postVolume = FindObjectOfType<Volume>();

            // 后处理的 profile 是共享资产：运行时克隆一份，避免参数覆盖被写回 .asset
            if (postVolume != null && postVolume.profile != null)
            {
                postVolume.profile = Instantiate(postVolume.profile);
                postVolume.profile.TryGet(out m_ColorAdjustments);
            }

            m_PresetIndex = Mathf.Clamp(startPreset, 0, Mathf.Max(0, presets.Length - 1));
            m_Target = presets[m_PresetIndex].state;
            m_Current = m_Target;          // 开局直接到位，避免第一秒画面从"某种中间态"渐入
            m_Derived = WeatherDerived.Evaluate(m_Current);
            m_FlashTimer = 5f;

            Push(m_Derived);
        }

        void Update()
        {
            float dt = Time.deltaTime;

            for (int i = 0; i < presets.Length && i < 9; i++)
            {
                if (LegacyInput.NumberKey(i + 1)) SetPreset(i);
            }

            if (autoCycle)
            {
                m_CycleTimer += dt;
                if (m_CycleTimer >= cycleSeconds)
                {
                    m_CycleTimer = 0f;
                    NextPreset();
                }
            }

            // 指数平滑：t 与帧率无关，60fps 和 144fps 观感一致
            float t = 1f - Mathf.Exp(-Mathf.Max(0.01f, responseSpeed) * dt);
            m_Current = WeatherState.Lerp(m_Current, m_Target, t);

            UpdateLightning(dt);

            m_Derived = WeatherDerived.Evaluate(m_Current);
            Push(m_Derived);
        }

        // ------------------------------------------------------------------
        // 对外接口
        // ------------------------------------------------------------------
        public void SetPreset(int index)
        {
            if (presets == null || presets.Length == 0) return;
            m_PresetIndex = Mathf.Clamp(index, 0, presets.Length - 1);
            m_Target = presets[m_PresetIndex].state;
            m_CycleTimer = 0f;
        }

        public void NextPreset()
        {
            if (presets == null || presets.Length == 0) return;
            SetPreset((m_PresetIndex + 1) % presets.Length);
        }

        /// <summary>跳过过渡，直接到位（录制单帧截图时用）。</summary>
        public void Snap()
        {
            m_Current = m_Target;
            m_Derived = WeatherDerived.Evaluate(m_Current);
            Push(m_Derived);
        }

        // ------------------------------------------------------------------
        // 内部
        // ------------------------------------------------------------------
        void UpdateLightning(float dt)
        {
            m_Flash = Mathf.Max(0f, m_Flash - dt * 4.0f);
            if (m_Current.rain < 0.5f) return;

            m_FlashTimer -= dt;
            if (m_FlashTimer > 0f) return;

            // 雨越大闪得越勤
            m_FlashTimer = Random.Range(5f, 16f) / Mathf.Max(0.2f, m_Current.rain);
            if (Random.value < 0.85f) m_Flash = 1f;
        }

        void Push(in WeatherDerived d)
        {
            // ---- 湿面 / 材质 ----
            Shader.SetGlobalFloat("_WeatherWetness", enableWetness ? d.wetness : 0f);
            Shader.SetGlobalFloat("_WeatherNeon", d.neonBoost);
            Shader.SetGlobalFloat("_WeatherRain", enableRain ? m_Current.rain : 0f);
            Shader.SetGlobalFloat("_WeatherWind", m_Current.wind);

            // ---- 环境光（自己算的半球模型，见 WetSurface.shader）----
            Shader.SetGlobalColor("_WeatherAmbientSky", d.ambientSky);
            Shader.SetGlobalColor("_WeatherAmbientGround", d.ambientGround);

            // ---- 雾 ----
            Shader.SetGlobalFloat("_WeatherFogDensity", d.fogDensity);
            Shader.SetGlobalFloat("_WeatherFogFalloff", d.fogFalloff);
            Shader.SetGlobalFloat("_WeatherFogInscatter", d.fogInscatter);
            Shader.SetGlobalColor("_WeatherFogColor", d.fogColor);
            Shader.SetGlobalFloat("_WeatherFogStrength", fogStrength);
            Shader.SetGlobalFloat("_WeatherVapor", d.vaporDensity);

            // ---- 太阳 ----
            Shader.SetGlobalColor("_WeatherSunColor", d.sunColor);
            Shader.SetGlobalFloat("_WeatherFlash", m_Flash);
            Vector3 toLight = -(Quaternion.Euler(d.sunEuler) * Vector3.forward);
            Shader.SetGlobalVector("_WeatherSunDir", toLight);

            if (sun != null)
            {
                sun.transform.rotation = Quaternion.Euler(d.sunEuler);
                sun.color = d.sunColor;
                sun.intensity = d.sunIntensity * (1f + m_Flash * 8f);
            }

            // ---- 天空：驱动风格化穹顶（Phase 2 · 2.1）----
            var sky = RenderSettings.skybox;
            if (sky != null)
            {
                if (sky.HasProperty("_Exposure"))
                    sky.SetFloat("_Exposure", d.skyExposure);

                if (sky.HasProperty("_ZenithColor"))
                {
                    // 天顶/地平线的亮度必须随白昼缩放：
                    // 正午环境光本身就有 0.5~0.7，再乘个固定系数会超过 1.0，
                    // 经过 tonemap 就变成一片纯白（模式 1 的"恐怖白光"就是这么来的）。
                    // 夜里保持较大系数（美术上需要天空有点亮度），正午压到很低。
                    float skyScale = Mathf.Lerp(1.70f, 0.45f, d.dayFactor);

                    sky.SetColor("_ZenithColor", d.ambientSky * skyScale);
                    sky.SetColor("_HorizonColor", d.fogColor * Mathf.Lerp(1.0f, 0.75f, d.dayFactor));
                    sky.SetColor("_GroundColor", d.ambientGround * 0.5f);
                    // 辉光颜色偏洋红（赛博朋克主色），只掺一点青避免单调
                    sky.SetColor("_GlowColor",
                                 new Color(0.95f, 0.30f, 0.62f) * 0.85f + new Color(0.15f, 0.55f, 0.75f) * 0.15f);
                    // 白天不该有光污染辉光
                    sky.SetFloat("_GlowIntensity", (0.10f + d.neonBoost * 1.30f) * Mathf.Lerp(1.0f, 0.25f, d.dayFactor));
                    sky.SetFloat("_Haze", 0.30f + m_Current.fog * 0.6f);
                }
            }

            // ---- Unity 环境光：让 URP Lit 的建筑/灯杆也跟着日夜变 ----
            // 改 ambient 会触发球谐重算，所以限流到 4Hz
            if (followAmbient)
            {
                m_AmbientTimer += Time.deltaTime;
                if (m_AmbientTimer >= 0.25f)
                {
                    m_AmbientTimer = 0f;
                    RenderSettings.ambientMode = AmbientMode.Flat;
                    RenderSettings.ambientLight = Color.Lerp(d.ambientGround, d.ambientSky, 0.55f);
                }
            }

            // ---- 雨 ---- 粒子发射率直接由状态驱动
            if (rainParticles != null)
            {
                var emission = rainParticles.emission;
                emission.rateOverTime = enableRain ? d.rainRate : 0f;
            }

            // ---- 曝光 ----
            if (m_ColorAdjustments != null)
                m_ColorAdjustments.postExposure.Override(d.postExposure + m_Flash * 1.5f);
        }
    }
}
