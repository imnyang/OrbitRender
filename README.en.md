# OrbitRender

OrbitRender is a Unity Mod Manager mod that renders custom levels in A Dance of Fire and Ice (ADOFAI) into video files.

You can configure the resolution, FPS, bitrate, encoder, and more. Instead of recording gameplay in real time, OrbitRender renders each frame individually.

## Features

- **Video Rendering** — Up to 1024 Target FPS, 240 Video FPS, and custom resolutions
- **Multiple Encoders** — H.264, HEVC, VP9, AV1, ProRes, FFV1 (lossless), with support for NVIDIA NVENC, Intel QSV, AMD AMF, VAAPI, Vulkan, and Apple VideoToolbox
- **Audio Capture** — Capture in-game audio and encode it using AAC or Opus; FLAC (lossless) is also available for MKV and MOV
- **BGA Mode** — Render backgrounds without tiles, planets, gameplay effects, or hit sounds
- **Presets** — Built-in presets and the ability to save custom presets
- **Real-Time Progress** — Rendering speed, progress, estimated completion time, live preview, and video playback on the completion screen
- **RPC API** — Automate rendering through a local HTTP API
- **Automatic Updates** — Check for and install updates from official GitHub releases

Supports Windows, macOS, and Linux.

## Encoder notes

ProRes supports the `prores_ks` software encoder and available `prores_videotoolbox` Apple hardware encoding. Auto on macOS prefers VideoToolbox after a successful encoding probe. The export dialog's encoding tab offers Proxy, LT, Standard, HQ, 4444, and 4444 XQ; HQ is the default. Select Auto (MOV), MOV, or MKV as the container. The profile replaces bitrate, encoding speed, and bit depth settings and is saved in defaults and user presets. The 422 profiles output 10-bit 4:2:2; 4444 profiles preserve captured alpha. Capture remains 8-bit RGB/RGBA, so the output format does not increase source precision.

On macOS, H.264 and HEVC can also be encoded with Apple VideoToolbox (`h264_videotoolbox`, `hevc_videotoolbox`). They are offered after a successful encoding probe, and Auto prefers them, as it prefers the GPU encoder on other systems. VideoToolbox H.264 has no 10-bit profile, so 10-bit H.264 is encoded in software (`libx264`); 10-bit HEVC is encoded as Main 10.

FFV1 is a lossless codec that preserves every pixel exactly. It is written to MKV with software encoding; bitrate and encoding speed do not apply. When the FFmpeg build and GPU provide the Vulkan FFV1 encoder (`ffv1_vulkan`), it is offered in the encoder dropdown after an availability probe, and [Auto] prefers it — this path uploads the native RGB surface and preserves chroma resolution exactly. Aligned lossless audio (FLAC) can be selected as well. Files are very large, making it best suited as a master for editing or re-encoding.

Software AV1 uses `libsvtav1` first and automatically falls back to `libaom-av1` when the FFmpeg build does not include SVT-AV1. For 8-bit 4:2:0 output, OrbitRender can convert frames to NV12 on the GPU to reduce readback and FFmpeg input work; if the GPU, shader, color space, resolution, or encoder does not support it, the render automatically falls back to RGB input. 10-bit, ProRes, and Vulkan FFV1 output use the RGB input path.

## Installation

1. Download the latest version from [Releases](../../releases).
2. Extract the archive and place the mod folder in `A Dance of Fire and Ice/Mods/`.
3. Launch the game with Unity Mod Manager installed.

FFmpeg is required for rendering. If FFmpeg is not installed, no prompt appears when the game starts; OrbitRender asks whether you want to install it automatically when you first press the render button, and installs it into `A Dance of Fire and Ice/ffmpeg/<platform>/`. Files in an existing `Mods/OrbitRender/FFmpeg/` or `Mods/TUFReplay/FFmpeg/` folder, or in `ADanceOfFireAndIce.app/Contents/ffmpeg/` where earlier versions installed it on macOS, are verified and copied into the shared location without deleting the originals. A manually configured FFmpeg executable path takes precedence.

FFmpeg is not included in the mod distribution.

## Usage

Open a custom level in the ADOFAI editor, then select `File → Export Video` or press `F6`.

For six seconds after audio capture ends, OrbitRender checks whether the live audio clock has resumed. If it stalls, OrbitRender doubles the game's audio buffer up to 2048 samples and shows the game's buffer-change notification. This setting is saved by the game, so a buffer raised for a Bluetooth device stays raised when switching back to wired audio. Pauses and frames longer than 0.2 seconds are excluded from detection.

The default output folder is `~/Videos/A Dance of Fire and Ice/OrbitRender`. Enter an **Output folder** or choose one with Browse in the F6 export dialog or OrbitRender's basic settings in Unity Mod Manager. Both use the same setting; clear the field to use the default.

Export settings show estimated video size, temporary storage requirements and available disk space. Storage is checked again once playback timing is known. ProRes and FFV1 estimates are conservative, not guaranteed sizes.

Advanced export settings offer FFmpeg CPU frame pool budgets of 64, 256 (default), or 512 MiB. GPU/native encoder allocations are additional; at least one frame is allocated even if it exceeds the budget.

If the game window stays unfocused or minimized for five seconds during a render, OrbitRender shows a notice that render speed may be reduced. Focusing the game window dismisses the notice and restores render speed.

If audio muxing fails after video encoding finishes, the video, WAV and `.recovery.json` are preserved. Use **Retry audio mux** in the error dialog or select the recovery file in advanced export settings after restarting. Keep the bundle in the same folder. Successful recovery cleans up intermediate files and never overwrites an existing final video.

Export inputs show inline errors and focus the first invalid field when submitted. FPS, bit depth, encoder, and audio settings include explanations and compatibility guidance.

Use **Add to queue** or the **Queue** tab to register full-map or selection renders with different settings for the currently open map. Settings and output folders are captured when added. Reorder, remove, run sequentially, or pause after the current render. Failure or cancellation preserves waiting jobs and pauses the queue; changing maps also pauses it. The list lasts for the current game session.

The export dialog lets you turn the completion screen on or off. The completion screen supports `Space`/`K` play/pause, arrow-key seeking, `,`/`.` frame stepping, `F` to expand the player, and `Esc` to close.

Render error dialogs offer **Copy diagnostic information** to copy the error, output settings, encoder, system/GPU details and file paths to the clipboard. Reports are not sent automatically.

To control rendering from another mod, see the [C# API documentation](docs/CSharp-API.md) (Korean). Replay renders are requested by TUFReplay, and overlay and key-viewer mods integrate through TUFReplay's `ReplayApi`, not OrbitRender ([Overlay API notice](docs/Overlay-API.md), Korean).

## Environment variables

You do not need these for normal use. They are meant for troubleshooting and automation; set them before launching the game.

| Variable | Value | Effect |
| --- | --- | --- |
| `ORBITRENDER_DISABLE_UPDATE` | `1` | Skips the update check at startup. |
| `ORBITRENDER_GPU_NV12` | `0` | Turns off GPU NV12 conversion for 8-bit 4:2:0 output and uses RGB input instead. When unset, NV12 is used automatically if supported. |
| `ORBITRENDER_GPU_FLIP` | `1` | For `h264_nvenc` on Direct3D 11, flips frames vertically on the GPU instead of with FFmpeg's `vflip`. Needs async GPU readback and has no effect with NV12 input. Off by default. |
| `ORBITRENDER_MANUAL_CAMERAS` | `0` or `1` | Controls whether the gameplay cameras are rendered directly in every simulated frame. The default depends on how the game runs: in headless (batch mode) it is on unless set to `0`; in a normal run it is off unless set to `1`. |

## Build

Build with `./build.ps1` or `GAME_DIR="/path/to/game" bash ./build.sh`. Building from Rider also creates `Build/OrbitRender-yyyyMMdd-HHmmss-fff.zip` automatically. The ZIP contains the mod DLL, `Info.json`, UI bundles, and license files under `docs/`. Translation files are embedded in the mod DLL and are not separate ZIP files.

UI Toolkit bundles are built by `UiToolkitRuntime/build-assets.ps1` or `UiToolkitRuntime/build-assets.sh` using the Unity Editor. The editor is resolved from `-UnityEditor`/`--unity`, the `UNITY_EDITOR` environment variable, `PATH`, or the default Unity Hub install location. Build scripts leave up-to-date bundles alone, and Debug builds require only the current platform bundle. The bash build includes bundles for all platforms by default; pass `--for-this-machine` to include only the current platform's bundle. Alternatively, select platforms explicitly with `UI_PLATFORMS` (bash) or `-UiPlatforms` (PowerShell), or download the CI `ui-bundles` artifact and extract it into `OrbitRender/bin/Release/ui/`; then C# can be built without Unity installed.

## License

OrbitRender is licensed under the [MIT License](./LICENSE).
