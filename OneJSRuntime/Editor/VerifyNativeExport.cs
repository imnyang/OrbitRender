using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using OneJS;
using Puerts;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

public sealed class ExportTestBridge : MonoBehaviour
{
    public readonly List<string> commands = new List<string>();
    public string directory;
    private int tab;
    public string GetView() => File.ReadAllText(Path.Combine(directory, tab + ".json"));
    public string Dispatch(string json)
    {
        commands.Add(json);
        if (json.Contains("\"action\":\"tab\"")) tab = int.Parse(Regex.Match(json, "\"value\":(\\d+)").Groups[1].Value);
        return GetView();
    }
    public void Close() => commands.Add("close");
}

public static class VerifyNativeExport
{
    [DllImport("kernel32", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibrary(string path, IntPtr file, uint flags);
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static ScriptEngine layoutEngine;

    public static void Run()
    {
        var workspace = Environment.GetEnvironmentVariable("ORBIT_EXPORT_TEST_ROOT");
        var native = Path.Combine(workspace, "packages/OneJS/Puerts/Plugins/x86_64/puerts.dll");
        if (LoadLibrary(native, IntPtr.Zero, 8) == IntPtr.Zero) throw new Exception("Native Puerts load failed.");
        var bundle = AssetBundle.LoadFromFile(Path.Combine(workspace, "OneJSRuntime/bin/Release/onejs/assets/windows-x64/ui.bundle"));
        if (bundle == null) throw new Exception("UI bundle load failed.");
        var panel = Object.Instantiate(bundle.LoadAsset<PanelSettings>("Assets/OrbitPanel.asset"));
        var root = new GameObject("Export UI Regression");
        root.SetActive(false);
        ScriptEngine engine = null;
        TextAsset preload = null;
        OrbitRender.OneJsRuntime.OverlayInput overlayInput = null;
        try
        {
            var document = root.AddComponent<UIDocument>(); document.panelSettings = panel;
            var bridge = root.AddComponent<ExportTestBridge>(); bridge.directory = Path.Combine(workspace, "packages/ExportUiFixtures");
            engine = root.AddComponent<ScriptEngine>();
            layoutEngine = engine;
            engine.playerWorkingDirInfo = new PlayerWorkingDirInfo { relativePath = Path.Combine(workspace, "web/dist-onejs") };
            engine.dtsGenerator = new DTSGenerator { assemblies = new[] { "UnityEngine.UIElementsModule" } };
            using (var input = typeof(ScriptEngine).Assembly.GetManifestResourceStream("onejs/builtin.js"))
            using (var reader = new StreamReader(input)) preload = new TextAsset(reader.ReadToEnd());
            engine.preloads = new[] { preload }; engine.styleSheets = new StyleSheet[0];
            engine.globalObjects = new[] { new ObjectMappingPair(bridge, "orbitRender") };
            engine.SetJsEnvLoader(new Loader());
            root.SetActive(true);
            typeof(ScriptEngine).GetMethod("Awake", Private).Invoke(engine, null);
            typeof(ScriptEngine).GetMethod("OnEnable", Private).Invoke(engine, null);
            engine.Eval(File.ReadAllText(Path.Combine(workspace, "web/dist-onejs/app.js")), "export-regression.js");
            Tick(engine);
            var tree = document.rootVisualElement;
            if (tree == null || tree.Query<Button>().ToList().Count < 5) throw new Exception("Native export view did not render.");
            overlayInput = new OrbitRender.OneJsRuntime.OverlayInput(tree);
            var fields = 0;
            var buttons = 0;
            for (var tab = 0; tab < 5; tab++)
            {
                Click(tree.Query<Button>().ToList().Single(button => button.ClassListContains("orbit-tab") && button.text == new[] { "기본", "게임", "고급", "작업 목록", "출력" }[tab]));
                Tick(engine);
                if (Environment.GetEnvironmentVariable("ORBIT_EXPORT_CAPTURE_LAYOUT") == "1")
                    foreach (var size in new[] { new Vector2Int(375, 720), new Vector2Int(1280, 720), new Vector2Int(1920, 1080) })
                        CaptureLayout(tree, panel, workspace, tab, size);
                if (tab == 0 && Environment.GetEnvironmentVariable("ORBIT_EXPORT_CAPTURE_LAYOUT") == "1") VerifyInput(tree, overlayInput);
                var presetToggle = tree.Q<Button>(className: "orbit-preset-toggle");
                if (presetToggle != null) { Click(presetToggle); Tick(engine); if (tree.Q<TextField>("PresetName") == null) throw new Exception("Preset save form did not expand."); }
                foreach (var field in tree.Query<TextField>().ToList().Where(field => field.ClassListContains("orbit-field")))
                {
                    var before = bridge.commands.Count;
                    var next = field.value + "7";
                    using (var change = ChangeEvent<string>.GetPooled(field.value, next)) { change.target = field; field.SendEvent(change); }
                    Tick(engine); RequireField(bridge, before, field.name); fields++;
                    if (field.name == "OutputDirectory")
                        using (var blur = BlurEvent.GetPooled()) { blur.target = field; field.SendEvent(blur); }
                }
                foreach (var field in tree.Query<Toggle>().ToList().Where(field => field.ClassListContains("orbit-field")))
                {
                    var before = bridge.commands.Count;
                    using (var change = ChangeEvent<bool>.GetPooled(field.value, !field.value)) { change.target = field; field.SendEvent(change); }
                    Tick(engine); RequireField(bridge, before, field.name); fields++;
                }
                foreach (var field in tree.Query<DropdownField>().ToList().Where(field => field.ClassListContains("orbit-field")))
                {
                    if (field.choices == null || field.choices.Count < 2) continue;
                    var before = bridge.commands.Count;
                    var next = field.choices.First(value => value != field.value);
                    using (var change = ChangeEvent<string>.GetPooled(field.value, next)) { change.target = field; field.SendEvent(change); }
                    Tick(engine);
                    if (field.name != "") RequireField(bridge, before, field.name);
                    fields++;
                }
                foreach (var field in tree.Query<Slider>().ToList().Where(field => field.ClassListContains("orbit-field")))
                {
                    var before = bridge.commands.Count;
                    using (var change = ChangeEvent<float>.GetPooled(field.value, -6f)) { change.target = field; field.SendEvent(change); }
                    Tick(engine); RequireField(bridge, before, field.name); fields++;
                }
                foreach (var button in tree.Query<Button>().ToList().Where(button => button.ClassListContains("orbit-action") && !button.ClassListContains("orbit-tab") && !button.ClassListContains("orbit-close")))
                { if (button.ClassListContains("orbit-preset-toggle")) continue; Click(button); Tick(engine); buttons++; }
            }
            var expectedActions = new[] { "render-full", "render-selection", "queue-add-full", "queue-add-selection", "save-default", "preset-save", "browse-output", "output-save", "audio-preview", "recover-audio", "refresh-encoders", "queue-start", "queue-pause", "queue-clear", "queue-up", "queue-down", "queue-remove", "queue-open", "insert-variable", "filename-help" };
            foreach (var action in expectedActions)
                if (!bridge.commands.Any(command => command.Contains("\"action\":\"" + action + "\""))) throw new Exception("Native button did not dispatch: " + action);
            if (Environment.GetEnvironmentVariable("ORBIT_EXPORT_CAPTURE_LAYOUT") == "1")
            {
                Click(tree.Query<Button>().ToList().Single(button => button.ClassListContains("orbit-tab") && button.text == "기본")); Tick(engine);
                if (tree.Q<TextField>("PresetName") != null) { Click(tree.Q<Button>(className: "orbit-preset-toggle")); Tick(engine); }
                tree.Q<ScrollView>().scrollOffset = Vector2.zero;
                CaptureLayout(tree, panel, workspace, 0, new Vector2Int(1280, 720));
                var scroll = tree.Q<ScrollView>();
                var offset = Mathf.Min(80, scroll.verticalScroller.highValue);
                if (offset < 5) throw new Exception("Scroll fixture no longer exercises overflow.");
                scroll.scrollOffset = new Vector2(0, offset);
                var gameTab = tree.Query<Button>().ToList().Single(button => button.ClassListContains("orbit-tab") && button.text == "게임");
                gameTab.Focus();
                var beforeKeyboard = bridge.commands.Count;
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = gameTab; gameTab.SendEvent(submit); }
                System.Threading.Thread.Sleep(180);
                typeof(PanelSettings).Assembly.GetType("UnityEngine.UIElements.UIElementsRuntimeUtility")
                    .GetMethod("UpdatePanels", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Invoke(null, null);
                Tick(engine);
                if (!bridge.commands.Skip(beforeKeyboard).Any(command => command.Contains("\"action\":\"tab\""))) throw new Exception("Native tab did not respond to keyboard submit.");
                CaptureLayout(tree, panel, workspace, 1, new Vector2Int(1280, 720), "-keyboard");
                if (tree.Q<ScrollView>().scrollOffset.y > 1) throw new Exception("New tab inherited the previous tab's scroll.");
                Click(tree.Query<Button>().ToList().Single(button => button.ClassListContains("orbit-tab") && button.text == "기본")); Tick(engine);
                CaptureLayout(tree, panel, workspace, 0, new Vector2Int(1280, 720), "-restored");
                if (Mathf.Abs(tree.Q<ScrollView>().scrollOffset.y - offset) > 1) throw new Exception("Tab did not restore its scroll position: expected " + offset + ", actual " + tree.Q<ScrollView>().scrollOffset.y);
                Debug.Log("Native navigation PASS: keyboard submit changes tabs, new tabs start at the top, returning restores the previous scroll position.");
                tree.Q<ScrollView>().scrollOffset = Vector2.zero;
                CaptureLayout(tree, panel, workspace, 0, new Vector2Int(1280, 720));
                CaptureLayout(tree, panel, workspace, 0, new Vector2Int(568, 900));
                CaptureLayout(tree, panel, workspace, 0, new Vector2Int(1280, 720));
                var dropdown = tree.Query<DropdownField>().ToList().First(field => field.ClassListContains("orbit-field"));
                dropdown.GetType().GetMethod("ShowMenu", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(dropdown, null);
                CaptureLayout(tree, panel, workspace, 0, new Vector2Int(1280, 720), "-menu");
                var popup = tree.panel.visualTree.Q(className: "unity-base-dropdown__container-outer");
                if (popup == null || popup.resolvedStyle.backgroundColor.r > .2f) throw new Exception("Dropdown popup is missing or still uses a light surface.");
                if (!overlayInput.BlocksPointer(popup.worldBound.center)) throw new Exception("Dropdown popup input leaked into the editor.");
                Debug.Log("Native dark popup PASS: opened real DropdownField menu with a dark background.");
            }
            Click(tree.Query<Button>().ToList().Single(button => button.ClassListContains("orbit-close"))); Tick(engine);
            if (!bridge.commands.Contains("close")) throw new Exception("Close did not dispatch.");
            Debug.Log("Native export UI PASS: " + fields + " field changes, " + buttons + " button clicks, five tabs and every action dispatched through the actual OneJS bundle.");
        }
        finally
        {
            layoutEngine = null;
            overlayInput?.Dispose();
            if (engine != null && engine.JsEnv != null) { engine.Eval("document._doc.clearCache()"); engine.Dispose(); }
            Object.DestroyImmediate(root); Object.DestroyImmediate(panel);
            if (preload != null) Object.DestroyImmediate(preload);
            bundle.Unload(true);
        }
    }

    private static void Click(Button button)
    {
        using (var click = ClickEvent.GetPooled()) { click.target = button; button.SendEvent(click); }
    }
    private static void CaptureLayout(VisualElement tree, PanelSettings settings, string workspace, int tab, Vector2Int size, string suffix = "")
    {
        var utility = typeof(PanelSettings).Assembly.GetType("UnityEngine.UIElements.UIElementsRuntimeUtility");
        var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var texture = new RenderTexture(size.x, size.y, 24);
        texture.Create(); settings.targetTexture = texture;
        try
        {
            utility.GetMethod("UpdatePanels", flags).Invoke(null, null);
            var runtimePanel = tree.panel;
            var repaint = runtimePanel.GetType().GetMethod("Repaint", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var evt = new Event { type = EventType.Repaint };
            for (var i = 0; i < 3; i++)
            {
                utility.GetMethod("UpdatePanels", flags).Invoke(null, null);
                repaint.Invoke(runtimePanel, new object[] { evt });
                if (layoutEngine != null) Tick(layoutEngine);
            }
            runtimePanel.GetType().GetMethod("Render", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(runtimePanel, null);
            GL.Flush();
            var image = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active; RenderTexture.active = texture;
            image.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0); image.Apply(); RenderTexture.active = previous;
            File.WriteAllBytes(Path.Combine(workspace, "packages/export-layout-" + tab + "-" + size.x + suffix + ".png"), image.EncodeToPNG());
            Object.DestroyImmediate(image);
            var panelBounds = tree.Q(className: "orbit-panel").worldBound;
            if (Math.Abs(panelBounds.width - Math.Min(540, size.x * .95f)) > 1 || Math.Abs(panelBounds.height - size.y) > 1)
                throw new Exception("Panel does not fit the viewport: " + size + " " + panelBounds);
            var footer = tree.Q(className: "orbit-footer");
            if (footer.worldBound.yMax > size.y + 1 || footer.Query<Button>().ToList().Count != 2)
                throw new Exception("Export footer is clipped or contains extra actions.");
            foreach (var element in tree.Query<VisualElement>().ToList().Where(element => element.ClassListContains("orbit-field") || element.ClassListContains("orbit-tab")))
            {
                var hidden = false;
                for (var parent = element; parent != null; parent = parent.parent)
                    if (parent.resolvedStyle.display == DisplayStyle.None || parent is Foldout && !((Foldout)parent).value) { hidden = true; break; }
                if (hidden) continue;
                if (element.worldBound.height < 20 || element.worldBound.width < 20 || element.worldBound.x < -.5f || element.worldBound.xMax > panelBounds.xMax + 1)
                    throw new Exception("Field collapsed or overflows: " + element + " " + element.worldBound);
                if (element is Toggle && element.Q(className: "unity-base-field__input").worldBound.width < 18)
                    throw new Exception("Toggle input has no visible width.");
            }
            var width = tree.Q<TextField>("Width");
            var height = tree.Q<TextField>("Height");
            if (width != null && height != null && (Math.Abs(width.worldBound.y - height.worldBound.y) > 1 || width.worldBound.xMax > height.worldBound.x))
                throw new Exception("Resolution fields do not share a non-overlapping row.");
            Debug.Log("Native layout PASS: tab " + tab + ", " + size.x + "x" + size.y + ", panel " + panelBounds.width + "px, visible fields and two export actions fit.");
        }
        finally { settings.targetTexture = null; texture.Release(); Object.DestroyImmediate(texture); }
    }
    private static void VerifyInput(VisualElement tree, OrbitRender.OneJsRuntime.OverlayInput input)
    {
        var bounds = tree.Q(className: "orbit-panel").worldBound;
        var background = new Vector2(bounds.xMax + 100, 200);
        if (tree.panel.Pick(background) != null || input.BlocksPointer(background)) throw new Exception("Transparent game background still intercepts pointer input.");
        if (!input.BlocksPointer(new Vector2(bounds.x + 30, 60))) throw new Exception("Settings panel no longer intercepts pointer input.");
        var field = tree.Q<TextField>("Width");
        field.Focus();
        if (!input.BlocksInput(background, false) || input.BlocksPointer(background)) throw new Exception("Text focus must block shortcuts while allowing background wheel input.");
        if (input.BlocksInput(background, true)) throw new Exception("Background click did not release text focus.");
        field.CapturePointer(PointerId.mousePointerId);
        if (!input.BlocksPointer(background)) throw new Exception("Captured panel drag leaked into the editor.");
        field.ReleasePointer(PointerId.mousePointerId);
        if (input.BlocksPointer(background)) throw new Exception("Released panel drag still blocks the editor.");
        tree.Q<ScrollView>().scrollOffset = Vector2.zero;
        Debug.Log("Native overlay input PASS: background click/wheel pass through, panel input stays local, text focus clears on background click, captured drags remain local until release.");
    }
    private static void RequireField(ExportTestBridge bridge, int before, string key)
    {
        if (!bridge.commands.Skip(before).Any(command => command.Contains("\"action\":\"field\"") && command.Contains("\"key\":\"" + key + "\"")))
            throw new Exception("Native field did not dispatch: " + key);
    }
    private static void Tick(ScriptEngine engine)
    {
        for (var i = 0; i < 4; i++) typeof(ScriptEngine).GetMethod("Update", Private).Invoke(engine, null);
    }
    private sealed class Loader : ILoader, IModuleChecker
    {
        public bool IsESM(string path) => path.EndsWith(".mjs");
        public bool FileExists(string path) => typeof(ScriptEngine).Assembly.GetManifestResourceNames().Contains(path);
        public string ReadFile(string path, out string debugpath)
        {
            debugpath = path;
            using (var input = typeof(ScriptEngine).Assembly.GetManifestResourceStream(path))
            using (var reader = new StreamReader(input)) return reader.ReadToEnd();
        }
    }
}
