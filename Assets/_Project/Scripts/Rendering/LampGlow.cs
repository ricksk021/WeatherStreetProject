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
    /// 4-tap 预滤波只是把跳变幅度变小，SMAA 管的是几何边缘不是亚像素亮点，所以都没压住。
    ///
    /// 【做法】
    /// 不在后处理链上做任何事（时间累积那条路的代价是拖影，已经验证不可接受），
    /// 而是给灯头挂一个始终朝向相机的加色面片，并按距离缩放，让它在屏幕上保持
    /// 不小于 <see cref="pixels"/> 个像素（worldPerPixel = 2·d·tan(fov/2) / screenHeight）。
    /// 光源占住 3~4 像素后，像素覆盖率随相机移动变成连续变化，跳变消失。
    ///
    /// 近处（&lt; fadeNear）本来就不缺像素，所以按距离淡入，避免贴脸时糊成一个大方块。
    /// 画面上它读作"灯泡外的一圈柔光"，正好符合"人工光源可见"的设定。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public class LampGlow : MonoBehaviour
    {
        [Tooltip("屏幕上的目标高度（像素）。低于约 3 像素会重新出现子像素闪烁；觉得还不够稳可以调到 5~6")]
        public float pixels = 4f;

        [Tooltip("世界尺寸下限（米）：贴脸时不要变成怪东西")]
        public float minWorldSize = 0.5f;

        [Tooltip("世界尺寸上限（米）：极远时也不至于糊住半条街")]
        public float maxWorldSize = 3f;

        [Tooltip("多近开始淡出（米）：近处的灯头本身就有几十个像素，不需要这个补偿")]
        public float fadeNear = 10f;

        [Tooltip("多远完全显示（米）")]
        public float fadeFar = 25f;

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

            // 屏幕上保持不小于 pixels 个像素
            float worldPerPixel = 2f * distance * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad)
                                  / Mathf.Max(1, cam.pixelHeight);
            float size = Mathf.Clamp(worldPerPixel * Mathf.Max(1f, pixels), minWorldSize, maxWorldSize);
            transform.localScale = Vector3.one * size;

            // 近处淡出：只在真正需要"补像素"的距离上生效
            float fade = Mathf.InverseLerp(fadeNear, fadeFar, distance);

            // 用 MaterialPropertyBlock 而不是改材质：所有路灯共用一份材质，不会产生材质实例
            m_Block.SetFloat(k_Fade, fade);
            m_Renderer.SetPropertyBlock(m_Block);
        }
    }
}
