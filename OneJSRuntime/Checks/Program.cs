using System.Collections;
using System.Reflection;

var root = Path.GetFullPath(args.Length > 0 ? args[0] : ".");
var output = Path.Combine(root, "OrbitRender/bin/Release");
var game = args.Length > 1 ? args[1] : "L:/SteamLibrary/steamapps/common/A Dance of Fire and Ice/A Dance of Fire and Ice_Data/Managed";
AppDomain.CurrentDomain.AssemblyResolve += (_, request) => {
    var file = new AssemblyName(request.Name).Name + ".dll";
    foreach (var directory in new[] { output, game, Path.Combine(game, "UnityModManager") })
    {
        var path = Path.Combine(directory, file);
        if (File.Exists(path)) return Assembly.LoadFrom(path);
    }
    return null;
};
var assembly = Assembly.LoadFrom(Path.Combine(output, "OrbitRender.dll"));
const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
Type TypeOf(string name) => assembly.GetType("OrbitRender." + name, true)!;
object Make(string name) => Activator.CreateInstance(TypeOf(name), true)!;
object? Call(object instance, string method, params object?[] parameters) => instance.GetType().GetMethod(method, all)!.Invoke(instance, parameters);
object? Get(object instance, string field) => instance.GetType().GetField(field, all)!.GetValue(instance);
void Set(object instance, string field, object? value) => instance.GetType().GetField(field, all)!.SetValue(instance, value);
void EnumSet(object instance, string field, string value) {
    var member = instance.GetType().GetField(field, all)!;
    member.SetValue(instance, Enum.Parse(member.FieldType, value, true));
}
var checks = 0;
void Check(bool passed, string description) {
    if (!passed) throw new InvalidOperationException(description);
    checks++;
}
object From(object settings) => TypeOf("UI.ExportDraft").GetMethod("From", all)!.Invoke(null, new[] { settings })!;
IDictionary Text(object draft) => (IDictionary)Get(draft, "Text")!;
IEnumerable<object> Errors(object draft) => ((IEnumerable)Call(draft, "Errors")!).Cast<object>();

var settings = Make("RendererSettings");
EnumSet(settings, "Preset", "Custom"); EnumSet(settings, "Container", "Mkv");
EnumSet(settings, "Codec", "H265"); EnumSet(settings, "BitDepth", "Ten"); EnumSet(settings, "AudioCodec", "Flac");
Set(settings, "Width", 2560); Set(settings, "Height", 1440); Set(settings, "Fps", 144); Set(settings, "VideoFps", 120);
Set(settings, "BitrateMbps", 77); Set(settings, "EndDelaySeconds", 3.5f); Set(settings, "AudioGainDb", -3.5f);
Set(settings, "FileNameFormat", "{artist}/{level}_{width}_{id}");
foreach (var portable in TypeOf("UserRenderPreset").GetFields())
    if (portable.FieldType == typeof(bool)) Set(settings, portable.Name, !(bool)Get(settings, portable.Name)!);
var draft = From(settings);
var portableValues = Get(draft, "Values")!;
var options = Call(draft, "CreateOptions")!;
foreach (var field in portableValues.GetType().GetFields())
{
    if (field.Name == "Name") continue;
    var optionName = field.Name == "Fps" ? "TargetFps" : field.Name == "Codec" ? "VideoCodec" : field.Name;
    var option = options.GetType().GetField(optionName)!;
    Check(option != null, "Export option missing: " + optionName);
    Check(Equals(field.GetValue(portableValues), option!.GetValue(options)), "Option differs: " + field.Name);
}
var roundTrip = Call(draft, "ToSettings", new object?[] { null })!;
foreach (var field in portableValues.GetType().GetFields())
    if (field.Name != "Name") Check(Equals(field.GetValue(portableValues), Get(roundTrip, field.Name)), "Saved setting differs: " + field.Name);

Text(draft)["Width"] = "321";
Check(Errors(draft).Any(error => (string)Get(error, "Field")! == "width"), "Odd dimensions accepted.");
Text(draft)["Width"] = "2560"; Text(draft)["Fps"] = "1025";
Check(Errors(draft).Any(error => (string)Get(error, "Field")! == "ingame-fps"), "Out-of-range target FPS accepted.");
Text(draft)["Fps"] = "144"; Text(draft)["VideoFps"] = "241";
Check(Errors(draft).Any(error => (string)Get(error, "Field")! == "video-fps"), "Out-of-range video FPS accepted.");
Text(draft)["VideoFps"] = "120"; Text(draft)["EndDelaySeconds"] = "NaN";
Check(Errors(draft).Any(error => (string)Get(error, "Field")! == "end-delay-seconds"), "Nonfinite delay accepted.");
Text(draft)["EndDelaySeconds"] = "3.5"; EnumSet(portableValues, "Codec", "ProRes"); EnumSet(portableValues, "Container", "Mp4");
Check(Errors(draft).Any(error => (string)Get(error, "Field")! == "output-format"), "ProRes/MP4 accepted.");
EnumSet(portableValues, "Container", "Mov"); Text(draft)["BitrateMbps"] = "invalid";
Check(!Errors(draft).Any(error => (string)Get(error, "Field")! == "bitrate"), "ProRes incorrectly requires bitrate.");
Set(portableValues, "CaptureAudio", false); Text(draft)["AudioGainDb"] = "invalid";
Check(!Errors(draft).Any(error => (string)Get(error, "Field")! == "AudioGainDb"), "Hidden disabled audio field blocks export.");
var proResSaved = Call(draft, "ToSettings", settings)!;
Check((int)Get(proResSaved, "BitrateMbps")! == 77, "Saving ProRes overwrites the retained bitrate for other codecs.");
Check(Equals(Get(Call(draft, "CreateOptions")!, "AudioGainDb"), -3.5f), "Disabled invalid audio gain did not retain the last valid gain.");
Text(draft)["BitrateMbps"] = "77";
Call(draft, "ApplyPreset", Enum.Parse(TypeOf("RendererPreset"), "Preview"));
Check((string)Text(draft)["Width"]! == "1280" && (string)Text(draft)["VideoFps"]! == "30", "Built-in preview preset differs.");
Call(draft, "ApplyPreset", Enum.Parse(TypeOf("RendererPreset"), "UHD4K"));
Check((string)Text(draft)["Width"]! == "3840" && (string)Text(draft)["Height"]! == "2160", "4K preset differs.");

TypeOf("Main").GetField("Settings", all)!.SetValue(null, settings);
var session = Activator.CreateInstance(TypeOf("UI.ExportOverlaySession"), all, null, new object?[] { null, null, null, null }, null)!;
var tokenType = session.GetType().GetMethod("SetField", all)!.GetParameters()[1].ParameterType;
object Token(object value) => tokenType.GetMethod("FromObject", new[] { typeof(object) })!.Invoke(null, new[] { value })!;
var sessionDraft = Get(session, "draft")!;
foreach (var field in TypeOf("UserRenderPreset").GetFields()) {
    if (field.Name == "Name") continue;
    var expected = Get(settings, field.Name)!;
    object input = field.FieldType == typeof(bool) ? expected : Convert.ToString(expected, System.Globalization.CultureInfo.InvariantCulture)!;
    Call(session, "SetField", field.Name, Token(input));
    if (Text(sessionDraft).Contains(field.Name))
        Check((string)Text(sessionDraft)[field.Name]! == Convert.ToString(expected, System.Globalization.CultureInfo.InvariantCulture), "Bridge numeric field lost: " + field.Name);
    else Check(Equals(Get(Get(sessionDraft, "Values")!, field.Name), expected), "Bridge setting lost: " + field.Name);
}
Call(session, "SetField", "SaveAsDefault", Token(true));
Check((bool)Get(sessionDraft, "SaveAsDefault")!, "Save-as-default checkbox did not reach draft.");
Call(session, "SetField", "Preset", Token("builtin:Preview"));
Check((string)Text(sessionDraft)["Width"]! == "1280", "Preset selection command did not apply preview.");
Call(session, "SetField", "Preset", Token("builtin:Custom"));
Call(session, "SetField", "Width", Token("321"));
try { Call(session, "ValidatedOptions", false); throw new Exception("Invalid dimensions were exported."); }
catch (TargetInvocationException failure) when (failure.InnerException is ArgumentException) { }
Check((string)Get(session, "focusField")! == "Width", "Validation did not focus the invalid width field.");
Call(session, "SetField", "Width", Token("1280"));
Call(session, "SetField", "EndDelaySeconds", Token("NaN"));
try { Call(session, "ValidatedOptions", false); throw new Exception("Invalid delay was exported."); }
catch (TargetInvocationException failure) when (failure.InnerException is ArgumentException) { }
Check((int)Get(session, "tab")! == 1 && (string)Get(session, "focusField")! == "EndDelaySeconds", "Validation did not switch to the game tab and focus delay.");
Call(session, "SetField", "EndDelaySeconds", Token("1"));
var sessionValues = Get(sessionDraft, "Values")!;
EnumSet(sessionValues, "Codec", "ProRes"); EnumSet(sessionValues, "Container", "Mp4");
try { Call(session, "ValidatedOptions", false); throw new Exception("Incompatible output format was exported."); }
catch (TargetInvocationException failure) when (failure.InnerException is ArgumentException) { }
Check((int)Get(session, "tab")! == 4 && (string)Get(session, "focusField")! == "Container", "Container validation did not open Output and focus the format.");

var savedPreset = TypeOf("UserRenderPreset").GetMethod("Capture", all)!.Invoke(null, new object[] { "Bridge preset", settings })!;
((IList)Get(settings, "UserPresets")!).Add(savedPreset);
Call(session, "SetField", "Preset", Token("user:Bridge preset"));
sessionDraft = Get(session, "draft")!;
Check((string)Text(sessionDraft)["Width"]! == "2560", "User preset did not restore its dimensions.");
Check((bool)Get(sessionDraft, "SaveAsDefault")!, "Loading a user preset lost the save-as-default choice.");
Check((string)Get(session, "selectedPreset")! == "user:Bridge preset", "Loaded user preset selection was lost.");

var queue = TypeOf("Renderer.RendererController").GetProperty("Queue", all)!.GetValue(null)!;
var queuedOptions = Call(From(settings), "CreateOptions")!;
var level = new object();
Call(queue, "Add", level, "First", queuedOptions);
Call(queue, "Add", level, "Second", queuedOptions);
var items = (IList)queue.GetType().GetProperty("Items", all)!.GetValue(queue)!;
var first = items[0]!; var second = items[1]!;
var queueIds = (IDictionary)Get(session, "queueIds")!;
queueIds[first] = "first"; queueIds[second] = "second";
Call(session, "QueueAction", "queue-down", "first");
Check(ReferenceEquals(items[0], second), "Queue-down command did not reorder the correct row.");
Call(session, "QueueAction", "queue-up", "first");
Check(ReferenceEquals(items[0], first), "Queue-up command did not reorder the correct row.");
Call(session, "QueueAction", "queue-remove", "second");
Check(items.Count == 1 && ReferenceEquals(items[0], first), "Queue remove targeted the wrong row.");
try { Call(session, "QueueAction", "queue-down", "second"); throw new Exception("A stale queue row was accepted."); }
catch (TargetInvocationException failure) when (failure.InnerException is ArgumentException) { checks++; }

Console.WriteLine($"Export port PASS: {checks} checks against the built mod; all portable options round-trip, bridge fields decode, presets and validation focus checked.");

var fixtureDirectory = Path.Combine(root, "packages/ExportUiFixtures");
Directory.CreateDirectory(fixtureDirectory);
var groups = new[] {
    new[] { "Width", "Height", "Fps", "VideoFps", "BitrateMbps", "CaptureAudio", "AudioGainDb", "AudioCodec" },
    new[] { "EndDelaySeconds", "BgaMode", "ShowPlanetRings", "ShowSongTitle", "ShowCountdown", "ShowResultText", "ShowHitJudgments", "ShowModOverlay", "ShowAllGameplayHud" },
    new[] { "Encoding", "BitDepth", "ProResProfile", "BufferPolicy", "ShowRenderPreview", "OpenOutputFolder" },
    Array.Empty<string>(),
    Array.Empty<string>()
};
var labels = new Dictionary<string, string> {
    ["Width"] = "너비", ["Height"] = "높이", ["Fps"] = "게임 FPS", ["VideoFps"] = "영상 FPS",
    ["BitrateMbps"] = "비트레이트 (Mbps)", ["CaptureAudio"] = "오디오 포함", ["AudioGainDb"] = "볼륨 (dB)", ["AudioCodec"] = "오디오 코덱",
    ["EndDelaySeconds"] = "종료 후 대기 시간 (초)", ["BgaMode"] = "배경만 렌더링 (타일·행성·판정음 숨기기)",
    ["ShowPlanetRings"] = "행성 고리", ["ShowSongTitle"] = "곡 제목", ["ShowCountdown"] = "카운트다운", ["ShowResultText"] = "결과 텍스트",
    ["ShowHitJudgments"] = "타격 판정", ["ShowModOverlay"] = "모드 오버레이", ["ShowAllGameplayHud"] = "전체 게임 HUD",
    ["Encoding"] = "인코딩 속도", ["BitDepth"] = "비트 깊이", ["ProResProfile"] = "ProRes 프로파일", ["BufferPolicy"] = "FFmpeg 프레임 버퍼 메모리",
    ["ShowRenderPreview"] = "렌더 미리보기", ["OpenOutputFolder"] = "완료 후 출력 폴더 열기", ["FileNameFormat"] = "파일 이름 형식", ["Container"] = "출력 형식",
    ["preset-save"] = "프리셋 저장", ["browse-output"] = "찾아보기", ["audio-preview"] = "오디오 미리듣기", ["help"] = "설명 보기",
    ["recover-audio"] = "오디오 결합 다시 시도", ["refresh-encoders"] = "다시 검사", ["filename-help"] = "파일명 변수 삽입",
    ["queue-start"] = "작업 시작 / 재개", ["queue-pause"] = "현재 작업 후 일시정지", ["queue-clear"] = "종료된 작업 정리",
    ["render-full"] = "전체 영상 내보내기", ["render-selection"] = "선택 구간 내보내기", ["queue-add-full"] = "전체 렌더 추가", ["queue-add-selection"] = "선택 구간 추가", ["save-default"] = "지금 기본값으로 저장"
};
string Label(string key) => labels.GetValueOrDefault(key, key);
object Field(string key) {
    var field = settings.GetType().GetField(key)!;
    var kind = field.FieldType == typeof(bool) ? "toggle" : field.FieldType.IsEnum ? "select" : "text";
    object? value = field.GetValue(settings);
    var options = Array.Empty<object>();
    if (field.FieldType.IsEnum) {
        value = Convert.ToInt32(value).ToString();
        options = Enum.GetValues(field.FieldType).Cast<object>().Select(item => (object)new { id = Convert.ToInt32(item).ToString(), label = item.ToString() }).ToArray();
    } else if (kind == "text") value = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    return new { key, kind, label = Label(key), value, error = "", action = "", disabled = false, options, min = -60, max = 12 };
}
object Button(string action) => new { key = action, kind = "button", label = Label(action), action, disabled = false, value = "", options = Array.Empty<object>() };
for (var selectedTab = 0; selectedTab < 5; selectedTab++) {
    var controls = groups[selectedTab].Select(Field).ToList();
    if (selectedTab == 0) {
        controls.Add(new { key = "Preset", kind = "select", label = "프리셋", value = "builtin:FullHD", options = new[] {
            new { id = "builtin:FullHD", label = "FullHD" }, new { id = "user:Test preset", label = "Preset · Test preset" } } });
        controls.Add(new { key = "AudioGainSlider", kind = "slider", label = "AudioGainSlider", value = -3.5, min = -60, max = 12 });
        controls.Add(new { key = "PresetName", kind = "text", label = "프리셋 이름", value = "", error = "" });
        foreach (var action in new[] { "preset-save", "audio-preview", "help" }) controls.Add(Button(action));
    }
    if (selectedTab == 2) {
        controls.Add(new { key = "EncoderChoice", kind = "select", label = "영상 인코더", value = "0:0", options = new[] {
            new { id = "0:0", label = "H.264 automatic" }, new { id = "1:2", label = "HEVC software" } } });
        foreach (var action in new[] { "recover-audio", "refresh-encoders" }) controls.Add(Button(action));
    }
    if (selectedTab == 3) foreach (var action in new[] { "queue-start", "queue-pause", "queue-clear" }) controls.Add(Button(action));
    if (selectedTab == 4) {
        controls.Add(new { key = "OutputDirectory", kind = "text", label = "출력 폴더", value = "D:/Videos/OrbitRender", error = "" });
        controls.Add(Button("browse-output"));
        controls.Add(new { key = "output-folder-help", kind = "note", label = "폴더를 지정하지 않으면 기본 출력 폴더를 사용합니다." });
        controls.Add(new { key = "storage", kind = "note", label = "디스크 여유 공간: 128 GiB" });
    }
    var fixture = new {
        tab = selectedTab, revision = 0, focusSerial = 0, focusField = "", focusCursor = -1,
        title = "영상 내보내기", closeLabel = "닫기", summary = "2560 × 1440 · 120 FPS · H.265 / MKV", selectionHint = "", message = "", messageIsError = false, tabs = new[] { "기본", "게임", "고급", "작업 목록", "출력" }, controls,
        footer = selectedTab == 4 ? new[] { Field("FileNameFormat"), Field("Container"), Button("filename-help"),
            new { key = "filename-preview", kind = "note", label = "파일 이름: Artist_Level_2560_ab12cd.mkv" },
            new { key = "SaveAsDefault", kind = "toggle", label = "내보낼 때 이 설정을 기본값으로 저장", value = false } } : Array.Empty<object>(),
        actions = new[] { "render-full", "render-selection", "queue-add-full", "queue-add-selection", "save-default" }.Select(Button),
        queue = selectedTab == 3 ? new[] { new { id = "test-item", caption = "Queued item", error = "", output = "test.mp4", movable = true, removable = true, canOpen = true } } : Array.Empty<object>(),
        queueLabels = new[] { "Up", "Down", "Remove", "Open video" },
        sectionLabels = new[] { "프리셋", "영상", "오디오", "출력 파일", "표시할 요소", "영상 인코더", "렌더링", "작업 목록", "게임플레이", "오디오 복구", "기본 설정", "저장 공간" },
        filenameHelp = true, variableLabel = "Variables", variables = new[] { new { id = "{width}", label = "{width}" } }, filenameHelpText = new[] { "Filename variables" }
    };
    File.WriteAllText(Path.Combine(fixtureDirectory, selectedTab + ".json"), System.Text.Json.JsonSerializer.Serialize(fixture));
}
Console.WriteLine("Native UI fixtures: " + fixtureDirectory);
