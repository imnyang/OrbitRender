using System;
using System.IO;
using UnityEditor;
using UnityEngine.UIElements;

public static class BuildUiAssets
{
    public static void Build()
    {
        const string panelPath = "Assets/OrbitPanel.asset";
        var templates = new[] { "Assets/ExportSidebar.uxml", "Assets/ExportSection.uxml", "Assets/ExportBottomBar.uxml" };
        foreach (var path in templates)
        {
            var asset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(path);
            if (asset == null || asset.importedWithErrors)
                throw new InvalidOperationException("Could not import the export template " + path);
        }
        var assets = new[] { panelPath, "Assets/Overlay.uss", "Assets/Logo.png", "Assets/Folder.png", "Assets/Nv12.shader" };
        var bundleAssets = new string[assets.Length + templates.Length];
        assets.CopyTo(bundleAssets, 0);
        templates.CopyTo(bundleAssets, assets.Length);
        var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(panelPath);
        if (panel == null || panel.themeStyleSheet == null)
            throw new InvalidOperationException("The UI Toolkit panel or its runtime theme could not be loaded.");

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
                new AssetBundleBuild { assetBundleName = "ui.bundle", assetNames = bundleAssets }
            }, BuildAssetBundleOptions.ChunkBasedCompression, targets[i]);
            if (manifest == null) throw new InvalidOperationException("UI Toolkit asset bundle failed: " + names[i]);
        }
    }
}
