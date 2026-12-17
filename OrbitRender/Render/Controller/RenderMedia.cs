using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
using HarmonyLib;
using OrbitRender.Patches;
using OrbitRender.Core;
using OrbitRender.Core.Formats;
using OrbitRender.Core.Settings;
using OrbitRender.Render.Capture;
using OrbitRender.Render.Hosting;
using OrbitRender.Render.Jobs;
using OrbitRender.Render.Recovery;
using OrbitRender.Render.State;
using OrbitRender.Renderer;
using TUFReplayRenderer.Replay;

namespace OrbitRender.Render.Controller
{
    using System.Collections.Generic;

    /// <summary>
    /// Owns the render's audio and media session: song decoding, DSP scheduling,
    /// input-offset overrides and captured game audio. Controller and run state are
    /// passed in explicitly so this class does not depend on RendererController's
    /// per-render fields.
    /// </summary>
    internal sealed class RenderMedia
    {
        private readonly RendererController controller;
        private UnityWebRequest songRequest;
        private UnityWebRequest pendingSongRequest;
        private CalibrationPreset overriddenCalibrationPreset;
        private int overriddenInputOffset;
        private bool inputOffsetOverridden;
        private double scheduledMusicStartDsp;
        private double scheduledMusicLengthSeconds;
        private bool audioRealtimePacing;
        private double audioPacingOrigin;
        private long latePlaySoundSchedules;

        internal RenderMedia(RendererController controller)
        {
            this.controller = controller;
        }

        internal GameAudioCapture Audio { get; set; }
        internal bool CaptureAudio { get; set; }
        internal float AudioGainDb { get; set; }
        internal long LatePlaySoundSchedules => latePlaySoundSchedules;
        internal bool RealtimePacing => audioRealtimePacing;

        internal void BeginRealtimePacing(long timelineFrame, int videoFps)
        {
            if (audioRealtimePacing) return;
            audioRealtimePacing = true;
            audioPacingOrigin = Time.realtimeSinceStartupAsDouble - timelineFrame / (double)videoFps;
            Main.Entry.Logger.Log("[Render] Unity AudioRenderer returned no samples; pacing the render to realtime for the AudioListener fallback.");
        }

        internal void ResetForRun()
        {
            audioRealtimePacing = false;
            audioPacingOrigin = 0.0;
            latePlaySoundSchedules = 0;
        }

        internal void ClampLatePlaySoundSchedule(ref double time)
        {
            if (Audio == null || controller.Clock == null
                || double.IsNaN(time) || double.IsInfinity(time)) return;

            var renderedUntil = Audio.RenderedUntilDsp(controller.Clock.DspOrigin);
            if (double.IsNaN(renderedUntil) || double.IsInfinity(renderedUntil)
                || time >= renderedUntil) return;

            // One sample after the consumed boundary is the earliest point
            // that AudioRenderer can still include in the next block. This
            // preserves the original timestamp whenever it is still future.
            var sampleLead = 1.0 / Math.Max(1, Audio.SampleRate);
            time = renderedUntil + sampleLead;
            latePlaySoundSchedules++;
        }

        internal IEnumerator PrepareCustomSoundEffects(RenderRun run)
        {
            var level = run.Level;
            if (level == null) yield break;
            Main.Entry.Logger.Log("[Render] Preloading Play Sound Effect clips before the Target FPS clock starts.");
            var reloadMethod = AccessTools.Method(typeof(scnGame), "ReloadCustomSoundsCo");
            if (reloadMethod == null)
                throw new MissingMethodException(typeof(scnGame).FullName, "ReloadCustomSoundsCo");
            var reload = reloadMethod.Invoke(level, new object[] { false }) as IEnumerator;
            if (reload != null) yield return reload;
            Main.Entry.Logger.Log("[Render] Play Sound Effect clip preload completed.");
        }

        internal IEnumerator PrepareSongClip(RenderRun run)
        {
            var level = run.Level;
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

        internal void OverrideInputOffsetForRender()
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

        internal void RestoreInputOffsetAfterRender()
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

        internal void DisposeSongRequest()
        {
            var request = songRequest;
            songRequest = null;
            request?.Dispose();
        }

        internal void DisposePendingSongRequest()
        {
            var request = pendingSongRequest;
            pendingSongRequest = null;
            request?.Dispose();
        }

        // Replays keep the recorded input offset so judgments match the run.
        // ADOFAI draws the planets one input offset behind the song it mixes,
        // so all output audio starts that much later to stay on the picture.
        internal bool HasReplayMedia(RenderRun run) => run?.ReplayRequest?.HasMedia == true;

        internal void PublishReplayVideo(RenderRun run, string input, bool hasGameAudio)
        {
            var publisher = new ReplayVideoPublisher(controller.FFmpegPath, run.ReplayRequest, run.ReplayDriver,
                run.Profile, run.ReplayAudioDelaySeconds);
            publisher.Publish(input, run.OutputPath, run.CapturedFrames, hasGameAudio);
        }

        internal void ScheduleAudio(RenderRun run, scrConductor conductor)
        {
            if (conductor == null || conductor.song == null)
                throw new InvalidOperationException("ADOFAI did not provide a song source before StartMusic.");

            var clock = controller.Clock;
            var profile = run.Profile;
            double pitch = conductor.song.pitch;
            clock.AnchorDsp(AudioSettings.dspTime);
            conductor.dspTime = clock.DspTime;
            conductor.dspTimeSong = conductor.dspTime + 1.0;
            double countdown = conductor.separateCountdownTime
                ? conductor.crotchetAtStart * conductor.adjustedCountdownTicks / pitch : 0.0;
            double songStart = conductor.dspTimeSong + countdown;
            scheduledMusicStartDsp = songStart;
            scheduledMusicLengthSeconds = LongestClipLength(conductor, pitch);
            Main.Entry.Logger.Log(string.Format(
                "[Render] Audio schedule: start={0:F3}s, level offset={1:F3}s, countdown={2:F3}s, pitch={3:F3}.",
                songStart - clock.DspOrigin, conductor.addoffset, countdown, pitch));

            if (CaptureAudio && Audio == null)
            {
                Audio = new GameAudioCapture();
                Audio.Begin(run.AudioPath, profile.VideoFps);
                // The streamed encoder starts the audio at output frame zero.
                // Shifted audio is aligned by the final WAV mux instead.
                if (!run.SelectionStartTileForRun.HasValue && run.ReplayAudioDelaySeconds == 0.0)
                    Audio.BeginConcurrentEncoding(controller.FFmpegPath, run.AudioEncodedPath, AudioGainDb, profile.AudioCodec);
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
            if (Audio != null)
            {
                Main.Entry.Logger.Log("[Render] Game audio capture started: "
                    + Audio.SampleRate + " Hz, " + Audio.Channels + " channels.");
            }
        }

        internal void ScrubReplayAudio(scrConductor conductor, double songTime)
        {
            var clock = controller.Clock;
            var schedule = CheckpointAudioSchedule.Create(clock.DspTime, songTime,
                conductor.song.pitch, conductor.addoffset,
                conductor.separateCountdownTime ? conductor.crotchetAtStart * conductor.countdownTicks : 0);
            AudioManager.Instance.StopAllSounds();
            conductor.dspTime = clock.DspTime;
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
            conductor.songposition_minusi = clock.SongPosition(conductor.dspTimeSong,
                conductor.song.pitch, conductor.addoffset, RendererController.InputCalibrationSeconds);
        }

        internal void MusicScheduled(RenderRun run)
        {
            var conductor = ADOBase.conductor;
            var clock = controller.Clock;
            double pitch = conductor.song.pitch;
            if (pitch <= 0 || double.IsNaN(pitch) || double.IsInfinity(pitch))
                throw new InvalidOperationException("Invalid song pitch.");
            var floors = ADOBase.lm.listFloors;
            if (run.SelectionStartTileForRun.HasValue)
            {
                // OnMusicScheduled has now run the game's Scrub, which moves
                // dspTimeSong to the selected checkpoint. Match secondary
                // music sources to the same clip position before DSP advances.
                if (run.SelectionStartTileForRun.Value > 0)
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
                if (Audio != null) AudioSchedulePatch.PreSchedulePlaySoundEffects(
                    clock.SongPosition(conductor.dspTimeSong, pitch, conductor.addoffset, 0));
                ConfigureSelectionFrames(run, conductor, floors, pitch);
                return;
            }
            if (Audio != null) AudioSchedulePatch.PreSchedulePlaySoundEffects();
            double last = floors[floors.Count - 1].entryTime;
            var profile = run.Profile;
            double endDelay = profile != null ? profile.EndDelaySeconds : 2.0;
            if (double.IsNaN(endDelay) || double.IsInfinity(endDelay) || endDelay < 0) endDelay = 2.0;
            var previous = floors.Count > 1 ? floors[floors.Count - 2].entryTime : 0.0;
            var finalStep = (last - previous) / pitch;
            if (double.IsNaN(finalStep) || double.IsInfinity(finalStep) || finalStep <= 0)
                finalStep = Math.Max(conductor.crotchetAtStart / pitch, 1.0 / clock.Fps);
            // entryTime is the instant the final tile is entered. Keep one
            // final tile interval plus one output frame so the player reaches
            // the last tile before the termination check, even when the audio
            // clip reports only a streaming-buffer length.
            double chartEnd = conductor.dspTimeSong - clock.DspOrigin
                + (conductor.addoffset + last) / pitch + finalStep + 1.0 / clock.Fps;
            double musicEnd = scheduledMusicStartDsp - clock.DspOrigin + scheduledMusicLengthSeconds;
            double end = Math.Max(chartEnd, musicEnd) + endDelay;
            if (double.IsNaN(end) || double.IsInfinity(end) || end <= 0)
                throw new InvalidOperationException("Invalid final tile time.");
            run.TotalFrames = checked((long)Math.Ceiling(end * profile.VideoFps) + 1);
            run.ReplayMusicScheduled = true;
            CheckRenderStorage(run, end);
            Main.Entry.Logger.Log(string.Format("[Render] Render end: chart={0:F2}s, music={1:F2}s, delay={2:F2}s, total frames={3}",
                chartEnd, musicEnd, endDelay, run.TotalFrames));
        }

        private void ConfigureSelectionFrames(RenderRun run, scrConductor conductor,
            IList<scrFloor> floors, double pitch)
        {
            var startIndex = -1;
            var endIndex = -1;
            for (var index = 0; index < floors.Count; index++)
            {
                var floor = floors[index];
                if (floor == null) continue;
                if (floor.seqID == run.SelectionStartTileForRun.Value) startIndex = index;
                if (floor.seqID == run.SelectionEndTileForRun.Value) endIndex = index;
            }
            if (startIndex < 0 || endIndex < startIndex)
                throw new InvalidOperationException("The selected tile range is no longer available.");

            var clock = controller.Clock;
            var startEntry = floors[startIndex].entryTime;
            var endEntry = floors[endIndex].entryTime;

            var startTime = conductor.dspTimeSong - clock.DspOrigin
                + (conductor.addoffset + startEntry) / pitch;
            var endTime = conductor.dspTimeSong - clock.DspOrigin
                + (conductor.addoffset + endEntry) / pitch;
            if (double.IsNaN(startTime) || double.IsInfinity(startTime)
                || double.IsNaN(endTime) || double.IsInfinity(endTime) || endTime <= startTime)
                throw new InvalidOperationException("Invalid selected tile range timing.");

            run.SelectionStartFrameForRun = Math.Max(0L,
                FrameAtOrAfter(startTime, run.Profile.VideoFps));
            run.SelectionEndFrameForRun = Math.Max(run.SelectionStartFrameForRun,
                FrameAtOrAfter(endTime, run.Profile.VideoFps));
            run.TotalFrames = checked(run.SelectionEndFrameForRun - run.SelectionStartFrameForRun + 1);
            CheckRenderStorage(run, (run.SelectionEndFrameForRun + 1) / (double)run.Profile.VideoFps);
            Main.Entry.Logger.Log(string.Format(
                "[Render] Selection render: tiles={0}-{1}, capture start={2:F2}s, end={3:F2}s, frames={4}.",
                run.SelectionStartTileForRun.Value, run.SelectionEndTileForRun.Value,
                run.SelectionStartFrameForRun / (double)run.Profile.VideoFps,
                run.SelectionEndFrameForRun / (double)run.Profile.VideoFps, run.TotalFrames));
        }

        private void CheckRenderStorage(RenderRun run, double audioSeconds)
        {
            var profile = run.Profile;
            var bytes = RenderResources.VideoBytes(run.TotalFrames / (double)profile.VideoFps,
                profile.Width, profile.Height, profile.VideoFps, profile.BitrateMbps, profile.VideoCodec, profile.ProResProfile);
            var required = RenderResources.RequiredBytes(bytes, audioSeconds, CaptureAudio,
                Audio != null ? Audio.SampleRate : 48000, Audio != null ? Audio.Channels : 8);
            var free = RenderResources.FreeBytes(Path.GetDirectoryName(run.OutputPath));
            Main.Entry.Logger.Log("[Render] Estimated storage: " + RenderResources.Size(required)
                + "; available: " + (free.HasValue ? RenderResources.Size(free.Value) : "unknown"));
            if (free.HasValue && free.Value < required)
                throw new IOException(Localization.Format("storage-insufficient", RenderResources.Size(required), RenderResources.Size(free.Value)));
            // Reserve the small recovery descriptor before rendering fills the
            // disk; failed/incomplete renders remove it during cleanup.
            if (CaptureAudio)
                new RenderRecovery {
                    AudioOffset = run.SelectionStartTileForRun.HasValue ? run.SelectionStartFrameForRun / (double)profile.VideoFps : 0,
                    AudioDelay = run.ReplayAudioDelaySeconds,
                    GainDb = AudioGainDb, Codec = profile.AudioCodec, Hevc = profile.VideoCodec == VideoCodec.H265
                }.Save(run.OutputPath);
        }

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

        internal void PrepareAudioConfiguration(RenderProfile profile)
        {
            if (!CaptureAudio) return;
            try
            {
                var configuration = AudioSettings.GetConfiguration();
                Main.Entry.Logger.Log("[Render] Unity audio configuration: " + configuration.sampleRate
                    + " Hz, DSP buffer=" + configuration.dspBufferSize + " samples, real voices="
                    + configuration.numRealVoices + ", virtual voices=" + configuration.numVirtualVoices + ".");
                var requestedBuffer = RecommendedAudioDspBufferSize(configuration.sampleRate,
                    profile != null ? profile.VideoFps : 60);
                if (requestedBuffer <= 0 || configuration.dspBufferSize <= requestedBuffer) return;

                // A DSP block larger than a video frame can make AudioRenderer return no samples.
                // RenderGameState restores the original buffer size after capture.
                configuration.dspBufferSize = requestedBuffer;
                var reset = AudioSettings.Reset(configuration);
                var actual = AudioSettings.GetConfiguration();
                Main.Entry.Logger.Log("[Render] Renderer audio DSP buffer request: " + requestedBuffer
                    + " samples for InGame FPS " + (profile != null ? profile.TargetFps.ToString() : "60")
                    + ", reset=" + reset + ", actual=" + actual.dspBufferSize + ".");
            }
            catch (Exception ex)
            {
                Main.Entry.Logger.Log("[Render] Could not normalize the Unity audio DSP buffer: " + ex.Message);
            }
        }

        private static int RecommendedAudioDspBufferSize(int sampleRate, int targetFps)
        {
            if (sampleRate <= 0 || targetFps <= 0) return 0;
            var samplesPerTargetFrame = sampleRate / (double)targetFps;
            // Unity supports 32-sample DSP buffers on the desktop target.
            // InGame FPS can reach 1024, where one 48 kHz frame is only
            // about 47 samples; starting at 64 would make the DSP block
            // larger than a capture frame again.
            var result = 32;
            while (result < 512 && result * 2 <= samplesPerTargetFrame)
                result *= 2;
            return result;
        }

        internal void WaitForAudioFrame(RenderRun run, long simulationFrameIndex)
        {
            if (!CaptureAudio || !audioRealtimePacing || audioPacingOrigin <= 0.0) return;
            var target = audioPacingOrigin + simulationFrameIndex / (double)run.Profile.TargetFps;
            while (!controller.CancellationRequested)
            {
                // Leave a small margin for the game frame itself. Sleeping
                // blocks only the main-thread simulation; Unity's audio thread
                // continues producing samples for the fallback capture.
                var remaining = target - Time.realtimeSinceStartupAsDouble - 0.002;
                if (remaining <= 0.0) break;
                var milliseconds = (int)Math.Floor(remaining * 1000.0);
                if (milliseconds > 0) System.Threading.Thread.Sleep(milliseconds);
                else System.Threading.Thread.Yield();
            }
        }

        internal static void StopPlayback()
        {
            AudioListener.pause = true;
            foreach (var source in UnityEngine.Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
                if (source != null) source.Stop();
        }
    }
}
