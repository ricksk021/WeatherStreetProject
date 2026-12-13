using System;
using UnityEngine;

namespace WeatherStreet.Weather
{
    [Serializable]
    public struct WeatherPreset
    {
        public string name;
        public WeatherState state;

        public WeatherPreset(string name, WeatherState state)
        {
            this.name = name;
            this.state = state;
        }
    }

    /// <summary>
    /// 五个预设天气。注意它们不是"五套后处理开关"，而只是状态向量上的五个采样点；
    /// 真正的过渡是 WeatherState.Lerp 做出来的。
    /// 想加天气就在这里加一条 —— 不需要改渲染管线的任何代码。
    /// </summary>
    public static class WeatherPresets
    {
        public static WeatherPreset[] CreateDefault()
        {
            return new[]
            {
                new WeatherPreset("① 晴 · 清晨",
                    new WeatherState { rain = 0f,   wetness = 0f,   fog = 0.02f, cloud = 0.10f, neon = 0f,   wind = 0.20f, hour = 12.0f }),

                new WeatherPreset("② 阴 · 黄昏",
                    new WeatherState { rain = 0f,   wetness = 0.18f, fog = 0.22f, cloud = 0.75f, neon = 0.10f, wind = 0.30f, hour = 17.6f }),

                new WeatherPreset("③ 雨 · 白天",
                    new WeatherState { rain = 0.75f, wetness = 0.92f, fog = 0.32f, cloud = 0.85f, neon = 0.05f, wind = 0.45f, hour = 14.0f }),

                new WeatherPreset("④ 雾 · 清晨",
                    new WeatherState { rain = 0.05f, wetness = 0.35f, fog = 0.95f, cloud = 0.60f, neon = 0.05f, wind = 0.12f, hour = 6.8f }),

                new WeatherPreset("⑤ 霓虹夜 · 雨后",
                    new WeatherState { rain = 0.15f, wetness = 1.00f, fog = 0.28f, cloud = 0.50f, neon = 0.95f, wind = 0.25f, hour = 21.0f }),

                new WeatherPreset("⑥ 暴雨夜 · 雷",
                    new WeatherState { rain = 1.00f, wetness = 1.00f, fog = 0.45f, cloud = 1.00f, neon = 0.80f, wind = 0.80f, hour = 22.0f }),
            };
        }
    }
}
