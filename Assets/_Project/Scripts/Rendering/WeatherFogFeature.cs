using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace WeatherStreet.Rendering
{
    /// <summary>
    /// 全屏雾 / 体积雾后处理（URP Renderer Feature）。
    ///
    /// 为什么不用 URP 自带的 Lighting Settings > Fog：
    /// 自带雾是逐物体的顶点/片元雾，天空盒和远景不会正确地被雾吞掉，
    /// 也没法做高度衰减和前向散射。我们这里用"深度重建 + 解析积分"自己做一遍，
    /// 这样它才是一个能推导、能讲清楚的算法，而不是一个勾选框。
    ///
    /// 执行位置在 BeforeRenderingPostProcessing：雾在 Bloom 之前合成，
    /// 于是雾里的灯光会自然地发光（这一点很关键，夜景全靠它）。
    /// </summary>
    [System.Serializable]
    public class WeatherFogFeature : ScriptableRendererFeature
    {
        [Tooltip("留空会自动 Shader.Find(\"WeatherStreet/WeatherFog\")")]
        public Shader fogShader;

        [Tooltip("插入位置：默认在后处理之前")]
        public RenderPassEvent renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;

        [Tooltip("如果雾的远近看起来上下颠倒（不同图形 API 的深度纹理朝向差异），勾上它")]
        public bool flipDepthY;

        [Tooltip("雾在天空方向最多累积多远（相对远平面的比例）。0 = 天空完全不被雾影响")]
        [Range(0f, 1f)] public float skyFogScale = 0.25f;

        Material m_Material;
        Mesh m_Quad;
        WeatherFogPass m_Pass;

        public override void Create()
        {
            if (fogShader == null) fogShader = Shader.Find("WeatherStreet/WeatherFog");

            if (m_Material == null && fogShader != null)
                m_Material = new Material(fogShader) { hideFlags = HideFlags.HideAndDontSave };

            if (m_Quad == null) m_Quad = BuildFullscreenQuad();

            m_Pass = new WeatherFogPass(m_Material, m_Quad) { renderPassEvent = renderPassEvent };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (m_Pass == null || m_Material == null || m_Quad == null) return;

            m_Pass.renderPassEvent = renderPassEvent;
            m_Pass.Setup(flipDepthY, skyFogScale);
            renderer.EnqueuePass(m_Pass);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SafeDestroy(m_Material);
                SafeDestroy(m_Quad);
            }
            m_Material = null;
            m_Quad = null;
        }

        static void SafeDestroy(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Object.Destroy(obj);
            else Object.DestroyImmediate(obj);
        }

        /// <summary>
        /// 自己搭一个全屏四边形。不用 Blitter / CoreUtils 是为了少依赖 URP 版本间的 API 变动，
        /// 顶点着色器里把 uv 直接映射到裁剪空间，行为完全可控。
        /// </summary>
        static Mesh BuildFullscreenQuad()
        {
            var mesh = new Mesh { name = "WeatherFogFullscreenQuad", hideFlags = HideFlags.HideAndDontSave };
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
        class WeatherFogPass : ScriptableRenderPass
        {
            static readonly int k_InvViewProj = Shader.PropertyToID("_Fog_InvViewProj");
            static readonly int k_CameraPos = Shader.PropertyToID("_Fog_CameraPosition");
            static readonly int k_FlipY = Shader.PropertyToID("_Fog_FlipDepthY");
            static readonly int k_FarPlane = Shader.PropertyToID("_Fog_FarPlane");
            static readonly int k_SkyScale = Shader.PropertyToID("_Fog_SkyFogScale");

            readonly Material m_Material;
            readonly Mesh m_Quad;
            bool m_FlipY;
            float m_SkyScale;

            public WeatherFogPass(Material material, Mesh quad)
            {
                m_Material = material;
                m_Quad = quad;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                // 让 URP 为这个相机准备 _CameraDepthTexture
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public void Setup(bool flipY, float skyScale)
            {
                m_FlipY = flipY;
                m_SkyScale = skyScale;
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                if (m_Material == null || m_Quad == null) return;

                var cameraData = renderingData.cameraData;
                if (cameraData.cameraType == CameraType.Preview ||
                    cameraData.cameraType == CameraType.Reflection) return;

                // 反射相机不参与全屏雾：否则会对反射结果二次加雾（计划书 §5.2.7 对策）
                if (cameraData.camera.GetComponent<ReflectionCameraMarker>() != null) return;

                Camera camera = cameraData.camera;

                // 自己算逆视投影矩阵：全屏 blit 时 UNITY_MATRIX_I_VP 不保证等于当前相机
                Matrix4x4 gpuProj = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true);
                Matrix4x4 viewProj = gpuProj * camera.worldToCameraMatrix;

                m_Material.SetMatrix(k_InvViewProj, viewProj.inverse);
                m_Material.SetVector(k_CameraPos, camera.transform.position);
                m_Material.SetFloat(k_FlipY, m_FlipY ? 1f : 0f);
                m_Material.SetFloat(k_FarPlane, camera.farClipPlane);
                m_Material.SetFloat(k_SkyScale, m_SkyScale);

                CommandBuffer cmd = CommandBufferPool.Get("WeatherStreet.Fog");
                cmd.SetRenderTarget(cameraData.renderer.cameraColorTargetHandle,
                                    RenderBufferLoadAction.Load,
                                    RenderBufferStoreAction.Store);
                cmd.DrawMesh(m_Quad, Matrix4x4.identity, m_Material, 0, 0);
                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
            }
        }
    }
}
