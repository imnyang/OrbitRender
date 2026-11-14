# OrbitRender overlay

The in-game export view uses Preact and OneJS v2.3.5 on Unity UI Toolkit. TileScope and Next.js are removed. F6 and the editor Export Video action open the OneJS view. The old uGUI export dialog and its fallback are removed; initialization failures show an error notice.

## In-game controls

The overlay reads the current C# settings when opened. The native view groups settings into five tabs, ordered Basic, Game, Output, Advanced, Queue:

- Basic: built-in and saved user presets, preset saving, custom dimensions/bitrate, independent game/video FPS, audio codec, gain in dB and percent, slider, and audio preview.
- Game: end delay, BGA mode, planet rings, song title, countdown, result text, hit judgments, mod overlay, and gameplay HUD visibility.
- Output: container, folder picker, filename template/variables/preview, available space and full/selection size estimates, and default-setting controls.
- Advanced: audio recovery, available encoder detection/refresh, codec compatibility, ProRes profile, encoding speed, bit depth, frame buffer policy/memory estimate, render preview, and opening the output folder.
- Queue: full/selection enqueue, start, pause after the current item, clear finished items, reorder/remove items, status/errors, and open completed output.

Every tab shares a compact output summary and full/selection render actions. Each tab retains its scroll position. Output settings appear once in the dedicated Output tab. Invalid values show field errors; submitting them selects and focuses the relevant field, including opening Output for incompatible containers and invalid filenames/folders. Settings and rendering commands use the existing C# services rather than browser preview state.

The left panel follows the browser/shadcn dark palette and Orbit typography. It is 540px wide, capped at 95% of the viewport, with grouped settings, paired resolution/FPS fields, aligned single-field labels, compact visibility checkboxes, and a preset-saving form opened from its section heading. The output summary and two render actions stay pinned at the bottom. Queue additions live in the Queue tab; saving defaults lives with output settings. See `DESIGN.md` for the user-selected layout direction.

The header reuses `public/logo.svg`. The OneJS build rasterizes that original into a transparent 160px `logo.png` with the build-only resvg dependency; the mod distributes it beside `app.js` and displays it as a native 36px Image. Closing the overlay clears its cached texture.

The game supplies the background. Document and panel roots use `PickingMode.Ignore`; only the settings panel and popup menus receive pointer input. Background clicks and wheel input pass through to the editor. Clicking the background releases text focus; text editing and captured panel drags keep their input local. Active renders and modal notices retain their input blocking. No iframe, second camera, browser engine, or captured game stream is created.

`onejs/overlay.uss` defines layout and `onejs/overlay-dark.uss` supplies the in-game dark surfaces, text, focus, error, and popup states. Both are embedded in `app.js`; the browser preview has its own stylesheet. Popup styles are shared with this overlay's panel root and removed when it closes.

The UI asset bundle and panel template are cached across window opens. Each window gets its own PanelSettings clone. Deferred destruction of an old window cannot unload the next window's theme or font. Mod unload releases the bundle container while allowing detached panel references to finish their cleanup.

## Build

From the repository root on Windows:

```powershell
./build.ps1
```

The first build requires Bun, Git, the existing mod build toolchain, and Unity 6000.3.25f1 with Windows, Linux, and macOS standalone build support. `-UnityEditor` selects the Unity executable. The preparation script downloads the pinned official OneJS source into ignored `packages/OneJS`, builds the JS, and builds platform UI assets. UI asset changes invalidate the build signature automatically.

The generated mod ZIP includes the C# runtime, native Puerts libraries, JS bundle, theme/font assets, and dependency licenses. No Unity game assemblies are redistributed. The stylesheet runtime targets Unity 6000.3; other Unity versions receive an explicit error.

Frontend-only commands, from `web/`:

```sh
bun install --frozen-lockfile
bun run dev
bun run typecheck
bun run build
bun run build:onejs
```

- `dist/`: browser preview using Preact compatibility aliases and the retained shadcn/Base UI components. Its settings are local preview state.
- `dist-onejs/app.js`: in-game IIFE using `onejs-preact`, OneJS DOM initialization/import transformation, native UI Toolkit fields, and embedded USS. Browser renderer dependencies are rejected by the build.

The existing shadcn sources remain in `src/components/ui/` as the browser preview and design reference. They are not imported into the OneJS runtime.

## Validation

```powershell
./OneJSRuntime/verify-assets.ps1
./OneJSRuntime/verify-export.ps1
./OneJSRuntime/verify-export.ps1 -CaptureLayout
```

The asset check executes the actual cache source in Unity and checks 30 overlapping opens, old-panel cleanup, a single loaded bundle, surviving font/theme references, and release/reopen. The export check verifies the built C# draft/session and drives fields/buttons through the actual OneJS bundle in Unity. These checks do not automate ADOFAI or render a video. See `VALIDATION.md` for recorded results and test boundaries.

Source locations: `onejs/index.tsx` (native view), `onejs/bridge.ts` (bridge schema), `../OrbitRender/UI/ExportDraft.cs` (options/validation), `ExportOverlaySession.cs` (commands), `ExportOverlayView.cs` (five-tab model), and `OneJsOverlay.cs` (game host). Browser preview defaults remain in `src/settings.ts`; the native runtime uses the existing C# settings and validation.
