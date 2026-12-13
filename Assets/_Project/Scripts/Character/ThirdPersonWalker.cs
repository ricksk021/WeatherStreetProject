using UnityEngine;
using WeatherStreet.Core;

namespace WeatherStreet.Character
{
    /// <summary>
    /// 第三人称行走控制器。故意做得很薄 —— 它只是"展示画面的壳子"，
    /// 不承担任何玩法逻辑。用 CharacterController 而不是 Rigidbody，
    /// 因为我们要的是稳定可控的行走手感，不是物理仿真。
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    [AddComponentMenu("WeatherStreet/Third Person Walker")]
    public class ThirdPersonWalker : MonoBehaviour
    {
        [Header("移动")]
        [Tooltip("步行速度 m/s（真实人类约 1.4，1.8 略快一点，镜头更舒服）")]
        public float walkSpeed = 1.8f;
        [Tooltip("按住 Shift 的速度 m/s")]
        public float runSpeed = 4.4f;
        [Tooltip("加速度 m/s^2")]
        public float acceleration = 16f;
        [Tooltip("转身角速度 度/秒")]
        public float turnSpeed = 720f;

        [Header("重力与跳跃")]
        public float gravity = -22f;
        public float jumpSpeed = 5.2f;
        public float groundedVerticalVelocity = -2f;

        [Header("参考")]
        [Tooltip("决定移动方向参考系（一般填相机的 yaw 来源）")]
        public Transform viewYawSource;

        CharacterController m_Controller;
        Vector3 m_PlanarVelocity;
        float m_VerticalVelocity;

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

            float yaw = viewYawSource != null ? viewYawSource.eulerAngles.y : transform.eulerAngles.y;
            Vector3 wishDir = Quaternion.Euler(0f, yaw, 0f) * new Vector3(input.x, 0f, input.y);

            float targetSpeed = LegacyInput.Run ? runSpeed : walkSpeed;
            Vector3 targetVelocity = wishDir * targetSpeed;
            m_PlanarVelocity = Vector3.MoveTowards(m_PlanarVelocity, targetVelocity, acceleration * dt);

            if (m_Controller.isGrounded)
            {
                m_VerticalVelocity = groundedVerticalVelocity;
                if (LegacyInput.Jump) m_VerticalVelocity = jumpSpeed;
            }
            else
            {
                m_VerticalVelocity += gravity * dt;
            }

            m_Controller.Move((m_PlanarVelocity + Vector3.up * m_VerticalVelocity) * dt);

            if (wishDir.sqrMagnitude > 0.0001f)
            {
                Quaternion wish = Quaternion.LookRotation(wishDir, Vector3.up);
                transform.rotation = Quaternion.RotateTowards(transform.rotation, wish, turnSpeed * dt);
            }
        }
    }
}
