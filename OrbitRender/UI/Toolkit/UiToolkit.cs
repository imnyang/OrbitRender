using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace OrbitRender.UI.Toolkit
{
    // One UI Toolkit panel (a GameObject with a UIDocument) sharing the mod's stylesheet.
    internal sealed class UiRoot
    {
        internal readonly GameObject GameObject;
        internal readonly VisualElement Root;
        private readonly PanelSettings panel;

        internal UiRoot(GameObject gameObject, VisualElement root, PanelSettings panel)
        {
            GameObject = gameObject; Root = root; this.panel = panel;
        }

        internal void Destroy()
        {
            if (GameObject != null) { GameObject.SetActive(false); Object.Destroy(GameObject); }
            if (panel != null) Object.Destroy(panel);
        }
    }

    // Loads the UI asset bundle once and creates panels from it. Every OrbitRender
    // surface (export sidebar, modals, toasts, render progress, completion player)
    // goes through here so they share one stylesheet and one set of components.
    internal static class UiToolkit
    {
        private static AssetBundle bundle;
        private static PanelSettings template;
        private static StyleSheet styles;
        private static readonly Dictionary<string, VisualTreeAsset> exportTemplates = new Dictionary<string, VisualTreeAsset>();
        internal static Texture2D Logo { get; private set; }
        internal static Texture2D Folder { get; private set; }

        private static void LoadBundle()
        {
            if (bundle != null) return;
            string platform;
            switch (Application.platform)
            {
                case RuntimePlatform.WindowsPlayer: platform = "windows-x64"; break;
                case RuntimePlatform.LinuxPlayer: platform = "linux-x64"; break;
                case RuntimePlatform.OSXPlayer: platform = "macos"; break;
                default:
                    throw new NotSupportedException("UI Toolkit bundle is not available for platform: " + Application.platform);
            }
            bundle = AssetBundle.LoadFromFile(Path.Combine(Main.Entry.Path, "ui", platform, "ui.bundle"));
            if (bundle == null) throw new IOException("UI Toolkit bundle could not be loaded.");
        }

        // Render shaders ship in the same per-platform bundle as the UI.
        internal static Shader LoadShader(string name)
        {
            LoadBundle();
            return bundle.LoadAsset<Shader>("Assets/" + name + ".shader");
        }

        private static void Load()
        {
            if (bundle != null && template != null && styles != null) return;
            LoadBundle();
            template = bundle.LoadAsset<PanelSettings>("Assets/OrbitPanel.asset");
            styles = bundle.LoadAsset<StyleSheet>("Assets/Overlay.uss");
            Logo = bundle.LoadAsset<Texture2D>("Assets/Logo.png");
            Folder = bundle.LoadAsset<Texture2D>("Assets/Folder.png");
            if (template == null) throw new IOException("UI Toolkit panel asset is missing.");
            if (styles == null) throw new IOException("Overlay stylesheet is missing.");
        }

        internal static VisualTreeAsset ExportTemplate(string name)
        {
            Load();
            if (!exportTemplates.TryGetValue(name, out var asset))
            {
                asset = bundle.LoadAsset<VisualTreeAsset>("Assets/" + name + ".uxml");
                if (asset == null) throw new IOException("Missing UI bundle template: " + name);
                exportTemplates.Add(name, asset);
            }
            return asset;
        }

        internal static UiRoot Create(string name, int sortingOrder)
        {
            Load();
            EnsureEventSystem();
            var gameObject = new GameObject(name);
            Object.DontDestroyOnLoad(gameObject);
            var panel = Object.Instantiate(template);
            panel.sortingOrder = sortingOrder;
            var document = gameObject.AddComponent<UIDocument>();
            document.panelSettings = panel;
            document.sortingOrder = sortingOrder;
            var root = document.rootVisualElement;
            root.AddToClassList("orbit");
            root.pickingMode = PickingMode.Ignore;
            root.styleSheets.Add(styles);
            // Popups (dropdown lists) attach to the panel root, outside our own tree.
            if (root.panel != null) root.panel.visualTree.styleSheets.Add(styles);
            else root.RegisterCallback<AttachToPanelEvent>(e => e.destinationPanel.visualTree.styleSheets.Add(styles));
            return new UiRoot(gameObject, root, panel);
        }

        internal static void Dispose()
        {
            if (bundle != null) bundle.Unload(false);
            bundle = null; template = null; styles = null; exportTemplates.Clear(); Logo = Folder = null;
            UiIcons.Dispose();
        }

        private static void EnsureEventSystem()
        {
            if (EventSystem.current != null) return;
            var go = new GameObject("OrbitRender.EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            Object.DontDestroyOnLoad(go);
        }

        // Handy builders shared by the surfaces.
        internal static Label Text(string value, string className = null)
        {
            var label = new Label(value ?? string.Empty);
            AddClasses(label, className);
            return label;
        }

        internal static Button Button(string caption, Action action, bool primary = false)
        {
            var button = new Button(() => action?.Invoke()) { text = caption };
            if (primary) button.AddToClassList("primary");
            return button;
        }

        internal static VisualElement Div(string className)
        {
            var element = new VisualElement();
            AddClasses(element, className);
            return element;
        }

        // Accepts several space-separated classes, like an HTML class attribute.
        internal static void AddClasses(VisualElement element, string classNames)
        {
            if (string.IsNullOrEmpty(classNames)) return;
            foreach (var name in classNames.Split(' '))
                if (name.Length > 0) element.AddToClassList(name);
        }
    }

    // Small icons drawn at runtime so the DLL needs no extra image assets and
    // the shapes stay crisp at any panel scale.
    internal static class UiIcons
    {
        private static Texture2D down, check, play, pause, expand, collapse;

        internal static Texture2D Down => down != null ? down : (down = Draw(new[] { new Vector2(.2f, .38f), new Vector2(.5f, .66f), new Vector2(.8f, .38f) }, .1f));
        internal static Texture2D Check => check != null ? check : (check = Draw(new[] { new Vector2(.18f, .5f), new Vector2(.42f, .26f), new Vector2(.82f, .74f) }, .1f));
        internal static Texture2D Play => play != null ? play : (play = Fill(new[] { new Vector2(.28f, .14f), new Vector2(.28f, .86f), new Vector2(.84f, .5f) }));
        internal static Texture2D Pause => pause != null ? pause : (pause = Bars());
        internal static Texture2D Expand => expand != null ? expand : (expand = Corners(true));
        internal static Texture2D Collapse => collapse != null ? collapse : (collapse = Corners(false));

        internal static void Dispose()
        {
            foreach (var texture in new[] { down, check, play, pause, expand, collapse })
                if (texture != null) Object.Destroy(texture);
            down = check = play = pause = expand = collapse = null;
        }

        private const int Size = 64;

        private static Texture2D Create(Func<float, float, float> coverage)
        {
            var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, true) {
                name = "OrbitRender icon", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var pixels = new Color[Size * Size];
            for (var y = 0; y < Size; y++)
                for (var x = 0; x < Size; x++)
                    pixels[y * Size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(coverage((x + .5f) / Size, (y + .5f) / Size)));
            texture.SetPixels(pixels);
            texture.Apply(true);
            return texture;
        }

        private static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            var t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return Vector2.Distance(p, a + ab * t);
        }

        // A polyline with round caps. Points are in 0..1 with y up.
        private static Texture2D Draw(Vector2[] points, float halfWidth)
        {
            return Create((x, y) => {
                var distance = float.MaxValue;
                for (var i = 0; i + 1 < points.Length; i++)
                    distance = Mathf.Min(distance, SegmentDistance(new Vector2(x, y), points[i], points[i + 1]));
                return (halfWidth - distance) * Size + .5f;
            });
        }

        private static Texture2D Fill(Vector2[] triangle)
        {
            return Create((x, y) => {
                var p = new Vector2(x, y);
                float Sign(Vector2 a, Vector2 b, Vector2 c) => (a.x - c.x) * (b.y - c.y) - (b.x - c.x) * (a.y - c.y);
                var d1 = Sign(p, triangle[0], triangle[1]); var d2 = Sign(p, triangle[1], triangle[2]); var d3 = Sign(p, triangle[2], triangle[0]);
                var negative = d1 < 0 || d2 < 0 || d3 < 0; var positive = d1 > 0 || d2 > 0 || d3 > 0;
                return negative && positive ? 0f : 1f;
            });
        }

        private static Texture2D Bars()
        {
            return Create((x, y) => (x > .22f && x < .42f || x > .58f && x < .78f) && y > .16f && y < .84f ? 1f : 0f);
        }

        // Four L-shaped corners: arms point to the centre when entering fullscreen,
        // away from it when leaving.
        private static Texture2D Corners(bool enter)
        {
            var arm = .24f; var inset = enter ? .14f : .34f; var half = .06f; var direction = enter ? 1f : -1f;
            return Create((x, y) => {
                var best = float.MaxValue;
                for (var i = 0; i < 4; i++)
                {
                    var sx = (i & 1) == 0 ? 1f : -1f; var sy = (i & 2) == 0 ? 1f : -1f;
                    var corner = new Vector2(.5f + sx * (.5f - inset), .5f + sy * (.5f - inset));
                    var a = corner + new Vector2(-sx * arm * direction, 0f);
                    var b = corner + new Vector2(0f, -sy * arm * direction);
                    var p = new Vector2(x, y);
                    best = Mathf.Min(best, SegmentDistance(p, a, corner), SegmentDistance(p, corner, b));
                }
                return (half - best) * Size + .5f;
            });
        }
    }
}
