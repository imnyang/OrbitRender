using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class BuildUiAssets
{
    private static readonly string[] AllPlatforms = { "windows-x64", "linux-x64", "macos" };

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

        var platforms = ResolvePlatforms(Environment.GetEnvironmentVariable("ORBIT_UI_TOOLKIT_PLATFORMS"));
        foreach (var platform in platforms)
        {
            var target = TargetFor(platform);
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, target))
                throw new InvalidOperationException("Install Unity build support for " + platform);
            var folder = Path.Combine(output, platform);
            Directory.CreateDirectory(folder);
            var manifest = BuildPipeline.BuildAssetBundles(folder, new[] {
                new AssetBundleBuild { assetBundleName = "ui.bundle", assetNames = bundleAssets }
            }, BuildAssetBundleOptions.ChunkBasedCompression, target);
            if (manifest == null) throw new InvalidOperationException("UI Toolkit asset bundle failed: " + platform);
        }
    }

    private static List<string> ResolvePlatforms(string requested)
    {
        if (string.IsNullOrWhiteSpace(requested)) requested = "current";
        requested = requested.Trim();

        var platforms = new List<string>();
        if (requested.Equals("current", StringComparison.OrdinalIgnoreCase))
        {
            platforms.Add(CurrentPlatform());
        }
        else if (requested.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            platforms.AddRange(AllPlatforms);
        }
        else
        {
            foreach (var raw in requested.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var platform = raw.Trim();
                if (Array.IndexOf(AllPlatforms, platform) < 0)
                    throw new InvalidOperationException("Unsupported UI Toolkit platform: " + platform);
                if (!platforms.Contains(platform)) platforms.Add(platform);
            }
        }

        if (platforms.Count == 0) throw new InvalidOperationException("No UI Toolkit platforms were selected.");
        return platforms;
    }

    private static string CurrentPlatform()
    {
        switch (Application.platform)
        {
            case RuntimePlatform.WindowsEditor:
                return "windows-x64";
            case RuntimePlatform.OSXEditor:
                return "macos";
            case RuntimePlatform.LinuxEditor:
                return "linux-x64";
            default:
                throw new InvalidOperationException("Unsupported Unity editor platform: " + Application.platform);
        }
    }

    private static BuildTarget TargetFor(string platform)
    {
        switch (platform)
        {
            case "windows-x64":
                return BuildTarget.StandaloneWindows64;
            case "linux-x64":
                return BuildTarget.StandaloneLinux64;
            case "macos":
                return BuildTarget.StandaloneOSX;
            default:
                throw new InvalidOperationException("Unsupported UI Toolkit platform: " + platform);
        }
    }
}
