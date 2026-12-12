using System.IO;
using UnityEditor;
using UnityEngine;

// VNyan loads the asset named "vnyanitem" and expects its root to be called VNyanTemp.
public static class ShadowStudioBuild
{
    public static void Build()
    {
        AssetDatabase.Refresh();
        const string prefab = "Assets/VNyanTemp.prefab";
        GameObject go = new GameObject("VNyanTemp");
        ShadowStudio.ShadowStudioPlugin p = go.AddComponent<ShadowStudio.ShadowStudioPlugin>();
        p.overlayShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/ShadowOverlay.shader");
        if (p.overlayShader == null) { Debug.LogError("overlay shader missing"); EditorApplication.Exit(3); return; }
        PrefabUtility.SaveAsPrefabAsset(go, prefab);
        Object.DestroyImmediate(go);
        AssetDatabase.SaveAssets();
        AssetBundleBuild abb = new AssetBundleBuild
        {
            assetBundleName = "shadowstudio",
            assetNames = new[] { prefab },
            addressableNames = new[] { "vnyanitem" }
        };
        Directory.CreateDirectory("AssetBundles");
        if (BuildPipeline.BuildAssetBundles("AssetBundles", new[] { abb }, BuildAssetBundleOptions.None, BuildTarget.StandaloneWindows64) == null)
        {
            EditorApplication.Exit(2);
            return;
        }
        File.Copy("AssetBundles/shadowstudio", "AssetBundles/ShadowStudio.vnobj", true);
        EditorApplication.Exit(0);
    }
}
