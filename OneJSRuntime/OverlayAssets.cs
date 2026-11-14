using System;
using System.IO;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace OrbitRender.OneJsRuntime
{
    public static class OverlayAssets
    {
        private static AssetBundle bundle;
        private static PanelSettings template;
        private static string loadedPath;

        public static PanelSettings CreatePanel(string path)
        {
            path = Path.GetFullPath(path);
            if (bundle == null || template == null || !string.Equals(path, loadedPath, StringComparison.Ordinal))
            {
                Release();
                var candidate = AssetBundle.LoadFromFile(path);
                if (candidate == null) throw new IOException("OneJS UI assets could not be loaded: " + path);
                try
                {
                    var panel = candidate.LoadAsset<PanelSettings>("Assets/OrbitPanel.asset");
                    if (panel == null) throw new IOException("OneJS panel settings are missing from the UI bundle.");
                    bundle = candidate;
                    template = panel;
                    loadedPath = path;
                }
                catch
                {
                    candidate.Unload(false);
                    throw;
                }
            }
            return Object.Instantiate(template);
        }

        public static void Release()
        {
            var previous = bundle;
            bundle = null;
            template = null;
            loadedPath = null;
            // Closing a window defers its destruction. Its fonts must survive a
            // mod unload or replacement until all detached panels are destroyed.
            if (previous != null) previous.Unload(false);
        }
    }
}
