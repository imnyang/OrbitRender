using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class BuildUiAssets
{
    public static void Build()
    {
        var theme = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>("Assets/Default.tss");
        if (theme == null) throw new InvalidOperationException("The Unity default runtime theme was not imported.");
        AssetDatabase.DeleteAsset("Assets/OrbitPanel.asset");
        var panel = ScriptableObject.CreateInstance<PanelSettings>();
        panel.themeStyleSheet = theme;
        panel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
        panel.referenceResolution = new Vector2Int(1920, 1080);
        panel.sortingOrder = 32760;
        AssetDatabase.CreateAsset(panel, "Assets/OrbitPanel.asset");
        AssetDatabase.SaveAssets();

        var output = Environment.GetEnvironmentVariable("ORBIT_UI_TOOLKIT_ASSET_OUTPUT");
        if (string.IsNullOrEmpty(output)) throw new InvalidOperationException("Missing UI Toolkit asset output directory.");
        BuildTarget[] targets = { BuildTarget.StandaloneWindows64, BuildTarget.StandaloneLinux64, BuildTarget.StandaloneOSX };
        string[] names = { "windows-x64", "linux-x64", "macos" };
        for (var i = 0; i < targets.Length; i++)
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, targets[i]))
                throw new InvalidOperationException("Install Unity build support for " + names[i]);
            var folder = Path.Combine(output, names[i]);
            Directory.CreateDirectory(folder);
            var manifest = BuildPipeline.BuildAssetBundles(folder, new[] {
                new AssetBundleBuild { assetBundleName = "ui.bundle", assetNames = new[] { "Assets/OrbitPanel.asset", "Assets/Overlay.uss", "Assets/Logo.png", "Assets/Folder.png" } }
            }, BuildAssetBundleOptions.ChunkBasedCompression, targets[i]);
            if (manifest == null) throw new InvalidOperationException("UI Toolkit asset bundle failed: " + names[i]);
        }
    }
}
