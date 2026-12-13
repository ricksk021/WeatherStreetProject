using UnityEngine;
using WeatherStreet.Core;

namespace WeatherStreet.Character
{
    /// <summary>
    /// 环绕相机：把鼠标当作"摄像机操作杆"而不是 FPS 视角。
    /// 按住右键转动视角（这样 UI 滑杆还能正常拖），Esc 可切换鼠标锁。
    ///
    /// 对渲染而言这个相机很关键：低机位 + 贴地视角能让湿地面反射和体积雾占满屏幕，
    /// 同样的 shader 在低角度下观感会好很多。
    /// </summary>
    [AddComponentMenu("WeatherStreet/Orbit Camera")]
    public class OrbitCamera : MonoBehaviour
    {
        [Header("目标")]
        public Transform target;
        [Tooltip("注视点相对目标的位置（一般是头部高度）")]
        public Vector3 focusOffset = new Vector3(0f, 1.45f, 0f);

        [Header("距离")]
        public float distance = 3.6f;
        public float minDistance = 1.5f;
        public float maxDistance = 9f;

        [Header("角度")]
        public float yaw = 0f;
        public float pitch = 12f;
        public float minPitch = -12f;
        public float maxPitch = 70f;
        public float sensitivity = 3.2f;

        [Header("手感")]
        public float positionSmoothTime = 0.05f;
        [Tooltip("相机被墙挡住时缩进的距离余量")]
        public float collisionRadius = 0.25f;

        bool m_Locked;
        Vector3 m_Velocity;

        /// <summary>给 ThirdPersonWalker 当移动参考系的 yaw。</summary>
        public float Yaw => yaw;

        void Awake()
        {
            if (target == null)
            {
                var player = GameObject.FindGameObjectWithTag("Player");
                if (player != null) target = player.transform;
            }
            yaw = transform.eulerAngles.y;
        }

        void LateUpdate()
        {
            if (LegacyInput.ToggleCursorLock)
            {
                m_Locked = !m_Locked;
                Cursor.lockState = m_Locked ? CursorLockMode.Locked : CursorLockMode.None;
                Cursor.visible = !m_Locked;
            }

            if (m_Locked || LegacyInput.LookHeld)
            {
                Vector2 look = LegacyInput.Look;
                yaw += look.x * sensitivity;
                pitch -= look.y * sensitivity;
                pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            }

            float scroll = LegacyInput.Scroll;
            if (Mathf.Abs(scroll) > 0.0001f)
                distance = Mathf.Clamp(distance - scroll * 0.6f, minDistance, maxDistance);

            if (target == null) return;

            Vector3 focus = target.position + focusOffset;
            Quaternion orbit = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 desired = focus - orbit * Vector3.forward * distance;

            // 简单的镜头碰撞：射线只与 DefaultRaycastLayers 求交（会忽略 IgnoreRaycast 层上的角色）
            if (Physics.Linecast(focus, desired, out RaycastHit hit))
            {
                if (hit.distance < distance)
                    desired = hit.point + hit.normal * collisionRadius;
            }

            transform.position = Vector3.SmoothDamp(transform.position, desired, ref m_Velocity, positionSmoothTime);

            Vector3 forward = focus - transform.position;
            if (forward.sqrMagnitude > 0.000001f)
                transform.rotation = Quaternion.LookRotation(forward, Vector3.up);
        }
    }
}
