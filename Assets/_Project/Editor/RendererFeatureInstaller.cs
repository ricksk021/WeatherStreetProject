using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using WeatherStreet.Rendering;

namespace WeatherStreet.EditorTools
{
    /// <summary>
    /// 通用 Renderer Feature 安装器（把原先只服务雾效的 TryInstallFogFeature 泛化）。
    ///
    /// 为什么需要它：URP 没有公开 API 能在 Asset 上加自定义 Renderer Feature，
    /// 官方做法就是 SerializedObject 直接改 `m_RendererDataList` → `m_RendererFeatures` 数组。
    /// 这里把那段搬过来做成泛型，任何 ScriptableRendererFeature 都能一键装。
    ///
    /// 幂等：已经装过就直接返回现有实例，不会重复挂。
    /// 失败时不抛异常，只打印手动安装步骤 —— 没装上不影响其它功能，只是少一层效果。
    /// </summary>
    public static class RendererFeatureInstaller
    {
        public static T Ensure<T>(bool verbose = true) where T : ScriptableRendererFeature
        {
            try
            {
                var rp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                if (rp == null)
                {
                    LogManual(typeof(T).Name, "当前渲染管线不是 URP");
                    return null;
                }

                var rpSO = new SerializedObject(rp);
                var rendererList = rpSO.FindProperty("m_RendererDataList");
                if (rendererList == null || rendererList.arraySize == 0)
                {
                    LogManual(typeof(T).Name, "找不到 Renderer Data 列表");
                    return null;
                }

                var data = rendererList.GetArrayElementAtIndex(0).objectReferenceValue as ScriptableRendererData;
                if (data == null)
                {
                    LogManual(typeof(T).Name, "Renderer Data 为空");
                    return null;
                }

                var dataSO = new SerializedObject(data);

                // 已经装过？（URP 自己也有同类型去重，这里先查更友好）
                var features = dataSO.FindProperty("m_RendererFeatures");
                if (features == null)
                {
                    LogManual(typeof(T).Name, "找不到 m_RendererFeatures 字段");
                    return null;
                }
                for (int i = 0; i < features.arraySize; i++)
                {
                    if (features.GetArrayElementAtIndex(i).objectReferenceValue is T existing)
                    {
                        if (verbose) Debug.Log($"[WeatherStreet] {typeof(T).Name} 已经装在 {data.name} 上了，跳过。");
                        return existing;
                    }
                }

                var feature = ScriptableObject.CreateInstance<T>();
                feature.name = typeof(T).Name;
                AssetDatabase.AddObjectToAsset(feature, data);
                AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(data));

                dataSO.Update();
                features = dataSO.FindProperty("m_RendererFeatures");
                int index = features.arraySize;
                features.arraySize = index + 1;
                features.GetArrayElementAtIndex(index).objectReferenceValue = feature;
                dataSO.ApplyModifiedPropertiesWithoutUndo();

                // 关键：不 SetDirty 的话 Renderer 不会重建，新 Feature 要等下一次域重载才生效
                data.SetDirty();
                EditorUtility.SetDirty(data);
                AssetDatabase.SaveAssets();

                if (verbose) Debug.Log($"[WeatherStreet] 已把 {typeof(T).Name} 装到 {data.name} 上。");
                return feature;
            }
            catch (Exception e)
            {
                LogManual(typeof(T).Name, e.Message);
                return null;
            }
        }

        static void LogManual(string typeName, string reason)
        {
            Debug.LogWarning(
                $"[WeatherStreet] 没能自动安装 {typeName}（{reason}）。\n" +
                "手动安装（30 秒）：\n" +
                "  1. 在 Project 窗口选中你的 URP Renderer Data 资产（Assets/Settings/ 下）\n" +
                "  2. Inspector 底部点 Add Renderer Feature\n" +
                $"  3. 选 {typeName}\n" +
                "没装它不影响其它功能，只是少一层效果。");
        }

        [MenuItem("Tools/WeatherStreet/③ 安装 / 检查风格化后处理 Feature（LUT+色差+颗粒+暗角）", priority = 3)]
        public static void InstallStylizedPost()
        {
            var feature = Ensure<StylizedPostFeature>();
            if (feature != null)
                Debug.Log("[WeatherStreet] 风格化后处理就绪。它是 Renderer Data 上的资产，参数在 Inspector 里改，" +
                          "或按 F1 用面板改（面板会直接改这个实例）。");
        }
    }
}
