using UnityEngine;
using WeatherStreet.Core;

namespace WeatherStreet.Character
{
    /// <summary>
    /// 第一人称移动（计划书 §5.3）：1.3 m/s 匀速，不做跑、不做跳、不做蹲。
    /// 只保留 CharacterController 的贴地与重力；角色没有可见网格（D2：不做人物）。
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    [AddComponentMenu("WeatherStreet/First Person Walker")]
    public class FirstPersonWalker : MonoBehaviour
    {
        [Tooltip("匀速行走速度 m/s（计划书 §5.3 规定 1.3）")]
        public float moveSpeed = 1.3f;
        [Tooltip("加速度，越大启停越硬；8 是雨中散步的手感")]
        public float acceleration = 8f;
        public float gravity = -22f;

        [Tooltip("决定移动方向参考系（填相机）")]
        public Transform yawSource;

        CharacterController m_Controller;
        Vector3 m_PlanarVelocity;
        float m_VerticalVelocity;

        /// <summary>当前水平速度，供相机头部起伏使用。</summary>
        public float CurrentSpeed => new Vector2(m_PlanarVelocity.x, m_PlanarVelocity.z).magnitude;

        void Awake()
        {
            m_Controller = GetComponent<CharacterController>();
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            Vector2 input = LegacyInput.Move;
            if (input.sqrMagnitude > 1f) input.Normalize();

            float yaw = yawSource != null ? yawSource.eulerAngles.y : transform.eulerAngles.y;
            Vector3 wishDir = Quaternion.Euler(0f, yaw, 0f) * new Vector3(input.x, 0f, input.y);

            m_PlanarVelocity = Vector3.MoveTowards(m_PlanarVelocity, wishDir * moveSpeed, acceleration * dt);

            if (m_Controller.isGrounded) m_VerticalVelocity = -2f;
            else m_VerticalVelocity += gravity * dt;

            m_Controller.Move((m_PlanarVelocity + Vector3.up * m_VerticalVelocity) * dt);
        }
    }
}
