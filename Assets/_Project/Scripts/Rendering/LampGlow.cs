using UnityEngine;

namespace WeatherStreet.Rendering
{
    /// <summary>
    /// 路灯光晕：让灯头在屏幕上永远不小于 N 个像素（计划书 §4.2 V2 + §4.8 Bloom 的配合）。
    ///
    /// 【要解决的问题】
    /// 远处路灯在屏幕上只占 1~2 个像素。相机一动，这 1 个像素落在哪里就变，
    /// Bloom 的 Prefilter 采到的亮度跟着 0 / 满 之间跳 —— 表现就是"远处路灯忽明忽暗"。
    /// 这是**采样**问题（信号本身低于采样率），不是 Bloom 参数问题：
    /// 4-tap 预滤波只是把跳变幅度变小、SMAA 管的是几何边缘而不是亚像素亮点，所以都压不住
    /// （时间累积能压住，代价是拖影，实测在这条横贯全屏的灯带上不可接受）。
    ///
    /// 【做法】
    /// 不在后处理链上做任何事，而是给灯头挂一个始终朝向相机的加色面片，按距离缩放，
    /// 让它在屏幕上保持不小于 <see cref="Pixels"/> 个像素
    /// （worldPerPixel = 2·d·tan(fov/2) / screenHeight）。光源占住 6 个像素后，
    /// 像素覆盖率随相机移动变成连续变化，跳变消失；配合 Bloom 预滤波的 16-tap，
    /// 离屏仿真里 100 m 处闪烁从 314% 降到 2%。
    ///
    /// 近处（&lt; FadeNear）本来就不缺像素，所以按距离淡入，避免贴脸时糊成一个大方块。
    ///
    /// 【为什么参数是 const 而不是序列化字段】
    /// 序列化字段的默认值不会更新场景里已经存在的实例 —— 这个项目已经被这件事坑过好几次
    /// （改完代码 Play 一下发现毫无变化）。这些值只跟公式有关、不需要每个实例单独调，
    /// 所以直接写死成常量，代码就是唯一真相。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public class LampGlow : MonoBehaviour
    {
        /// <summary>屏幕上的目标高度（像素）。低于约 3 会重新开始抖；6 是仿真里的拐点。</summary>
        public const float Pixels = 6f;

        /// <summary>世界尺寸下限（米）。设得很小等于不参与，保证"永远是 <see cref="Pixels"/> 个像素"。</summary>
        public const float MinWorldSize = 0.02f;

        /// <summary>世界尺寸上限（米），防止极端视角下糊住半条街。</summary>
        public const float MaxWorldSize = 2.5f;

        /// <summary>多近开始淡出（米）。灯头在 40 m 处还有 6 像素，比这更近不需要补偿。</summary>
        public const float FadeNear = 25f;

        /// <summary>多远完全显示（米）。</summary>
        public const float FadeFar = 40f;

        static readonly int k_Fade = Shader.PropertyToID("_Fade");

        Camera m_Camera;
        Renderer m_Renderer;
        MaterialPropertyBlock m_Block;

        void OnEnable()
        {
            m_Renderer = GetComponent<Renderer>();
            m_Block = new MaterialPropertyBlock();
            m_Camera = Camera.main;
        }

        void LateUpdate()
        {
            if (m_Renderer == null) m_Renderer = GetComponent<Renderer>();
            if (m_Renderer == null) return;

            Camera cam = m_Camera != null ? m_Camera : (m_Camera = Camera.main);
            if (cam == null) return;

            Vector3 offset = cam.transform.position - transform.position;
            float distance = offset.magnitude;
            if (distance < 1e-3f) return;

            // 面片永远正对相机（加色 + Cull Off，不存在背面问题）
            transform.rotation = cam.transform.rotation;

            // 屏幕上保持不小于 Pixels 个像素
            float worldPerPixel = 2f * distance * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad)
                                  / Mathf.Max(1, cam.pixelHeight);
            float size = Mathf.Clamp(worldPerPixel * Pixels, MinWorldSize, MaxWorldSize);
            transform.localScale = Vector3.one * size;

            // 近处淡出：只在真正需要"补像素"的距离上生效
            float fade = Mathf.InverseLerp(FadeNear, FadeFar, distance);

            // 用 MaterialPropertyBlock 而不是改材质：所有路灯共用一份材质，不会产生材质实例
            m_Block.SetFloat(k_Fade, fade);
            m_Renderer.SetPropertyBlock(m_Block);
        }
    }
}
