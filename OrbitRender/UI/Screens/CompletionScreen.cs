using System;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.Video;
using OrbitRender.Core;
using OrbitRender.Render.Controller;
using OrbitRender.UI.Export;
using OrbitRender.UI.Toolkit;

namespace OrbitRender.UI.Screens
{
    // Post-render player: details and actions on the left, the finished video on the right.
    internal static class CompletionScreen
    {
        private const float ControlsHeight = 52f;

        private static VideoPlayer player;
        private static AudioSource audio;
        private static UiRoot ui;
        private static VisualElement root, stage, shell, controls, playIcon, fullscreenIcon;
        private static Image video;
        private static Slider seek;
        private static Label clock, status, frameLabel;
        private static Button playButton, fallbackButton;
        private static bool updatingSeek, firstFramePending, seeking, seekQueued;
        private static double seekTarget;
        private static long frameTarget;
        private static bool seekByFrame;
        private static int heldDirection, dismissedFrame = -1;
        private static float repeatAt;
        private static float controlsReveal;
        private static bool holdingControls, expanded, visible, playing;

        // Keep the closing key blocked for its entire frame, including game updates
        // that run after the player has dismissed this screen.
        internal static bool BlocksInput => (root != null && visible && Main.Enabled)
            || dismissedFrame == Time.frameCount;

        internal static void Build(UiRoot owner, RendererController renderer)
        {
            ui = owner;
            owner.GameObject.AddComponent<CompletionTicker>();
            root = UiToolkit.Div("cs");
            root.pickingMode = PickingMode.Position;
            visible = true;
            owner.Root.Add(root);

            BuildSidebar(renderer);

            var main = UiToolkit.Div("cs-main"); root.Add(main);
            stage = UiToolkit.Div("cs-stage"); main.Add(stage);
            stage.RegisterCallback<GeometryChangedEvent>(_ => LayoutPlayer());
            shell = UiToolkit.Div("cs-shell"); stage.Add(shell);

            var viewport = UiToolkit.Div("cs-viewport"); shell.Add(viewport);
            viewport.RegisterCallback<ClickEvent>(_ => TogglePlayback());
            video = new Image { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            video.AddToClassList("cs-video"); viewport.Add(video);
            status = UiToolkit.Text(Localization.Get("completion-loading"), "cs-status");
            status.pickingMode = PickingMode.Ignore; viewport.Add(status);
            fallbackButton = Plain(Localization.Get("completion-open-video"), () => OpenVideo(renderer));
            fallbackButton.AddToClassList("cs-fallback");
            fallbackButton.style.display = DisplayStyle.None;
            viewport.Add(fallbackButton);
            frameLabel = UiToolkit.Text("", "cs-frame"); frameLabel.pickingMode = PickingMode.Ignore;
            frameLabel.style.display = DisplayStyle.None; viewport.Add(frameLabel);

            controls = UiToolkit.Div("cs-controls"); shell.Add(controls);
            playButton = Plain("", TogglePlayback); playButton.AddToClassList("cs-icon-button");
            playIcon = UiToolkit.Div("cs-icon"); playIcon.pickingMode = PickingMode.Ignore;
            playIcon.style.backgroundImage = new StyleBackground(UiIcons.Play);
            playButton.Add(playIcon); playButton.SetEnabled(false); controls.Add(playButton);
            seek = new Slider(0f, 1f) { focusable = false, fill = true }; seek.AddToClassList("cs-seek");
            seek.RegisterValueChangedCallback(e => { if (!updatingSeek && player != null) SeekTo(e.newValue * player.length); });
            seek.SetEnabled(false); controls.Add(seek);
            clock = UiToolkit.Text("0:00/0:00", "cs-clock"); controls.Add(clock);
            var fullscreen = Plain("", ToggleExpanded); fullscreen.AddToClassList("cs-icon-button");
            fullscreenIcon = UiToolkit.Div("cs-icon"); fullscreenIcon.pickingMode = PickingMode.Ignore;
            fullscreen.Add(fullscreenIcon); controls.Add(fullscreen);
            UpdateFullscreenIcon();

            var bottom = UiToolkit.Div("cs-bottom"); main.Add(bottom);
            bottom.Add(UiToolkit.Text(System.IO.Path.GetFileName(renderer.OutputPath), "cs-filename"));
            var openFolder = Plain(Localization.Get("completion-open-folder"), renderer.OpenOutputFolder);
            openFolder.AddToClassList("link"); bottom.Add(openFolder);

            var host = owner.GameObject;
            player = host.AddComponent<VideoPlayer>();
            player.playOnAwake = false;
            player.isLooping = false;
            player.renderMode = VideoRenderMode.APIOnly;
            player.audioOutputMode = VideoAudioOutputMode.AudioSource;
            audio = host.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.spatialBlend = 0f;
            audio.ignoreListenerPause = true;
            audio.mute = true;
            player.timeUpdateMode = VideoTimeUpdateMode.UnscaledGameTime;
            player.source = VideoSource.Url;
            player.url = new Uri(renderer.OutputPath).AbsoluteUri;
            player.controlledAudioTrackCount = 1;
            player.EnableAudioTrack(0, true);
            player.SetTargetAudioSource(0, audio);
            player.prepareCompleted += Prepared;
            player.errorReceived += PlaybackError;
            player.seekCompleted += SeekCompleted;
            ApplyControlsPresentation();
            try { player.Prepare(); }
            catch (Exception ex) { PlaybackError(player, ex.Message); }
        }

        private static void BuildSidebar(RendererController renderer)
        {
            var side = UiToolkit.Div("cs-side"); root.Add(side);
            var brand = UiToolkit.Div("cs-brand"); side.Add(brand);
            if (UiToolkit.Logo != null) brand.Add(new Image { image = UiToolkit.Logo, scaleMode = ScaleMode.ScaleToFit }.With("cs-logo"));
            brand.Add(UiToolkit.Text("OrbitRender", "cs-brand-name"));
            side.Add(UiToolkit.Text(Localization.Get("export-complete"), "cs-heading"));
            side.Add(UiToolkit.Div("cs-rule"));
            var profile = renderer.CompletedProfile;
            void Detail(string name, string value)
            {
                var pair = UiToolkit.Div("cs-detail"); side.Add(pair);
                pair.Add(UiToolkit.Text(name, "cs-detail-name"));
                pair.Add(UiToolkit.Text(value, "cs-detail-value"));
            }
            if (profile != null)
            {
                Detail(Localization.Get("export-section-video"), profile.Width + " × " + profile.Height + " / " + profile.VideoFps + " FPS");
                Detail(Localization.Get("video-encoder"), profile.FfmpegCodec + " · " + profile.ContainerExtension);
            }
            Detail(Localization.Get("time-spent"), Duration(renderer.ElapsedSeconds));
            Detail(Localization.Get("frames"), renderer.CapturedFrames.ToString("N0"));
            try { Detail("File size", RenderResources.Size(new System.IO.FileInfo(renderer.OutputPath).Length)); } catch (System.IO.IOException) { }

            var actions = UiToolkit.Div("cs-actions"); side.Add(actions);
            actions.Add(Plain(Localization.Get("completion-open-video"), () => OpenVideo(renderer), true));
            actions.Add(Plain(Localization.Get("completion-open-folder"), renderer.OpenOutputFolder));
            actions.Add(Plain(Localization.Get("export-video"), () => { Dismiss(renderer); ExportVideoDialog.Open(ADOBase.editor); }));
            var back = Plain(Localization.Get("completion-back"), () => Dismiss(renderer));
            back.AddToClassList("link"); actions.Add(back);
        }

        // Global player shortcuts own Space and the arrows, so nothing here takes
        // keyboard focus: a clicked button must not also fire on Space.
        private static Button Plain(string caption, Action action, bool primary = false)
        {
            var button = UiToolkit.Button(caption, action, primary);
            button.focusable = false;
            return button;
        }

        private static void OpenVideo(RendererController renderer) => Application.OpenURL(new Uri(renderer.OutputPath).AbsoluteUri);

        private static void Prepared(VideoPlayer source)
        {
            if (source != player) return;
            status.style.display = DisplayStyle.None;
            playButton.SetEnabled(true);
            seek.SetEnabled(source.canSetTime && source.length > 0);
            // Decode the poster frame without playing sound or starting playback.
            firstFramePending = true;
            source.sendFrameReadyEvents = true;
            source.frameReady += FirstFrame;
            source.Play();
        }

        private static void FirstFrame(VideoPlayer source, long frame)
        {
            if (source != player) return;
            source.Pause();
            FinishFirstFrame(source);
        }

        private static void FinishFirstFrame(VideoPlayer source)
        {
            if (!firstFramePending) return;
            firstFramePending = false;
            source.frameReady -= FirstFrame;
            source.sendFrameReadyEvents = false;
            audio.mute = false;
        }

        private static void PlaybackError(VideoPlayer source, string message)
        {
            if (source != player) return;
            FinishFirstFrame(source);
            seeking = seekQueued = false;
            source.Stop();
            video.image = null;
            status.style.display = DisplayStyle.Flex;
            status.text = Localization.Get("completion-preview-unavailable");
            fallbackButton.style.display = DisplayStyle.Flex;
            playButton.SetEnabled(false); seek.SetEnabled(false);
            Main.Entry.Logger.Log("[UI] Completed video preview unavailable: " + message);
        }

        private static void TogglePlayback()
        {
            if (player == null || !player.isPrepared) return;
            seekByFrame = false;
            var wasPriming = firstFramePending;
            FinishFirstFrame(player);
            if (player.isPlaying && !wasPriming) player.Pause();
            else
            {
                if (!seeking && player.length > 0 && player.time >= EndTime()) SeekTo(0);
                player.Play();
            }
        }

        private static double EndTime() => player.frameCount > 0 && player.frameRate > 0
            ? (player.frameCount - 1d) / player.frameRate
            : Math.Max(0, player.length - 1d / Math.Max(1d, player.frameRate));

        private static void SeekTo(double seconds)
        {
            if (player == null || !player.isPrepared || !player.canSetTime || player.length <= 0) return;
            if (firstFramePending) { player.Pause(); FinishFirstFrame(player); }
            seekTarget = Math.Max(0, Math.Min(EndTime(), seconds));
            seekByFrame = false;
            // VideoPlayer seeks asynchronously. Coalesce fast key repeats and drags
            // instead of computing every new position from the stale decoder clock.
            if (seeking) { seekQueued = true; return; }
            seeking = true;
            player.time = seekTarget;
        }

        private static void StepFrame(int direction)
        {
            if (player == null || !player.isPrepared || player.isPlaying || !player.canSetTime
                || player.frameRate <= 0 || player.frameCount == 0) return;
            var current = seeking ? (long)Math.Round(seekTarget * player.frameRate) : Math.Max(0, player.frame);
            var last = (long)Math.Min((ulong)long.MaxValue, player.frameCount - 1);
            frameTarget = Math.Max(0, Math.Min(last, current + direction));
            if (!seeking && frameTarget == player.frame) return;
            seekTarget = frameTarget / (double)player.frameRate;
            seekByFrame = true;
            if (seeking) { seekQueued = true; return; }
            seeking = true;
            // Seek by decoded frame index, not an approximate time offset.
            player.frame = frameTarget;
        }

        private static void SeekCompleted(VideoPlayer source)
        {
            if (source != player) return;
            if (seekQueued)
            {
                seekQueued = false;
                if (seekByFrame)
                {
                    if (source.frame == frameTarget) seeking = false;
                    else source.frame = frameTarget;
                }
                else source.time = seekTarget;
            }
            else seeking = false;
        }

        private static void Dismiss(RendererController renderer)
        {
            dismissedFrame = Time.frameCount;
            renderer.DismissCompletion();
            if (root != null) root.style.display = DisplayStyle.None;
            visible = false;
            if (player != null) player.Pause();
        }

        private static void ToggleExpanded()
        {
            if (root == null) return;
            expanded = !expanded;
            if (expanded) root.AddToClassList("expanded"); else root.RemoveFromClassList("expanded");
            LayoutPlayer();
            UpdateFullscreenIcon();
        }

        private static void UpdateFullscreenIcon()
        {
            if (fullscreenIcon == null) return;
            fullscreenIcon.style.backgroundImage = new StyleBackground(expanded ? UiIcons.Collapse : UiIcons.Expand);
        }

        // Size the shell so the 16:9 viewport and its control bar fit the stage;
        // fitting the video alone would leave a differently shaped player.
        private static void LayoutPlayer()
        {
            if (shell == null || stage == null) return;
            if (expanded)
            {
                // The controls overlay the full-size video; showing them must
                // never shrink or move the picture.
                shell.style.width = StyleKeyword.Null; shell.style.height = StyleKeyword.Null;
            }
            else
            {
                var width = stage.layout.width; var height = stage.layout.height;
                if (float.IsNaN(width) || width <= 0f || height <= ControlsHeight) return;
                var videoWidth = Math.Min(width, (height - ControlsHeight) * 16f / 9f);
                shell.style.width = videoWidth;
                shell.style.height = videoWidth * 9f / 16f + ControlsHeight;
            }
            holdingControls = false;
            controlsReveal = expanded ? 0 : 1;
            ApplyControlsPresentation();
        }

        // Runs every frame so hidden controls cannot intercept a click, and a held
        // slider drag keeps the overlay visible while the pointer leaves the bar.
        internal static void UpdateControlsPresentation()
        {
            if (controls == null || root == null || !visible) return;
            ui.Root.panel?.focusController?.focusedElement?.Blur();
            if (!expanded) return;
            var panel = ui.Root.panel;
            if (panel == null) return;
            var pointer = RuntimePanelUtils.ScreenToPanel(panel, new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y));
            var bounds = root.worldBound;
            var overBottom = bounds.Contains(pointer) && pointer.y >= bounds.yMax - (ControlsHeight + 24f);
            if (Input.GetMouseButtonDown(0) && overBottom) holdingControls = true;
            if (!Input.GetMouseButton(0)) holdingControls = false;
            controlsReveal = Mathf.MoveTowards(controlsReveal, overBottom || holdingControls ? 1 : 0,
                Time.unscaledDeltaTime / .18f);
            ApplyControlsPresentation();
        }

        private static void ApplyControlsPresentation()
        {
            if (controls == null) return;
            var eased = controlsReveal * controlsReveal * (3f - 2f * controlsReveal);
            controls.style.opacity = eased;
            controls.style.translate = new Translate(0f, (1f - eased) * ControlsHeight);
            controls.style.display = eased > .02f || !expanded ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private static void HandleKeyboard(RendererController renderer)
        {
            if (ModalDialog.IsAnyOpen) return;
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (expanded) ToggleExpanded();
                else Dismiss(renderer);
                return;
            }
            if (Input.GetKeyDown(KeyCode.F)) ToggleExpanded();
            if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.K)) TogglePlayback();
            if (player == null || !player.isPrepared) return;
            if (Input.GetKeyDown(KeyCode.Home)) SeekTo(0);
            if (Input.GetKeyDown(KeyCode.End)) SeekTo(EndTime());
            for (var digit = 0; digit <= 9; digit++)
                if (Input.GetKeyDown((KeyCode)((int)KeyCode.Alpha0 + digit))
                    || Input.GetKeyDown((KeyCode)((int)KeyCode.Keypad0 + digit)))
                    SeekTo(player.length * digit / 10d);

            var direction = (Input.GetKey(KeyCode.RightArrow) ? 1 : 0) - (Input.GetKey(KeyCode.LeftArrow) ? 1 : 0);
            var step = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? 10d : 5d;
            var action = 1;
            var jump = (Input.GetKey(KeyCode.L) ? 1 : 0) - (Input.GetKey(KeyCode.J) ? 1 : 0);
            if (jump != 0) { direction = jump; step = 10d; action = 2; }
            var frame = (Input.GetKey(KeyCode.Period) ? 1 : 0) - (Input.GetKey(KeyCode.Comma) ? 1 : 0);
            if (frame != 0 && !player.isPlaying && !firstFramePending) { direction = frame; action = 3; }
            if (direction == 0) { heldDirection = 0; return; }
            var heldAction = direction * action;
            var now = Time.unscaledTime;
            if (heldAction != heldDirection || now >= repeatAt)
            {
                if (action == 3) StepFrame(direction);
                else SeekTo((seeking ? seekTarget : player.time) + direction * step);
                repeatAt = now + (heldAction != heldDirection ? .4f : action == 3 ? .08f : .15f);
                heldDirection = heldAction;
            }
        }

        internal static void Sync(RendererController renderer)
        {
            HandleKeyboard(renderer);
            if (!renderer.CompletionVisible) return;
            if (player == null || !player.isPrepared) return;
            if (video.image != player.texture) video.image = player.texture;
            var isPlaying = player.isPlaying && !firstFramePending;
            if (isPlaying != playing)
            {
                playing = isPlaying;
                playIcon.style.backgroundImage = new StyleBackground(isPlaying ? UiIcons.Pause : UiIcons.Play);
            }
            var position = seeking ? seekTarget : player.time;
            clock.text = Duration(position) + "/" + Duration(player.length);
            var showFrame = seekByFrame && !player.isPlaying && !firstFramePending && player.frame >= 0;
            frameLabel.style.display = showFrame ? DisplayStyle.Flex : DisplayStyle.None;
            if (showFrame)
                frameLabel.text = Localization.Format("completion-frame", seeking && seekByFrame ? frameTarget + 1 : player.frame + 1);
            updatingSeek = true;
            try { seek.SetValueWithoutNotify(player.length > 0 ? (float)(position / player.length) : 0f); }
            finally { updatingSeek = false; }
        }

        internal static void Dispose()
        {
            if (root != null) root.style.display = DisplayStyle.None;
            if (player != null)
            {
                player.prepareCompleted -= Prepared;
                player.errorReceived -= PlaybackError;
                player.frameReady -= FirstFrame;
                player.seekCompleted -= SeekCompleted;
                player.Stop();
            }
            player = null; audio = null; ui = null;
            root = stage = shell = controls = playIcon = fullscreenIcon = null;
            video = null; seek = null;
            clock = status = frameLabel = null; playButton = fallbackButton = null;
            controlsReveal = 0; holdingControls = false; visible = false; playing = false;
            firstFramePending = seeking = seekQueued = seekByFrame = updatingSeek = false;
            heldDirection = 0;
            expanded = false;
        }

        private static string Duration(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds)) return "—";
            var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return time.TotalHours >= 1 ? string.Format("{0}:{1:D2}:{2:D2}", (int)time.TotalHours, time.Minutes, time.Seconds)
                : string.Format("{0}:{1:D2}", (int)time.TotalMinutes, time.Seconds);
        }
    }

    // Runs before the rest of the frame so the controls react to the same pointer state.
    [DefaultExecutionOrder(-32000)]
    internal sealed class CompletionTicker : MonoBehaviour
    {
        private void Update() => CompletionScreen.UpdateControlsPresentation();
    }
}
