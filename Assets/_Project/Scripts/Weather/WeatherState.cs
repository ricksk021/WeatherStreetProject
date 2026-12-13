using System;
using UnityEngine;

namespace WeatherStreet.Weather
{
    /// <summary>
    /// 天气状态向量 —— 整个项目唯一的"真相来源"（single source of truth）。
    ///
    /// 设计要点（答辩时要讲的核心思想）：
    /// 不要写"三个按钮对应三套后处理"，而要写"一个 7 维状态向量，所有材质/雾/灯光/粒子参数
    /// 都由它经 WeatherDerived 派生"。这样切换天气 = 在向量空间里做插值，过渡天然连续，
    /// 而且可以外推出预设之外的任意天气（比如"雨从 0.3 慢慢加到 1"）。
    /// </summary>
    [Serializable]
    public struct WeatherState
    {
        [Tooltip("降雨强度 0..1：驱动雨丝数量、地面涟漪强度、闪电频率")]
        [Range(0f, 1f)] public float rain;

        [Tooltip("地面/材质湿度 0..1：驱动反照率变暗、粗糙度下降、水膜菲涅尔")]
        [Range(0f, 1f)] public float wetness;

        [Tooltip("雾浓度 0..1：驱动雾密度、体积光强度")]
        [Range(0f, 1f)] public float fog;

        [Tooltip("云量 0..1：削弱太阳直射、抬升环境光")]
        [Range(0f, 1f)] public float cloud;

        [Tooltip("霓虹/夜間人造光 0..1：驱动自发光强度与雾的夜間染色")]
        [Range(0f, 1f)] public float neon;

        [Tooltip("风力 0..1：雨丝倾角、雾的噪声漂移速度")]
        [Range(0f, 1f)] public float wind;

        [Tooltip("一天中的时刻 0..24：驱动太阳方位、色温、曝光")]
        [Range(0f, 24f)] public float hour;

        public static WeatherState Lerp(in WeatherState a, in WeatherState b, float t)
        {
            t = Mathf.Clamp01(t);
            return new WeatherState
            {
                rain = Mathf.Lerp(a.rain, b.rain, t),
                wetness = Mathf.Lerp(a.wetness, b.wetness, t),
                fog = Mathf.Lerp(a.fog, b.fog, t),
                cloud = Mathf.Lerp(a.cloud, b.cloud, t),
                neon = Mathf.Lerp(a.neon, b.neon, t),
                wind = Mathf.Lerp(a.wind, b.wind, t),
                // hour 是周期量：用最短弧插值，避免从 23 点切到 1 点时"绕一整天"
                hour = Mathf.Repeat(a.hour + Mathf.DeltaAngle(a.hour * 15f, b.hour * 15f) / 15f * t, 24f),
            };
        }

        /// <summary>粗略的"两个天气差多少"，用于判断过渡是否结束（做演示字幕、自动循环时有用）。</summary>
        public static float Distance(in WeatherState a, in WeatherState b)
        {
            return Mathf.Abs(a.rain - b.rain)
                 + Mathf.Abs(a.wetness - b.wetness)
                 + Mathf.Abs(a.fog - b.fog)
                 + Mathf.Abs(a.cloud - b.cloud)
                 + Mathf.Abs(a.neon - b.neon)
                 + Mathf.Abs(a.wind - b.wind)
                 + Mathf.Abs(Mathf.DeltaAngle(a.hour * 15f, b.hour * 15f)) / 15f;
        }
    }
}
