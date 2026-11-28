using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Video;
using OrbitRender.Patches;
using OrbitRender.Core;
using OrbitRender.Core.Formats;
using OrbitRender.Core.Settings;
using OrbitRender.Ipc.Generated;
using OrbitRender.Render.Capture;
using OrbitRender.Render.Diagnostics;
using OrbitRender.Render.Encoders;
using OrbitRender.Render.Hosting;
using OrbitRender.Render.Jobs;
using OrbitRender.Render.Recovery;
using OrbitRender.Render.State;
using OrbitRender.Renderer;
using TUFReplayRenderer.Replay;

namespace OrbitRender.Render.Controller
{
    public sealed partial class RendererController
    {
        internal void ClampLatePlaySoundSchedule(ref double time)
        {
            if (audio == null || profile == null || Clock == null
                || double.IsNaN(time) || double.IsInfinity(time)) return;

            var renderedUntil = audio.RenderedUntilDsp(Clock.DspOrigin);
            if (double.IsNaN(renderedUntil) || double.IsInfinity(renderedUntil)
                || time >= renderedUntil) return;

            // One sample after the consumed boundary is the earliest point
            // that AudioRenderer can still include in the next block. This
            // preserves the original timestamp whenever it is still future.
            var sampleLead = 1.0 / Math.Max(1, audio.SampleRate);
            time = renderedUntil + sampleLead;
            latePlaySoundSchedules++;
        }

        private IEnumerator PrepareCustomSoundEffects()
        {
            if (level == null) yield break;
            Main.Entry.Logger.Log("[Render] Preloading Play Sound Effect clips before the Target FPS clock starts.");
            var reloadMethod = AccessTools.Method(typeof(scnGame), "ReloadCustomSoundsCo");
            if (reloadMethod == null)
                throw new MissingMethodException(typeof(scnGame).FullName, "ReloadCustomSoundsCo");
            var reload = reloadMethod.Invoke(level, new object[] { false }) as IEnumerator;
            if (reload != null) yield return reload;
            Main.Entry.Logger.Log("[Render] Play Sound Effect clip preload completed.");
        }

        private long SimulationFrameForVideoFrame(long videoFrameIndex)
        {
            if (profile == null || profile.VideoFps <= 0 || videoFrameIndex <= 0) return 0;
            var exact = videoFrameIndex * (double)profile.TargetFps / profile.VideoFps;
            if (exact >= long.MaxValue) return long.MaxValue;
            return Math.Max(0L, (long)Math.Round(exact, MidpointRounding.AwayFromZero));
        }

        private static bool HasReachedFinalTile(scrController controller, scrPlayer player,
            System.Collections.Generic.IList<scrFloor> floors)
        {
            if (controller == null || floors == null || floors.Count == 0) return false;
            var finalFloor = floors[floors.Count - 1];
            if (finalFloor == null) return false;
            var finalSeqId = finalFloor.seqID;
            if (player != null && player.currFloor != null && player.currFloor.seqID >= finalSeqId)
                return true;
            if (controller.currFloor != null && controller.currFloor.seqID >= finalSeqId)
                return true;
            // Some chart endings update scrController.currentSeqID before the
            // player object's currFloor reference catches up (or clear it).
            return controller.currentSeqID >= finalSeqId;
        }

        private IEnumerator PrepareSongClip()
        {
            if (level == null || level.levelData == null || string.IsNullOrEmpty(level.levelData.songFilename))
                yield break;

            var levelDirectory = Path.GetDirectoryName(level.levelPath);
            var songPath = string.IsNullOrEmpty(levelDirectory)
                ? level.levelData.songFilename
                : Path.Combine(levelDirectory, level.levelData.songFilename);
            if (!File.Exists(songPath))
                yield break; // Internal/bundled levels are already backed by game audio.

            var extension = Path.GetExtension(songPath).ToLowerInvariant();
            AudioType audioType;
            switch (extension)
            {
                case ".ogg": audioType = AudioType.OGGVORBIS; break;
                case ".wav": audioType = AudioType.WAV; break;
                case ".aif":
                case ".aiff": audioType = AudioType.AIFF; break;
                case ".mp3": audioType = AudioType.MPEG; break;
                default:
                    Main.Entry.Logger.Log("[Render] Song decode skipped for unsupported extension: " + extension);
                    yield break;
            }

            // Keep the request alive while its clip is attached. Disposing a
            // DownloadHandlerAudioClip can invalidate the AudioClip it owns;
            // disposing here would make clip.length become zero before the
            // render and would also leave post-render editor playback silent.
            var request = UnityWebRequestMultimedia.GetAudioClip(new Uri(songPath).AbsoluteUri, audioType);
            pendingSongRequest = request;
            var handler = request.downloadHandler as DownloadHandlerAudioClip;
            if (handler != null) handler.streamAudio = false;
            yield return request.SendWebRequest();
            if (request.result != UnityWebRequest.Result.Success)
            {
                DisposePendingSongRequest();
                throw new InvalidOperationException("Could not decode the level song: " + request.error);
            }

            var clip = DownloadHandlerAudioClip.GetContent(request);
            if (clip == null || clip.length <= 0)
            {
                DisposePendingSongRequest();
                throw new InvalidOperationException("The level song decoded to an empty AudioClip.");
            }
            if (ADOBase.conductor == null || ADOBase.conductor.song == null)
            {
                DisposePendingSongRequest();
                throw new InvalidOperationException("ADOFAI did not provide a song source before render playback.");
            }

            ADOBase.conductor.song.Stop();
            ADOBase.conductor.song.clip = clip;
            // The old decoded request can only be released after its clip has
            // been detached from the AudioSource. Keep the new request alive
            // after rendering so normal editor playback retains a valid,
            // non-streaming clip instead of the original zero-length stream.
            DisposeSongRequest();
            songRequest = request;
            pendingSongRequest = null;
            Main.Entry.Logger.Log(string.Format(
                "[Render] Song decoded in full: {0:F2}s ({1}).", clip.length, Path.GetFileName(songPath)));
        }

        private void OverrideInputOffsetForRender()
        {
            // Some conductor setup paths cache the raw preset value before the
            // calibration getter is queried. Temporarily zero the actual field
            // so a render behaves exactly like starting playback with a 0 ms
            // input offset. This is an in-memory override only and is restored
            // by Cleanup on success, cancellation, failure, and application exit.
            var preset = scrConductor.currentPreset;
            if (inputOffsetOverridden) return;
            overriddenCalibrationPreset = preset;
            overriddenInputOffset = preset.inputOffset;
            preset.inputOffset = 0;
            scrConductor.currentPreset = preset;
            inputOffsetOverridden = true;
            Main.Entry.Logger.Log("[Render] Temporarily set input offset to 0 ms for rendering (saved "
                + overriddenInputOffset + " ms).");
        }

        private void RestoreInputOffsetAfterRender()
        {
            if (!inputOffsetOverridden) return;
            var value = overriddenInputOffset;
            var preset = scrConductor.currentPreset;
            preset.inputOffset = overriddenCalibrationPreset.inputOffset;
            scrConductor.currentPreset = preset;
            overriddenInputOffset = 0;
            inputOffsetOverridden = false;
            Main.Entry.Logger.Log("[Render] Restored input offset after rendering: " + value + " ms.");
        }

        private void DisposeSongRequest()
        {
            var request = songRequest;
            songRequest = null;
            request?.Dispose();
        }

        private void DisposePendingSongRequest()
        {
            var request = pendingSongRequest;
            pendingSongRequest = null;
            request?.Dispose();
        }

        internal void OpenOutputFolder()
        {
            var directory = Path.GetDirectoryName(OutputPath);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                Main.Entry.Logger.Log("[Render] Could not open render output folder: directory is unavailable.");
                return;
            }

            try
            {
                var windows = Application.platform == RuntimePlatform.WindowsPlayer
                    || Application.platform == RuntimePlatform.WindowsEditor;
                var mac = Application.platform == RuntimePlatform.OSXPlayer
                    || Application.platform == RuntimePlatform.OSXEditor;
                var fileName = windows ? "explorer.exe" : mac ? "open" : "xdg-open";
                var arguments = windows
                    ? "/select,\"" + OutputPath + "\""
                    : mac
                        ? "-R " + QuoteProcessArgument(OutputPath)
                        : QuoteProcessArgument(directory);

                using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                }))
                {
                    if (process == null) throw new InvalidOperationException("The file manager process did not start.");
                }
            }
            catch (Exception ex)
            {
                // Opening a folder is a convenience and must not turn a
                // successfully completed render into a failed one.
                Main.Entry.Logger.Error("[Render] Could not open render output folder: " + ex.Message);
            }
        }

        // Replays keep the recorded input offset so judgments match the run.
        // ADOFAI draws the planets one input offset behind the song it mixes,
        // so all output audio starts that much later to stay on the picture.
        private double ReplayAudioDelaySeconds => replayRequest != null
            ? replayRequest.GameInputOffsetMs / 1000d : 0.0;

        private bool HasReplayMedia() => replayRequest?.HasMedia == true;

        private void PublishReplayVideo(string input, bool hasGameAudio)
        {
            var publisher = new ReplayVideoPublisher(FFmpegPath, replayRequest, replayDriver,
                profile, ReplayAudioDelaySeconds);
            publisher.Publish(input, OutputPath, CapturedFrames, hasGameAudio);
        }

        private static string QuoteProcessArgument(string value)
        {
            return "\"" + (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        internal void ScheduleAudio(scrConductor conductor)
        {
            if (conductor == null || conductor.song == null)
                throw new InvalidOperationException("ADOFAI did not provide a song source before StartMusic.");

            double pitch = conductor.song.pitch;
            Clock.AnchorDsp(AudioSettings.dspTime);
            conductor.dspTime = Clock.DspTime;
            conductor.dspTimeSong = conductor.dspTime + 1.0;
            double countdown = conductor.separateCountdownTime
                ? conductor.crotchetAtStart * conductor.adjustedCountdownTicks / pitch : 0.0;
            double songStart = conductor.dspTimeSong + countdown;
            scheduledMusicStartDsp = songStart;
            scheduledMusicLengthSeconds = LongestClipLength(conductor, pitch);
            Main.Entry.Logger.Log(string.Format(
                "[Render] Audio schedule: start={0:F3}s, level offset={1:F3}s, countdown={2:F3}s, pitch={3:F3}.",
                songStart - Clock.DspOrigin, conductor.addoffset, countdown, pitch));

            if (captureAudioForRun && audio == null)
            {
                audio = new GameAudioCapture();
                audio.Begin(audioPath, profile.VideoFps);
                // The streamed encoder starts the audio at output frame zero.
                // Shifted audio is aligned by the final WAV mux instead.
                if (!selectionStartTileForRun.HasValue && ReplayAudioDelaySeconds == 0.0)
                    audio.BeginConcurrentEncoding(FFmpegPath, audioEncodedPath, audioGainDbForRun, profile.AudioCodec);
                audioPacingOrigin = Time.realtimeSinceStartupAsDouble;
            }
            foreach (var source in new[] { conductor.song, conductor.song2, conductor.song3 })
            {
                if (source == null || source.clip == null) continue;
                source.Stop();
                source.time = 0f;
                source.PlayScheduled(songStart);
            }
            conductor.PlayHitTimes();
            if (audio != null)
            {
                Main.Entry.Logger.Log("[Render] Game audio capture started: "
                    + audio.SampleRate + " Hz, " + audio.Channels + " channels.");
            }
        }
        internal void ScrubReplayAudio(scrConductor conductor, double songTime)
        {
            var schedule = CheckpointAudioSchedule.Create(Clock.DspTime, songTime,
                conductor.song.pitch, conductor.addoffset,
                conductor.separateCountdownTime ? conductor.crotchetAtStart * conductor.countdownTicks : 0);
            AudioManager.Instance.StopAllSounds();
            conductor.dspTime = Clock.DspTime;
            conductor.dspTimeSong = schedule.ConductorStartDsp;
            scheduledMusicStartDsp = schedule.SourceStartDsp;
            scheduledMusicLengthSeconds = Math.Max(0, LongestClipLength(conductor, conductor.song.pitch)
                - schedule.SourceTimeSeconds / conductor.song.pitch);
            foreach (var source in new[] { conductor.song, conductor.song2, conductor.song3 })
            {
                if (source == null || source.clip == null) continue;
                source.Stop();
                if (schedule.SourceTimeSeconds >= source.clip.length) continue;
                source.time = (float)schedule.SourceTimeSeconds;
                source.PlayScheduled(schedule.SourceStartDsp);
            }
            foreach (var player in ADOBase.playerManager) player.lastHit = songTime;
            conductor.songposition_minusi = Clock.SongPosition(conductor.dspTimeSong,
                conductor.song.pitch, conductor.addoffset, InputCalibrationSeconds);
        }

        internal void MusicScheduled()
        {
            var conductor = ADOBase.conductor;
            double pitch = conductor.song.pitch;
            if (pitch <= 0 || double.IsNaN(pitch) || double.IsInfinity(pitch))
                throw new InvalidOperationException("Invalid song pitch.");
            var floors = ADOBase.lm.listFloors;
            if (selectionStartTileForRun.HasValue)
            {
                // OnMusicScheduled has now run the game's Scrub, which moves
                // dspTimeSong to the selected checkpoint. Match secondary
                // music sources to the same clip position before DSP advances.
                if (selectionStartTileForRun.Value > 0)
                {
                    var seek = conductor.song.time;
                    var start = conductor.dspTime + 0.1;
                    foreach (var source in new[] { conductor.song, conductor.song2, conductor.song3 })
                    {
                        if (source == null || source.clip == null) continue;
                        source.Stop();
                        if (seek >= source.clip.length) continue;
                        source.time = Math.Max(0f, seek);
                        source.PlayScheduled(start);
                    }
                }
                if (audio != null) AudioSchedulePatch.PreSchedulePlaySoundEffects(
                    Clock.SongPosition(conductor.dspTimeSong, pitch, conductor.addoffset, 0));
                ConfigureSelectionFrames(conductor, floors, pitch);
                return;
            }
            if (audio != null) AudioSchedulePatch.PreSchedulePlaySoundEffects();
            double last = floors[floors.Count - 1].entryTime;
            double endDelay = profile != null ? profile.EndDelaySeconds : 2.0;
            if (double.IsNaN(endDelay) || double.IsInfinity(endDelay) || endDelay < 0) endDelay = 2.0;
            var previous = floors.Count > 1 ? floors[floors.Count - 2].entryTime : 0.0;
            var finalStep = (last - previous) / pitch;
            if (double.IsNaN(finalStep) || double.IsInfinity(finalStep) || finalStep <= 0)
                finalStep = Math.Max(conductor.crotchetAtStart / pitch, 1.0 / Clock.Fps);
            // entryTime is the instant the final tile is entered. Keep one
            // final tile interval plus one output frame so the player reaches
            // the last tile before the termination check, even when the audio
            // clip reports only a streaming-buffer length.
            double chartEnd = conductor.dspTimeSong - Clock.DspOrigin
                + (conductor.addoffset + last) / pitch + finalStep + 1.0 / Clock.Fps;
            double musicEnd = scheduledMusicStartDsp - Clock.DspOrigin + scheduledMusicLengthSeconds;
            double end = Math.Max(chartEnd, musicEnd) + endDelay;
            if (double.IsNaN(end) || double.IsInfinity(end) || end <= 0)
                throw new InvalidOperationException("Invalid final tile time.");
            TotalFrames = checked((long)Math.Ceiling(end * profile.VideoFps) + 1);
            replayMusicScheduled = true;
            CheckRenderStorage(end);
            Main.Entry.Logger.Log(string.Format("[Render] Render end: chart={0:F2}s, music={1:F2}s, delay={2:F2}s, total frames={3}",
                chartEnd, musicEnd, endDelay, TotalFrames));
        }

        private void ConfigureSelectionFrames(scrConductor conductor,
            System.Collections.Generic.IList<scrFloor> floors, double pitch)
        {
            var startIndex = -1;
            var endIndex = -1;
            for (var index = 0; index < floors.Count; index++)
            {
                var floor = floors[index];
                if (floor == null) continue;
                if (floor.seqID == selectionStartTileForRun.Value) startIndex = index;
                if (floor.seqID == selectionEndTileForRun.Value) endIndex = index;
            }
            if (startIndex < 0 || endIndex < startIndex)
                throw new InvalidOperationException("The selected tile range is no longer available.");

            var startEntry = floors[startIndex].entryTime;
            var endEntry = floors[endIndex].entryTime;

            var startTime = conductor.dspTimeSong - Clock.DspOrigin
                + (conductor.addoffset + startEntry) / pitch;
            var endTime = conductor.dspTimeSong - Clock.DspOrigin
                + (conductor.addoffset + endEntry) / pitch;
            if (double.IsNaN(startTime) || double.IsInfinity(startTime)
                || double.IsNaN(endTime) || double.IsInfinity(endTime) || endTime <= startTime)
                throw new InvalidOperationException("Invalid selected tile range timing.");

            selectionStartFrameForRun = Math.Max(0L,
                FrameAtOrAfter(startTime, profile.VideoFps));
            selectionEndFrameForRun = Math.Max(selectionStartFrameForRun,
                FrameAtOrAfter(endTime, profile.VideoFps));
            TotalFrames = checked(selectionEndFrameForRun - selectionStartFrameForRun + 1);
            CheckRenderStorage((selectionEndFrameForRun + 1) / (double)profile.VideoFps);
            Main.Entry.Logger.Log(string.Format(
                "[Render] Selection render: tiles={0}-{1}, capture start={2:F2}s, end={3:F2}s, frames={4}.",
                selectionStartTileForRun.Value, selectionEndTileForRun.Value,
                selectionStartFrameForRun / (double)profile.VideoFps,
                selectionEndFrameForRun / (double)profile.VideoFps, TotalFrames));
        }

        private void CheckRenderStorage(double audioSeconds)
        {
            var bytes = RenderResources.VideoBytes(TotalFrames / (double)profile.VideoFps,
                profile.Width, profile.Height, profile.VideoFps, profile.BitrateMbps, profile.VideoCodec, profile.ProResProfile);
            var required = RenderResources.RequiredBytes(bytes, audioSeconds, captureAudioForRun,
                audio != null ? audio.SampleRate : 48000, audio != null ? audio.Channels : 8);
            var free = RenderResources.FreeBytes(Path.GetDirectoryName(OutputPath));
            Main.Entry.Logger.Log("[Render] Estimated storage: " + RenderResources.Size(required)
                + "; available: " + (free.HasValue ? RenderResources.Size(free.Value) : "unknown"));
            if (free.HasValue && free.Value < required)
                throw new IOException(Localization.Format("storage-insufficient", RenderResources.Size(required), RenderResources.Size(free.Value)));
            // Reserve the small recovery descriptor before rendering fills the
            // disk; failed/incomplete renders remove it during cleanup.
            if (captureAudioForRun)
                new RenderRecovery {
                    AudioOffset = selectionStartTileForRun.HasValue ? selectionStartFrameForRun / (double)profile.VideoFps : 0,
                    AudioDelay = ReplayAudioDelaySeconds,
                    GainDb = audioGainDbForRun, Codec = profile.AudioCodec, Hevc = profile.VideoCodec == VideoCodec.H265
                }.Save(OutputPath);
        }

        internal void RetryAudioMux(string manifest)
        {
            if (Busy)
            {
                if (State == RenderState.Failed && editorRecoveryRoutine != null) pendingRecoveryManifest = manifest;
                return;
            }
            var executable = ResolveFfmpegExecutable(Main.Settings);
            recoveryRunning = true;
            recoveryManifest = manifest;
            partialPath = audioPath = audioEncodedPath = muxPath = null;
            OutputPath = string.Empty;
            CompletionVisible = false;
            TotalFrames = CapturedFrames = 0;
            renderTimer.Reset();
            preserveRecovery = false;
            State = RenderState.Finishing;
            Message = Localization.Get("recovery-running");
            ShowToast(Message, 120f, false);
            System.Threading.Tasks.Task.Run(() => RenderRecovery.Retry(executable, manifest))
                .ContinueWith(result => recoveryResults.Enqueue(result));
        }

        private readonly ConcurrentQueue<System.Threading.Tasks.Task<string>> recoveryResults =
            new ConcurrentQueue<System.Threading.Tasks.Task<string>>();
        private static long FrameAtOrAfter(double seconds, int fps)
        {
            if (seconds <= 0.0) return 0L;
            // Subtract only floating-point noise around an exact frame edge.
            // Without this, e.g. 10.2 * 60 becoming 612.0000000001 would
            // incorrectly move one boundary one frame later than the other.
            var exact = seconds * fps;
            var nearest = Math.Round(exact);
            if (Math.Abs(exact - nearest) < 1e-7) exact = nearest;
            return checked((long)Math.Ceiling(exact));
        }

        private static double LongestClipLength(scrConductor conductor, double pitch)
        {
            double longest = 0.0;
            foreach (var source in new[] { conductor.song, conductor.song2, conductor.song3 })
            {
                if (source == null || source.clip == null) continue;
                longest = Math.Max(longest, source.clip.length / pitch);
            }
            return longest;
        }
        private void PrepareRenderCamera()
        {
            var camera = scrCamera.instance;
            if (camera == null) return;
            EditorRenderState.SyncBackgroundCameras(camera);
            // Do not call MoveCameraToPlayer or Refocus here. Those methods
            // overwrite the camera state/tweens created by the level's Move
            // Camera events. The game has already applied its normal camera
            // update during the preparation frames; FrameCapture only redirects
            // the existing cameras to the render target.
            var orthoSize = camera.camobj != null && camera.camobj.orthographic
                ? camera.camobj.orthographicSize : float.NaN;
            Main.Entry.Logger.Log(string.Format("[Render] Prepared render camera: zoom={0:F3}, ortho={1:F3}, player={2}",
                camera.zoomSize, orthoSize, ADOBase.controller != null && ADOBase.controller.playerOne != null));
        }
        private void ValidateLoadedLevel()
        {
            if (level == null)
                throw new InvalidOperationException("No Custom Level instance is available. Open a level in the editor or Custom Level player.");
            if (level.levelData == null)
                throw new InvalidOperationException("The Custom Level has no loaded chart data.");
            if (editor != null)
            {
                // scnEditor owns loading and the level maker while editing.
                // scnGame.isLoading is cleared by the gameplay start coroutine;
                // it can remain true for a fully loaded editor chart.
                if (editor.isLoading)
                    throw new InvalidOperationException("The editor is still loading the chart.");
                if (level.levelMaker == null || editor.floors == null || editor.floors.Count < 2)
                    throw new InvalidOperationException("The editor chart needs at least two tiles.");
            }
            else
            {
                if (level.isLoading)
                    throw new InvalidOperationException("Custom Level gameplay is still loading. Wait for the start prompt.");
                if (ADOBase.lm == null || ADOBase.lm.listFloors == null || ADOBase.lm.listFloors.Count < 2)
                    throw new InvalidOperationException("Custom Level gameplay has no playable tile path.");
            }
            if (ADOBase.controller == null || ADOBase.conductor == null)
                throw new InvalidOperationException("The gameplay controller or conductor is not ready.");
        }
        private static void AbortStartPrompt()
        {
            var controller = ADOBase.controller;
            var field = AccessTools.Field(typeof(scrController), "waitForStartCoCallCount");
            field.SetValue(controller, (int)field.GetValue(controller) + 1);
            scrUIController.instance.txtPressToStart.GetComponent<scrPressToStart>().HideText();
        }
    }
}
