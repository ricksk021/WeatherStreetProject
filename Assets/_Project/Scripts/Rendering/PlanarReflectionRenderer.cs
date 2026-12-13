using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace WeatherStreet.Rendering
{
    /// <summary>给反射相机打标记，让全屏雾效 pass 跳过它（避免对反射结果二次加雾）。</summary>
    public class ReflectionCameraMarker : MonoBehaviour { }

    /// <summary>
    /// 平面反射（计划书 §5.1 P0 / 自研清单第 5 项）。URP 14 没有内置平面反射，所以自己实现：
    ///
    ///   1. 关于地平面 y = planeHeight 构造镜像矩阵，得到镜像相机的视图矩阵
    ///      view' = view × M（先把世界点镜像，再用主相机视图变换）
    ///   2. 用 Camera.CalculateObliqueMatrix 把近平面压到反射平面上，
    ///      裁掉地面以下的几何 —— 这是"低头看倒影不穿帮"的关键（§5.1 第 6 步）
    ///   3. 渲染进半分辨率 RT；反射会翻转三角形绕序，所以渲染期间要 GL.invertCulling = true
    ///   4. 把 RT 与镜像视投影矩阵推给湿地面 shader，由它做扰动采样 + 菲涅尔混合
    ///
    /// 相机平时是 disabled 的，只在 LateUpdate 里手动 Render()，保证前后顺序可控。
    /// </summary>
    [AddComponentMenu("WeatherStreet/Planar Reflection")]
    [DefaultExecutionOrder(100)]
    public class PlanarReflectionRenderer : MonoBehaviour
    {
        [Header("源相机（主相机）")]
        public Camera sourceCamera;

        [Header("反射平面（世界空间，法线朝上）")]
        public float planeHeight = 0f;

        [Header("质量")]
        [Tooltip("半分辨率即可，湿地面本身有涟漪扰动，看不出差别（计划书 §10）")]
        [Range(0.25f, 1f)] public float resolutionScale = 0.5f;

        [Header("消融开关（§5.1 第 8 步 / 面板可拖）")]
        [Range(0f, 1f)] public float strength = 1f;

        [Header("天空兜底色（映到天空的地面像素用什么颜色）")]
        [Tooltip("留空则用固定深色；填 WeatherController 后跟随天气的半球环境光")]
        public WeatherStreet.Weather.WeatherController weather;

        Camera m_ReflectionCamera;
        RenderTexture m_Texture;
        int m_TexWidth, m_TexHeight;
        bool m_LoggedOnce;
        /// <summary>与 TagManager 第 8 层 "Skyline" 对应（远景剪影板专用层）。</summary>
        const int SkylineCardLayer = 8;

        Matrix4x4 m_IntendedView = Matrix4x4.identity;
        Matrix4x4 m_IntendedProj = Matrix4x4.identity;

        static readonly int k_TexId = Shader.PropertyToID("_PlanarReflectionTex");
        static readonly int kVpId = Shader.PropertyToID("_PlanarReflectionVP");
        static readonly int kStrengthId = Shader.PropertyToID("_PlanarReflectionStrength");

        /// <summary>供调试面板直接显示镜像相机渲出的原始贴图。</summary>
        public Texture ReflectionTexture => m_Texture;

        void Awake()
        {
            if (sourceCamera == null) sourceCamera = Camera.main;
            if (weather == null) weather = FindObjectOfType<WeatherStreet.Weather.WeatherController>();
            CreateReflectionCamera();
        }

        void OnDisable()
        {
            Shader.SetGlobalFloat(kStrengthId, 0f);
        }

        void OnDestroy()
        {
            ReleaseTexture();
        }

        void CreateReflectionCamera()
        {
            m_ReflectionCamera = GetComponentInChildren<Camera>();
            if (m_ReflectionCamera == null)
            {
                var go = new GameObject("ReflectionCamera");
                go.transform.SetParent(transform, false);
                m_ReflectionCamera = go.AddComponent<Camera>();
                go.AddComponent<ReflectionCameraMarker>();
            }

            m_ReflectionCamera.enabled = false;                      // 只在 LateUpdate 里手动渲染
            m_ReflectionCamera.clearFlags = CameraClearFlags.SolidColor;
            m_ReflectionCamera.backgroundColor = Color.black;        // 天空区域用纯色，不反射天空盒
            m_ReflectionCamera.allowHDR = true;
            m_ReflectionCamera.allowMSAA = false;
            m_ReflectionCamera.useOcclusionCulling = false;
            m_ReflectionCamera.depth = -100f;

            // 远景剪影板不参与反射（计划书 §10）：它放在 Skyline 层（TagManager 第 8 层），
            // 这里从反射相机的剔除掩码里去掉该层，否则那块 215 m 远的板子会被"倒映"到湿地面里。
            m_ReflectionCamera.cullingMask = ~(1 << SkylineCardLayer);

            var data = m_ReflectionCamera.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = false;                       // 反射里不做后处理（省一半开销）
            data.antialiasing = AntialiasingMode.None;
        }

        void LateUpdate()
        {
            Shader.SetGlobalFloat(kStrengthId, strength);

            if (sourceCamera == null) sourceCamera = Camera.main;
            if (sourceCamera == null || m_ReflectionCamera == null) return;
            if (strength <= 0.001f) return;                          // 关掉时完全不渲染，省性能

            EnsureTexture();
            if (m_Texture == null) return;

            // 每帧跟主相机同步剔除掩码，并始终排除 Skyline 层
            m_ReflectionCamera.cullingMask = sourceCamera.cullingMask & ~(1 << SkylineCardLayer);

            UpdateReflectionCamera();

            // 映到天空的那部分地面像素，镜像相机里没有几何（被斜裁剪掉了），
            // 必须用**雾色**兜底（计划书 §5.2.7 的原话）。
            // 曾经用的是 ambientSky —— 那是环境光的颜色，夜里接近纯黑，
            // 结果低头看地面时会出现"中间一个黑圆洞、边缘一圈亮边"（黑=清屏色，亮=UV 越界退回的天空色）。
            if (weather != null)
                m_ReflectionCamera.backgroundColor = weather.Derived.fogColor;

            m_ReflectionCamera.targetTexture = m_Texture;

            bool prevInvert = GL.invertCulling;
            GL.invertCulling = true;
            m_ReflectionCamera.Render();
            GL.invertCulling = prevInvert;

            // 自检：Render() 之后 Unity 有没有把我们的矩阵改回去。
            // 如果这里报 warn，说明「禁用相机 + 手动 Render」这条路不可行，
            // 反射画面会是从反射相机自身 transform 看出去的景象（对不上就对了）。
            if (!m_LoggedOnce)
            {
                CheckMatrixPersisted("worldToCameraMatrix", m_IntendedView, m_ReflectionCamera.worldToCameraMatrix);
                CheckMatrixPersisted("projectionMatrix", m_IntendedProj, m_ReflectionCamera.projectionMatrix);
            }

            Shader.SetGlobalTexture(k_TexId, m_Texture);

            if (!m_LoggedOnce)
            {
                m_LoggedOnce = true;
                Debug.Log($"[WeatherStreet] 平面反射启动，RT = {m_TexWidth}x{m_TexHeight}（半分辨率），平面 y = {planeHeight}");
            }
        }

        void UpdateReflectionCamera()
        {
            Camera src = sourceCamera;
            Vector3 planePoint = new Vector3(0f, planeHeight, 0f);
            Vector3 planeNormal = Vector3.up;

            Matrix4x4 reflection = BuildReflectionMatrix(planeNormal, planePoint);
            Matrix4x4 view = src.worldToCameraMatrix * reflection;

            // 关键：相机的 near/far 属性必须和源相机一致。
            // 运行时 new 出来的 Camera 默认 far = 1000，而我们的投影矩阵来自源相机（far = 400）；
            // 两者不一致时，Unity 会按 1000 去画天空盒，而天空盒落在实际视锥之外，
            // 于是引擎报 "Screen position out of view frustum ... 1000.000000"。
            m_ReflectionCamera.nearClipPlane = src.nearClipPlane;
            m_ReflectionCamera.farClipPlane = src.farClipPlane;
            m_ReflectionCamera.clearFlags = CameraClearFlags.SolidColor;   // 每帧重申：不画天空盒

            m_ReflectionCamera.worldToCameraMatrix = view;
            m_ReflectionCamera.projectionMatrix = src.projectionMatrix;

            // 斜近裁剪面：把近平面压到反射面上，地面以下的几何全部裁掉
            Vector4 clipPlane = CameraSpacePlane(m_ReflectionCamera, planePoint, planeNormal, 1f);
            Matrix4x4 oblique = m_ReflectionCamera.CalculateObliqueMatrix(clipPlane);
            m_ReflectionCamera.projectionMatrix = oblique;

            m_IntendedView = view;
            m_IntendedProj = oblique;

            // 给 shader 采样用：与渲染进 RT 时 GPU 实际使用的裁剪空间一致
            Matrix4x4 gpuProj = GL.GetGPUProjectionMatrix(oblique, true);
            Shader.SetGlobalMatrix(kVpId, gpuProj * view);
        }

        /// <summary>检查 Render() 之后矩阵是否还是我们设的那个（Unity 有没有偷偷重建）。</summary>
        static void CheckMatrixPersisted(string name, Matrix4x4 expected, Matrix4x4 actual)
        {
            float diff = 0f;
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    diff = Mathf.Max(diff, Mathf.Abs(expected[r, c] - actual[r, c]));

            if (diff < 1e-3f)
            {
                Debug.Log($"[WeatherStreet] 平面反射自检：{name} 保持有效。");
            }
            else
            {
                Debug.LogWarning($"[WeatherStreet] 平面反射自检：{name} 在 Render() 期间被 Unity 覆盖（最大偏差 {diff:F3}）。" +
                                 "反射画面必然对不上 → 需要改成「启用相机 + beginCameraRendering 设矩阵」的方案。");
            }
        }

        /// <summary>关于平面（法线 n、过点 p）的镜像矩阵。</summary>
        static Matrix4x4 BuildReflectionMatrix(Vector3 n, Vector3 p)
        {
            float d = -Vector3.Dot(n, p);
            Matrix4x4 m = Matrix4x4.identity;
            m.m00 = 1f - 2f * n.x * n.x; m.m01 = -2f * n.x * n.y;      m.m02 = -2f * n.x * n.z;      m.m03 = -2f * d * n.x;
            m.m10 = -2f * n.y * n.x;     m.m11 = 1f - 2f * n.y * n.y;  m.m12 = -2f * n.y * n.z;      m.m13 = -2f * d * n.y;
            m.m20 = -2f * n.z * n.x;     m.m21 = -2f * n.z * n.y;      m.m22 = 1f - 2f * n.z * n.z;  m.m23 = -2f * d * n.z;
            return m;
        }

        /// <summary>把世界空间平面变换到相机空间，供 CalculateObliqueMatrix 使用。</summary>
        static Vector4 CameraSpacePlane(Camera cam, Vector3 pos, Vector3 normal, float sideSign)
        {
            Vector3 offsetPos = pos + normal * 0.05f;   // 稍微抬高，避免裁到地面本身
            Matrix4x4 m = cam.worldToCameraMatrix;
            Vector3 cpos = m.MultiplyPoint(offsetPos);
            Vector3 cnormal = m.MultiplyVector(normal).normalized * sideSign;
            return new Vector4(cnormal.x, cnormal.y, cnormal.z, -Vector3.Dot(cpos, cnormal));
        }

        void EnsureTexture()
        {
            int w = Mathf.Max(16, Mathf.RoundToInt(sourceCamera.pixelWidth * resolutionScale));
            int h = Mathf.Max(16, Mathf.RoundToInt(sourceCamera.pixelHeight * resolutionScale));
            if (m_Texture != null && w == m_TexWidth && h == m_TexHeight) return;

            ReleaseTexture();
            m_Texture = new RenderTexture(w, h, 24, RenderTextureFormat.DefaultHDR, RenderTextureReadWrite.Linear)
            {
                name = "_PlanarReflectionRT",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false,
            };
            m_Texture.Create();
            m_TexWidth = w;
            m_TexHeight = h;
        }

        void ReleaseTexture()
        {
            if (m_Texture == null) return;
            if (m_ReflectionCamera != null) m_ReflectionCamera.targetTexture = null;
            m_Texture.Release();
            if (Application.isPlaying) Destroy(m_Texture);
            else DestroyImmediate(m_Texture);
            m_Texture = null;
            m_TexWidth = m_TexHeight = 0;
        }
    }
}
