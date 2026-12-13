using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace WeatherStreet.Rendering
{
    /// <summary>
    /// 风格化后处理（计划书 2.3 + 2.4）：3D LUT 调色 + 色差 + 颗粒 + 暗角。
    ///
    /// 为什么把 2.3 和 2.4 合成一个 Feature：
    ///   它们是同一次全屏后处理，只是几个乘加。拆成两个 Feature 就要多两次全屏拷贝
    ///   （读+写 1080p 每次约 2×8 MB 带宽），而"可单独开关"完全可以用参数强度 0 来表达，
    ///   不需要真的拆成两条 pass。
    ///
    /// 为什么放在 AfterRenderingPostProcessing(600)：
    ///   URP 的 ACES 色调映射在 550，而自定义 Feature 在同一个事件里先于内置 pass 执行，
    ///   所以 550 拿到的是 HDR；3D LUT 是按显示空间 0~1 设计的，必须等色调映射之后再采。
    ///   600 是 URP 给"后处理之后再插一层"留的位置：它会检测到这个事件有 pass，
    ///   于是不提前 resolve 到屏幕，把颜色留在相机颜色附件里让我们改，最后由 FinalBlit 收尾。
    ///
    /// 资源管理：LUT 是运行时烘的 Texture3D（32³ = 3.3 万像素），只在调色参数变化时重建；
    /// 材质与全屏 mesh 都是 HideAndDontSave，随 Feature 的 Dispose 一起销毁。
    /// </summary>
    [System.Serializable]
    public class StylizedPostFeature : ScriptableRendererFeature
    {
        [Tooltip("留空自动 Shader.Find(\"WeatherStreet/StylizedPost\")")]
        public Shader postShader;

        [Header("总开关（消融用：关掉=整层后处理消失）")]
        public bool enable = true;

        [Header("色调映射（可选）")]
        [Tooltip("0 = 直通（保持现有观感）；1 = ACES。工程里的 Volume 是空的，URP 的 ACES 其实从没生效过")]
        [Range(0f, 1f)] public float tonemap = 0f;

        [Header("2.3 3D LUT 调色")]
        [Tooltip("LUT 混合：0 = 不调色（直通），1 = 完全用 LUT")]
        [Range(0f, 1f)] public float lutBlend = 0.8f;
        public StylizedColorGrade.Params grade = StylizedColorGrade.Params.Default;

        [Header("2.4 色差 / 颗粒 / 暗角（强度 0 = 单独关闭）")]
        [Tooltip("色差：以屏幕中心为原点的径向偏移，只有边缘明显（§4.8 要求 ≤0.3）")]
        [Range(0f, 0.5f)] public float chroma = 0.12f;
        [Tooltip("颗粒：按屏幕像素取哈希、24 Hz 换一次（像胶片，不是每帧满屏噪点）")]
        [Range(0f, 0.1f)] public float grain = 0.02f;
        [Tooltip("暗角强度（§4.8：0.25~0.35）")]
        [Range(0f, 1f)] public float vignette = 0.28f;
        [Tooltip("暗角从屏幕半径的哪个位置开始压（0.45 表示中心 45% 不受影响）")]
        [Range(0f, 1f)] public float vignetteStart = 0.45f;

        public RenderPassEvent renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;

        Material m_Material;
        Mesh m_Quad;
        Texture3D m_Lut;
        string m_LutSignature;
        PostPass m_Pass;

        public override void Create()
        {
            if (postShader == null) postShader = Shader.Find("WeatherStreet/StylizedPost");

            if (m_Material == null && postShader != null)
                m_Material = new Material(postShader) { hideFlags = HideFlags.HideAndDontSave };

            if (m_Quad == null) m_Quad = BuildQuad();

            m_Pass = new PostPass(m_Material, m_Quad) { renderPassEvent = renderPassEvent };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!enable) return;
            if (m_Pass == null || m_Material == null || m_Quad == null) return;

            EnsureLut();

            m_Pass.Setup(m_Lut, tonemap, lutBlend, chroma, grain, vignette, vignetteStart);
            m_Pass.renderPassEvent = renderPassEvent;
            renderer.EnqueuePass(m_Pass);
        }

        /// <summary>调色参数变了才重建 LUT（每帧重建 3.3 万次太贵）。</summary>
        void EnsureLut()
        {
            string signature = StylizedColorGrade.Signature(grade);
            if (m_Lut != null && signature == m_LutSignature) return;

            if (m_Lut != null) SafeDestroy(m_Lut);
            m_Lut = StylizedColorGrade.Build(grade);
            m_LutSignature = signature;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                m_Pass?.Dispose();
                SafeDestroy(m_Material);
                SafeDestroy(m_Quad);
                SafeDestroy(m_Lut);
            }
            m_Pass = null;
            m_Material = null;
            m_Quad = null;
            m_Lut = null;
            m_LutSignature = null;
        }

        static void SafeDestroy(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Object.Destroy(obj);
            else Object.DestroyImmediate(obj);
        }

        static Mesh BuildQuad()
        {
            var mesh = new Mesh { name = "StylizedPostFullscreenQuad", hideFlags = HideFlags.HideAndDontSave };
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
        class PostPass : ScriptableRenderPass
        {
            static readonly int k_MainTex = Shader.PropertyToID("_MainTex");
            static readonly int k_Tonemap = Shader.PropertyToID("_Tonemap");
            static readonly int k_LutTex = Shader.PropertyToID("_LutTex");
            static readonly int k_LutBlend = Shader.PropertyToID("_LutBlend");
            static readonly int k_LutSize = Shader.PropertyToID("_LutSize");
            static readonly int k_Chroma = Shader.PropertyToID("_Chroma");
            static readonly int k_Grain = Shader.PropertyToID("_Grain");
            static readonly int k_Vignette = Shader.PropertyToID("_Vignette");
            static readonly int k_VignetteStart = Shader.PropertyToID("_VignetteStart");
            static readonly int k_TexelSize = Shader.PropertyToID("_PostTexelSize");
            static readonly int k_Temp = Shader.PropertyToID("_WeatherPostTemp");

            const int PassCopy = 0;
            const int PassPost = 1;

            readonly Material m_Material;
            readonly Mesh m_Quad;
            bool m_Logged;

            Texture3D m_Lut;
            float m_Tonemap;
            float m_LutBlend;
            float m_Chroma;
            float m_Grain;
            float m_Vignette;
            float m_VignetteStart;

            public PostPass(Material material, Mesh quad)
            {
                m_Material = material;
                m_Quad = quad;
                renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
            }

            public void Setup(Texture3D lut, float tonemap, float lutBlend, float chroma, float grain,
                              float vignette, float vignetteStart)
            {
                m_Lut = lut;
                m_Tonemap = tonemap;
                m_LutBlend = lutBlend;
                m_Chroma = chroma;
                m_Grain = grain;
                m_Vignette = vignette;
                m_VignetteStart = vignetteStart;
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                if (m_Material == null || m_Quad == null || m_Lut == null) return;

                var cameraData = renderingData.cameraData;

                // 只处理游戏相机：Scene view / 预览相机不需要，也避免它们和 Game view 抢临时 RT
                if (cameraData.cameraType != CameraType.Game) return;

                RenderTextureDescriptor desc = cameraData.cameraTargetDescriptor;
                desc.depthBufferBits = 0;
                // 临时 RT 必须是不带 MSAA 的普通纹理：MSAA 纹理不能当采样源，
                // 相机一旦开了 MSAA（URP 里虽然改用 SMAA，但 descriptor 仍可能带采样数）这里就会出问题。
                desc.msaaSamples = 1;
                desc.bindMS = false;
                desc.useMipMap = false;
                desc.autoGenerateMips = false;

                CommandBuffer cmd = CommandBufferPool.Get("WeatherStreet.StylizedPost");
                RTHandle src = cameraData.renderer.cameraColorTargetHandle;

                if (!m_Logged)
                {
                    m_Logged = true;
                    Debug.Log($"[WeatherStreet] 风格化后处理生效：Tonemap={m_Tonemap:F2} LUT={StylizedColorGrade.LutSize}^3 " +
                              $"blend={m_LutBlend:F2} 色差={m_Chroma:F2} 颗粒={m_Grain:F3} 暗角={m_Vignette:F2} " +
                              $"基准={desc.width}x{desc.height}");
                }

                // 材质参数（都用 material 而不是全局：参数通路只有一条，避免再踩 Bloom 那个坑）
                m_Material.SetFloat(k_Tonemap, m_Tonemap);
                m_Material.SetTexture(k_LutTex, m_Lut);
                m_Material.SetFloat(k_LutBlend, m_LutBlend);
                m_Material.SetFloat(k_LutSize, StylizedColorGrade.LutSize);
                m_Material.SetFloat(k_Chroma, m_Chroma);
                m_Material.SetFloat(k_Grain, m_Grain);
                m_Material.SetFloat(k_Vignette, m_Vignette);
                m_Material.SetFloat(k_VignetteStart, m_VignetteStart);
                m_Material.SetVector(k_TexelSize, new Vector4(1f / desc.width, 1f / desc.height, desc.width, desc.height));

                // 1) 相机颜色 -> 临时 RT（同一次 draw 不能既采样又写同一张 RT）
                cmd.GetTemporaryRT(k_Temp, desc, FilterMode.Bilinear);
                cmd.SetGlobalTexture(k_MainTex, src);
                cmd.SetRenderTarget(new RenderTargetIdentifier(k_Temp));
                cmd.DrawMesh(m_Quad, Matrix4x4.identity, m_Material, 0, PassCopy);

                // 2) 临时 RT -> 相机颜色（uber pass）
                cmd.SetGlobalTexture(k_MainTex, k_Temp);
                cmd.SetRenderTarget(src, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                cmd.DrawMesh(m_Quad, Matrix4x4.identity, m_Material, 0, PassPost);

                cmd.ReleaseTemporaryRT(k_Temp);

                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
            }

            public void Dispose() { }
        }
    }
}
