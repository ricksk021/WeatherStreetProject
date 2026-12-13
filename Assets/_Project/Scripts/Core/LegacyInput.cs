using UnityEngine;

namespace WeatherStreet.Core
{
    /// <summary>
    /// 经典 Input Manager 的薄封装。
    ///
    /// 为什么要这一层：Unity 2022 的 URP 模板默认把 Active Input Handling 设成
    /// "Input System Package (New)"，此时直接调用 UnityEngine.Input 会在运行时抛异常。
    /// 这里用 ENABLE_LEGACY_INPUT_MANAGER 编译宏隔离，保证无论项目怎么设置都能编译通过；
    /// 万一项目只开了新输入系统，这里会打印一条明确的修复提示，而不是满屏异常。
    /// </summary>
    public static class LegacyInput
    {
#if ENABLE_LEGACY_INPUT_MANAGER
        public static bool Available => true;

        public static Vector2 Move => new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
        public static Vector2 Look => new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y"));
        public static float Scroll => Input.GetAxisRaw("Mouse ScrollWheel");
        public static bool Run => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        public static bool Jump => Input.GetKeyDown(KeyCode.Space);
        public static bool LookHeld => Input.GetMouseButton(1);
        public static bool ToggleCursorLock => Input.GetKeyDown(KeyCode.Escape);
        public static bool TogglePanel => Input.GetKeyDown(KeyCode.F1);
        /// <summary>F9：把当前画面存成 PNG，供色彩占比统计（2.9 色板校准用）</summary>
        public static bool CaptureFrame => Input.GetKeyDown(KeyCode.F9);

        /// <summary>数字键 1..9。</summary>
        public static bool NumberKey(int index)
        {
            if (index < 1 || index > 9) return false;
            return Input.GetKeyDown((KeyCode)((int)KeyCode.Alpha0 + index));
        }
#else
        public static bool Available => false;

        public static Vector2 Move => Vector2.zero;
        public static Vector2 Look => Vector2.zero;
        public static float Scroll => 0f;
        public static bool Run => false;
        public static bool Jump => false;
        public static bool LookHeld => false;
        public static bool ToggleCursorLock => false;
        public static bool TogglePanel => false;
        public static bool CaptureFrame => false;
        public static bool NumberKey(int index) => false;

        static LegacyInput()
        {
            Debug.LogWarning(
                "[WeatherStreet] 当前项目关闭了经典 Input Manager（Active Input Handling = Input System Package），" +
                "角色无法移动。修复：Edit > Project Settings > Player > Active Input Handling 改成 Both（或 Input Manager (Old)），" +
                "然后重启 Unity。");
        }
#endif
    }
}
