using UnityEngine;
using WeatherStreet.Core;

namespace WeatherStreet.Character
{
    /// <summary>
    /// 第一人称相机（计划书 §5.3）：
    ///   眼高 1.60 m / FOV 62° / 俯仰 -60°~+80° / 鼠标直达（不用按右键）/ 头部起伏 ≤ 2 cm
    ///
    /// 相机不挂在角色下面，而是每帧跟随角色位置 —— 避免父物体旋转污染视角。
    /// 俯仰范围是这个项目的镜头语言核心：低头看湿地面倒影，抬头看被结构切碎的天空。
    /// </summary>
    [AddComponentMenu("WeatherStreet/First Person Camera")]
    [DefaultExecutionOrder(50)]
    public class FirstPersonCamera : MonoBehaviour
    {
        [Header("跟随目标（只取位置）")]
        public Transform follow;

        [Header("视角参数")]
        public float eyeHeight = 1.60f;
        [Range(50f, 75f)] public float fieldOfView = 62f;
        public float minPitch = -60f;
        public float maxPitch = 80f;
        public float mouseSensitivity = 2.2f;
        [Tooltip("视角阻尼（秒），0 = 硬直")]
        public float lookSmoothing = 0.04f;

        [Header("头部起伏")]
        public bool enableHeadBob = true;
        [Tooltip("幅度上限按计划书取 2 cm")]
        [Range(0f, 0.02f)] public float bobAmplitude = 0.02f;
        [Tooltip("步幅（米），决定起伏频率")]
        public float strideLength = 1.4f;

        [Header("引用（留空自动查找）")]
        public FirstPersonWalker walker;

        float m_Yaw, m_TargetYaw;
        float m_Pitch, m_TargetPitch;
        float m_BobPhase;
        Camera m_Camera;

        /// <summary>给移动脚本当方向参考系。</summary>
        public float Yaw => m_Yaw;
        public float Pitch => m_Pitch;

        void Awake()
        {
            m_Camera = GetComponent<Camera>();
            if (m_Camera == null) m_Camera = gameObject.AddComponent<Camera>();
            m_Camera.fieldOfView = fieldOfView;

            if (follow == null)
            {
                var p = GameObject.FindGameObjectWithTag("Player");
                if (p != null) follow = p.transform;
            }
            if (walker == null) walker = FindObjectOfType<FirstPersonWalker>();

            m_Yaw = m_TargetYaw = transform.eulerAngles.y;
            m_Pitch = m_TargetPitch = 0f;
        }

        void OnEnable()
        {
            SetCursorLocked(true);
        }

        void Update()
        {
            if (LegacyInput.ToggleCursorLock)
                SetCursorLocked(Cursor.lockState != CursorLockMode.Locked);

            // 面板打开时鼠标是自由的，不转视角
            if (Cursor.lockState != CursorLockMode.Locked) return;

            Vector2 look = LegacyInput.Look;
            m_TargetYaw += look.x * mouseSensitivity;
            m_TargetPitch = Mathf.Clamp(m_TargetPitch - look.y * mouseSensitivity, minPitch, maxPitch);
        }

        void LateUpdate()
        {
            float dt = Time.deltaTime;

            float t = lookSmoothing <= 0.0001f ? 1f : 1f - Mathf.Exp(-dt / lookSmoothing);
            m_Yaw = Mathf.LerpAngle(m_Yaw, m_TargetYaw, t);
            m_Pitch = Mathf.LerpAngle(m_Pitch, m_TargetPitch, t);

            Vector3 bob = Vector3.zero;
            if (enableHeadBob && walker != null)
            {
                float speed = walker.CurrentSpeed;
                if (speed > 0.05f)
                {
                    m_BobPhase += dt * 2f * Mathf.PI * (speed / Mathf.Max(0.3f, strideLength));
                    float amp = bobAmplitude * Mathf.Clamp01(speed / 1.3f);
                    bob = new Vector3(Mathf.Cos(m_BobPhase * 0.5f) * amp * 0.4f,
                                      Mathf.Sin(m_BobPhase) * amp,
                                      0f);
                }
            }

            Vector3 basePos = follow != null ? follow.position : transform.position;
            transform.position = basePos + Vector3.up * eyeHeight + bob;
            transform.rotation = Quaternion.Euler(m_Pitch, m_Yaw, 0f);

            if (m_Camera != null && !Mathf.Approximately(m_Camera.fieldOfView, fieldOfView))
                m_Camera.fieldOfView = fieldOfView;
        }

        public void SetCursorLocked(bool locked)
        {
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }
    }
}
