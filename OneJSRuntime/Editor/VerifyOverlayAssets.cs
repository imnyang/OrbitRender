using System;
using System.IO;
using System.Linq;
using OrbitRender.OneJsRuntime;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

public static class VerifyOverlayAssets
{
    public static void Run()
    {
        var path = Environment.GetEnvironmentVariable("ORBIT_OVERLAY_TEST_BUNDLE");
        if (!File.Exists(path)) throw new InvalidOperationException("Missing test bundle.");
        PanelSettings previous = null;
        try
        {
            for (var i = 0; i < 30; i++)
            {
                var next = OverlayAssets.CreatePanel(path);
                // Open the next panel before the old host's deferred destruction.
                // The old implementation loaded the same bundle a second time here.
                if (previous != null) Object.DestroyImmediate(previous);
                previous = next;
                RequirePanel(previous);
                var bundles = AssetBundle.GetAllLoadedAssetBundles().Count(bundle =>
                    bundle.GetAllAssetNames().Contains("assets/orbitpanel.asset"));
                if (bundles != 1) throw new InvalidOperationException("Expected one shared UI bundle, found " + bundles);
            }
            // Mod unload must not destroy resources still used by detached panels.
            OverlayAssets.Release();
            RequirePanel(previous);
            var reopened = OverlayAssets.CreatePanel(path);
            Object.DestroyImmediate(previous);
            previous = reopened;
            RequirePanel(previous);
            Debug.Log("OrbitRender asset lifecycle PASS: 30 overlapping opens, delayed old-panel cleanup, release and reopen, live font resources.");
        }
        finally
        {
            if (previous != null) Object.DestroyImmediate(previous);
            OverlayAssets.Release();
        }
    }

    private static void RequirePanel(PanelSettings panel)
    {
        if (panel == null || panel.themeStyleSheet == null || panel.textSettings == null || panel.textSettings.defaultFontAsset == null)
            throw new InvalidOperationException("A live overlay lost its shared theme or font.");
    }
}
