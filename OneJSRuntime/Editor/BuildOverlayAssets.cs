using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

public static class BuildOverlayAssets
{
    public static void Build()
    {
        var font = AssetDatabase.LoadAssetAtPath<Font>("Assets/Orbit-Regular.ttf");
        if (font == null) throw new InvalidOperationException("Orbit font was not imported.");
        AssetDatabase.DeleteAsset("Assets/OrbitPanel.asset");
        AssetDatabase.DeleteAsset("Assets/OrbitText.asset");
        AssetDatabase.DeleteAsset("Assets/OrbitFont.asset");
        var fontAsset = FontAsset.CreateFontAsset(font);
        AssetDatabase.CreateAsset(fontAsset, "Assets/OrbitFont.asset");
        // Persist the dynamic atlas and materials as well as the font asset.
        foreach (var texture in fontAsset.atlasTextures)
            if (texture != null) AssetDatabase.AddObjectToAsset(texture, fontAsset);
        if (fontAsset.material != null) AssetDatabase.AddObjectToAsset(fontAsset.material, fontAsset);
        var text = ScriptableObject.CreateInstance<PanelTextSettings>();
        text.defaultFontAsset = fontAsset;
        AssetDatabase.CreateAsset(text, "Assets/OrbitText.asset");
        var panel = ScriptableObject.CreateInstance<PanelSettings>();
        panel.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>("Assets/Default.tss");
        panel.textSettings = text;
        panel.scaleMode = PanelScaleMode.ConstantPixelSize;
        panel.scale = 1;
        panel.sortingOrder = 32760;
        AssetDatabase.CreateAsset(panel, "Assets/OrbitPanel.asset");
        AssetDatabase.SaveAssets();
        var output = Environment.GetEnvironmentVariable("ORBIT_OVERLAY_ASSET_OUTPUT");
        if (string.IsNullOrEmpty(output)) throw new InvalidOperationException("Missing asset output directory.");
        BuildTarget[] targets = { BuildTarget.StandaloneWindows64, BuildTarget.StandaloneLinux64, BuildTarget.StandaloneOSX };
        string[] names = { "windows-x64", "linux-x64", "macos" };
        for (var i = 0; i < targets.Length; i++)
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, targets[i]))
                throw new InvalidOperationException("Install Unity build support for " + names[i]);
            var folder = Path.Combine(output, names[i]);
            Directory.CreateDirectory(folder);
            var manifest = BuildPipeline.BuildAssetBundles(folder, new[] {
                new AssetBundleBuild { assetBundleName = "ui.bundle", assetNames = new[] { "Assets/OrbitPanel.asset" } }
            }, BuildAssetBundleOptions.ChunkBasedCompression, targets[i]);
            if (manifest == null) throw new InvalidOperationException("Asset bundle failed: " + names[i]);
            if (targets[i] == BuildTarget.StandaloneWindows64 && Application.platform == RuntimePlatform.WindowsEditor)
            {
                var verified = AssetBundle.LoadFromFile(Path.Combine(folder, "ui.bundle"));
                if (verified == null) throw new InvalidOperationException("The built UI bundle cannot be loaded.");
                try
                {
                    if (verified.LoadAsset<PanelSettings>("Assets/OrbitPanel.asset") == null)
                        throw new InvalidOperationException("The built UI bundle has no panel settings.");
                }
                finally { verified.Unload(true); }
            }
        }
    }
}
