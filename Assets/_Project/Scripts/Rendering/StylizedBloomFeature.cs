using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace WeatherStreet.Rendering
{
    /// <summary>
    /// 自写 Bloom（计划书 §5.1 / Phase 2 的 2.2）。
    ///
    /// 为什么不用 URP 自带的：它是 Volume 里的黑盒，讲不出内部结构；
    /// 而且我们想要更硬的阈值、更"块状"的光晕，内置的不太好控。
    ///
    /// 流程（全部在 HDR 空间、色调映射之前）：
    ///   相机颜色 --Prefilter--> 半分辨率 --Downsample×N--> 最小级
    ///            <--Upsample(加法)-- 逐级放大 --Composite(加法)--> 相机颜色
    ///
    /// 用自己管理的 RenderTexture 链而不是 RTHandle 池：
    /// 链条尺寸固定（屏幕 1/2 起逐级减半），生命周期只在分辨率变化时重建，
    /// 比反复 Alloc/Release 更好推理，也方便在 Console 里数张数。
    /// </summary>
    [System.Serializable]
    public class StylizedBloomFeature : ScriptableRendererFeature
    {
        [Tooltip("留空自动 Shader.Find(\"WeatherStreet/StylizedBloom\")")]
        public Shader bloomShader;

        [Header("参数（计划书 §4.8：阈值 0.8~1.0，强度 1.0~1.5）")]
        [Tooltip("亮度阈值：低于它的像素不泛光。0.9 配合下面的 knee，薄霓虹管（屏幕上 1~2 像素）才会起光晕")]
        [Range(0f, 12f)] public float threshold = 0.9f;
        [Tooltip("软膝宽度：阈值附近平滑过渡。注意它是「亚像素亮点还能泛光」的唯一通道 —— 调小可以显著减少闪烁")]
        [Range(0f, 1f)] public float knee = 0.5f;
        [Tooltip("合成强度：加法合成，1.1 是当前定稿观感（对应计划书 §4.8 的 1.0~1.5）")]
        [Range(0f, 4f)] public float intensity = 1.1f;
        [Tooltip("金字塔层数：层数越多半径越大、越糊")]
        [Range(1, 7)] public int iterations = 3;
        [Tooltip("高光上限：防止单个超亮像素把整屏糊白。当前场景自发光最高 3.0，所以 60 实际不生效")]
        [Range(1f, 300f)] public float clampHighlights = 60f;

        public RenderPassEvent renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;

        Material m_Material;
        Mesh m_Quad;
        BloomPass m_Pass;

        public override void Create()
        {
            if (bloomShader == null) bloomShader = Shader.Find("WeatherStreet/StylizedBloom");

            if (m_Material == null && bloomShader != null)
                m_Material = new Material(bloomShader) { hideFlags = HideFlags.HideAndDontSave };

            if (m_Quad == null) m_Quad = BuildQuad();

            m_Pass = new BloomPass(m_Material, m_Quad) { renderPassEvent = renderPassEvent };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (m_Pass == null || m_Material == null || m_Quad == null) return;

            m_Pass.Setup(threshold, knee, intensity, iterations, clampHighlights);
            m_Pass.renderPassEvent = renderPassEvent;
            renderer.EnqueuePass(m_Pass);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                m_Pass?.Dispose();
                SafeDestroy(m_Material);
                SafeDestroy(m_Quad);
            }
            m_Pass = null;
            m_Material = null;
            m_Quad = null;
        }

        static void SafeDestroy(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Object.Destroy(obj);
            else Object.DestroyImmediate(obj);
        }

        static Mesh BuildQuad()
        {
            var mesh = new Mesh { name = "BloomFullscreenQuad", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(new[]
            {
                new Vector3(-1f, -1f, 0f),
                new Vector3( 1f, -1f, 0f),
                new Vector3(-1f,  1f, 0f),
                new Vector3( 1f,  1f, 0f),
            });
            mesh.SetUVs(0, new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(0f, 1f),
                new Vector2(1f, 1f),
            });
            mesh.SetIndices(new[] { 0, 2, 1, 2, 3, 1 }, MeshTopology.Triangles, 0);
            mesh.UploadMeshData(true);
            return mesh;
        }

        // ------------------------------------------------------------------
        class BloomPass : ScriptableRenderPass
        {
            static readonly int k_MainTex = Shader.PropertyToID("_MainTex");
            static readonly int k_TexelSize = Shader.PropertyToID("_BloomTexelSize");
            static readonly int k_Threshold = Shader.PropertyToID("_Threshold");
            static readonly int k_Knee = Shader.PropertyToID("_Knee");
            static readonly int k_Intensity = Shader.PropertyToID("_Intensity");
            static readonly int k_Clamp = Shader.PropertyToID("_Clamp");

            const int PassPrefilter = 0;
            const int PassDown = 1;
            const int PassUp = 2;
            const int PassComposite = 3;

            readonly Material m_Material;
            readonly Mesh m_Quad;

            RenderTexture[] m_Chain;
            int m_Width, m_Height, m_Levels;

            float m_Threshold = 0.9f;
            float m_Knee = 0.5f;
            float m_Intensity = 1.1f;
            float m_Clamp = 60f;
            bool m_Logged;

            public BloomPass(Material material, Mesh quad)
            {
                m_Material = material;
                m_Quad = quad;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            }

            public void Setup(float threshold, float knee, float intensity, int iterations, float clampHighlights)
            {
                m_Threshold = threshold;
                m_Knee = knee;
                m_Intensity = intensity;
                m_Levels = Mathf.Clamp(iterations, 1, 7);
                m_Clamp = clampHighlights;
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                if (m_Material == null || m_Quad == null) return;

                var cameraData = renderingData.cameraData;
                if (cameraData.cameraType == CameraType.Preview ||
                    cameraData.cameraType == CameraType.Reflection) return;

                // 反射相机不参与 Bloom（后处理已关，这里再挡一层）
                if (cameraData.camera.GetComponent<ReflectionCameraMarker>() != null) return;

#if UNITY_EDITOR
                // 编辑模式下不处理 Scene view 相机：否则每次重建场景/域重载都会
                // 在 Scene view 里建一条 RT 链，销毁后留下悬空引用、刷满 MissingReferenceException。
                if (!Application.isPlaying && cameraData.cameraType == CameraType.SceneView) return;
#endif

                RenderTextureDescriptor desc = cameraData.cameraTargetDescriptor;
                int w = Mathf.Max(2, desc.width / 2);
                int h = Mathf.Max(2, desc.height / 2);
                EnsureChain(w, h, m_Levels);
                if (m_Chain == null) return;

                CommandBuffer cmd = CommandBufferPool.Get("WeatherStreet.Bloom");
                RTHandle src = cameraData.renderer.cameraColorTargetHandle;

                // 自检：把实际生效的参数打一次，确认 Inspector 的改动到底有没有传进 pass
                if (!m_Logged)
                {
                    m_Logged = true;
                    Debug.Log($"[WeatherStreet] Bloom 生效参数：threshold={m_Threshold:F2} knee={m_Knee:F2} " +
                              $"intensity={m_Intensity:F2} levels={m_Chain.Length} clamp={m_Clamp:F1} " +
                              $"基准={desc.width}x{desc.height}");
                }

                // 全局参数（整条链共用；每级只改 texel size）
                cmd.SetGlobalFloat(k_Threshold, m_Threshold);
                cmd.SetGlobalFloat(k_Knee, Mathf.Max(1e-4f, m_Knee));
                cmd.SetGlobalFloat(k_Intensity, m_Intensity);
                cmd.SetGlobalFloat(k_Clamp, Mathf.Max(1f, m_Clamp));

                // 0) 预滤波：相机颜色 -> chain[0]
                cmd.SetGlobalTexture(k_MainTex, src);
                cmd.SetGlobalVector(k_TexelSize, new Vector4(1f / desc.width, 1f / desc.height, desc.width, desc.height));
                cmd.SetRenderTarget(m_Chain[0], RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                cmd.DrawMesh(m_Quad, Matrix4x4.identity, m_Material, 0, PassPrefilter);

                // 1) 降采样：chain[i] -> chain[i+1]
                for (int i = 0; i < m_Chain.Length - 1; i++)
                {
                    RenderTexture s = m_Chain[i];
                    cmd.SetGlobalTexture(k_MainTex, s);
                    cmd.SetGlobalVector(k_TexelSize, new Vector4(1f / s.width, 1f / s.height, s.width, s.height));
                    cmd.SetRenderTarget(m_Chain[i + 1], RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                    cmd.DrawMesh(m_Quad, Matrix4x4.identity, m_Material, 0, PassDown);
                }

                // 2) 升采样：chain[i] 加法叠回 chain[i-1]（Blend One One）
                for (int i = m_Chain.Length - 1; i > 0; i--)
                {
                    RenderTexture s = m_Chain[i];
                    cmd.SetGlobalTexture(k_MainTex, s);
                    cmd.SetGlobalVector(k_TexelSize, new Vector4(1f / s.width, 1f / s.height, s.width, s.height));
                    cmd.SetRenderTarget(m_Chain[i - 1], RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    cmd.DrawMesh(m_Quad, Matrix4x4.identity, m_Material, 0, PassUp);
                }

                // 3) 合成：chain[0] × intensity 加法叠到相机颜色
                cmd.SetGlobalTexture(k_MainTex, m_Chain[0]);
                cmd.SetGlobalVector(k_TexelSize,
                    new Vector4(1f / m_Chain[0].width, 1f / m_Chain[0].height, m_Chain[0].width, m_Chain[0].height));
                cmd.SetRenderTarget(src, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                cmd.DrawMesh(m_Quad, Matrix4x4.identity, m_Material, 0, PassComposite);

                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
            }

            void EnsureChain(int width, int height, int levels)
            {
                bool sizeMatches = m_Chain != null && m_Width == width && m_Height == height && m_Levels == levels;
                if (sizeMatches)
                {
                    // 关键：尺寸对不代表 RT 还活着。
                    // 域重载 / 资源卸载后 Unity 会销毁 RT，但数组里仍留着"已销毁"的引用（假 null）。
                    // 必须逐个验证，否则下一帧读 s.width 就会抛 MissingReferenceException（每帧一条）。
                    bool allAlive = true;
                    for (int i = 0; i < m_Chain.Length; i++)
                    {
                        if (m_Chain[i] == null) { allAlive = false; break; }
                    }
                    if (allAlive) return;
                }

                ReleaseChain();
                m_Width = width;
                m_Height = height;
                m_Levels = levels;

                m_Chain = new RenderTexture[levels];
                int w = width;
                int h = height;
                for (int i = 0; i < levels; i++)
                {
                    var rt = new RenderTexture(w, h, 0, RenderTextureFormat.DefaultHDR, RenderTextureReadWrite.Linear)
                    {
                        name = $"_WeatherBloom_{i}",
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp,
                        useMipMap = false,
                        autoGenerateMips = false,
                    };
                    rt.Create();
                    m_Chain[i] = rt;
                    w = Mathf.Max(2, w / 2);
                    h = Mathf.Max(2, h / 2);
                }
            }

            public void Dispose()
            {
                ReleaseChain();
            }

            void ReleaseChain()
            {
                if (m_Chain == null) return;
                for (int i = 0; i < m_Chain.Length; i++)
                {
                    var rt = m_Chain[i];
                    if (rt == null) continue;
                    rt.Release();
                    if (Application.isPlaying) Object.Destroy(rt);
                    else Object.DestroyImmediate(rt);
                }
                m_Chain = null;
                m_Width = m_Height = 0;
            }
        }
    }
}
