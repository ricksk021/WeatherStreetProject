using UnityEngine;

namespace WeatherStreet.Weather
{
    /// <summary>
    /// 派生参数表：把 7 维天气状态翻译成渲染管线真正吃的物理量。
    ///
    /// 这个结构体是答辩里的"公式页"：它说明我们不是随手调滑杆，
    /// 而是定义了一组有物理含义、可解释、可演化的映射关系：
    ///   状态向量 s  --f(s)-->  {太阳辐照, 雾密度, 粗糙度, 粒子发射率, 曝光 ...}
    /// 想改画面观感，改 f(s) 的系数即可，不用动 shader。
    /// </summary>
    public struct WeatherDerived
    {
        /// <summary>白昼因子 0..1（0 = 深夜，1 = 正午）。由 hour 决定的太阳高度角近似。</summary>
        public float dayFactor;

        public float sunIntensity;
        public Color sunColor;
        public Vector3 sunEuler;

        public Color ambientSky;
        public Color ambientGround;

        /// <summary>雾的消光系数，单位 1/m。0.002 约等于能见度 1.5km，0.05 约等于 60m。</summary>
        public float fogDensity;
        /// <summary>雾的指数高度衰减率，单位 1/m。越大雾越贴地。</summary>
        public float fogFalloff;
        /// <summary>太阳前向散射（地平线光晕）强度 0..1。</summary>
        public float fogInscatter;
        public Color fogColor;

        /// <summary>
        /// 贴地水汽：地面处（y=0）的密度（1/m），尺度高度固定 0.5 m（§4.7）。
        /// 雨停之后地面还在蒸发，所以它比雾更依赖 wetness、并且下雨时要收敛（雨会打散水汽层）。
        /// </summary>
        public float vaporDensity;

        public float wetness;
        public float smoothnessWet;
        public float albedoDarken;

        /// <summary>雨丝粒子发射率，个/秒。</summary>
        public float rainRate;
        public float neonBoost;

        public float skyExposure;
        public float postExposure;

        public static WeatherDerived Evaluate(in WeatherState s)
        {
            var d = new WeatherDerived();

            // ---------------------------------------------------------------
            // 1. 白昼因子：把时刻映射成太阳高度角的粗略正弦近似
            //    日出 5.5 点、日落 18.5 点，正午太阳最高。
            // ---------------------------------------------------------------
            float hour01 = Mathf.InverseLerp(5.5f, 18.5f, s.hour);
            d.dayFactor = Mathf.Clamp01(Mathf.Sin(hour01 * Mathf.PI));

            float day = d.dayFactor;
            float clear = 1f - 0.75f * s.cloud;   // 云量削弱直射光

            // ---------------------------------------------------------------
            // 2. 直射光：强度随太阳高度变化；色温从暖橙（低角）到近白（正午）；
            //    夜间切换成偏蓝的"月光"，并且用 SmoothStep 混合，避免黄昏跳变。
            // ---------------------------------------------------------------
            d.sunIntensity = Mathf.Lerp(0.06f, 1.70f, day) * clear;

            Color warm = new Color(1.00f, 0.42f, 0.20f);
            Color noon = new Color(1.00f, 0.96f, 0.90f);
            Color moon = new Color(0.42f, 0.52f, 0.85f);
            Color dayColor = Color.Lerp(warm, noon, Mathf.SmoothStep(0f, 1f, day));
            d.sunColor = Color.Lerp(moon, dayColor, Mathf.SmoothStep(0f, 0.15f, day));

            Vector3 sunEulerSun = new Vector3(Mathf.Lerp(-6f, 75f, day),
                                              Mathf.Lerp(100f, 260f, hour01),
                                              0f);
            Vector3 sunEulerMoon = new Vector3(42f, 215f, 0f);
            d.sunEuler = Vector3.Lerp(sunEulerMoon, sunEulerSun, Mathf.SmoothStep(0f, 0.15f, day));

            // ---------------------------------------------------------------
            // 3. 环境光：自己算一个半球环境项，而不是依赖 Unity 的 ambient probe。
            //    好处：可以随天气连续变化，且不用每帧 DynamicGI.UpdateEnvironment()（很贵）。
            //    云量高时天空光更"灰、更亮"（阴天的漫射天光）。
            // ---------------------------------------------------------------
            Color nightSky = new Color(0.020f, 0.028f, 0.055f);
            Color daySky = new Color(0.42f, 0.53f, 0.72f) * Mathf.Lerp(1.0f, 1.25f, s.cloud);
            d.ambientSky = Color.Lerp(nightSky, daySky, day);

            // 夜间霓虹会把整条街的环境光染成洋红色（城市光污染的真实观感）
            Color neonSpill = new Color(0.90f, 0.30f, 0.55f) * (s.neon * 0.10f);
            d.ambientSky += neonSpill;

            Color nightGround = new Color(0.010f, 0.012f, 0.018f);
            Color dayGround = new Color(0.16f, 0.16f, 0.17f);
            d.ambientGround = Color.Lerp(nightGround, dayGround, day) + neonSpill * 0.6f;

            // ---------------------------------------------------------------
            // 4. 雾：密度用幂次映射，让低端（晴天）更干净、高端更极端。
            //    低端下限抬到 0.0045/m（可见度约 200 m）—— 计划书 §4.7 要求"常驻轻霾"：
            //    即使晴天也要有霾，否则画面会显得"太干净"，和赛博朋克的气质冲突。
            // ---------------------------------------------------------------
            d.fogDensity = Mathf.Lerp(0.0045f, 0.050f, Mathf.Pow(Mathf.Clamp01(s.fog), 1.25f));
            d.fogFalloff = Mathf.Lerp(0.020f, 0.180f, s.fog);
            d.fogInscatter = Mathf.Lerp(0.10f, 1.00f, s.fog);

            Color fogNight = new Color(0.030f, 0.038f, 0.060f) + neonSpill;
            Color fogDay = new Color(0.60f, 0.64f, 0.70f);
            d.fogColor = Color.Lerp(fogNight, fogDay, day);

            // 贴地水汽（§4.7）：湿地面蒸发出来的、离地 0.5 m 内的那一层。
            // 峰值 0.35/m 对应视线穿过整层约 tau≈0.18（薄雾级），正下雨时被雨打散、只剩 40%。
            float wetnessForVapor = Mathf.Clamp01(s.wetness);
            float rainScatter = Mathf.Lerp(1f, 0.4f, Mathf.Clamp01(s.rain));
            d.vaporDensity = 0.35f * wetnessForVapor * rainScatter * Mathf.Lerp(1f, 0.65f, day);

            // ---------------------------------------------------------------
            // 5. 湿面：孔隙材质的吸水变暗（Jensen 1999 的简化版）+
            //    水膜让微观粗糙度迅速下降 —— 这两个是"湿"的视觉本质，比加反射更重要
            // ---------------------------------------------------------------
            d.wetness = Mathf.Clamp01(s.wetness);
            d.smoothnessWet = Mathf.Lerp(0.10f, 0.93f, d.wetness);
            d.albedoDarken = Mathf.Lerp(1.00f, 0.62f, d.wetness);

            // ---------------------------------------------------------------
            // 6. 粒子与灯光
            // ---------------------------------------------------------------
            d.rainRate = s.rain * 9000f;
            d.neonBoost = s.neon;

            // ---------------------------------------------------------------
            // 7. 曝光：夜间手动抬曝光（"眼睛适应暗环境"），这是夜景能看清的关键
            // ---------------------------------------------------------------
            d.skyExposure = Mathf.Lerp(0.12f, 1.00f, day) * Mathf.Lerp(1.0f, 0.75f, s.cloud);
            d.postExposure = Mathf.Lerp(1.60f, -0.10f, day);

            return d;
        }
    }
}
