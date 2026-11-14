# Overlay validation

Validated on 2026-11-12; layout revision verified on 2026-11-13. Branch: `codex/onejs-ingame-overlay`.

## Runtime lifecycle regression

`OneJSRuntime/verify-assets.ps1` passed in Unity 6000.3.25f1 against the actual `OverlayAssets.cs` source and built Windows asset bundle:

- Opened 30 panels with each new panel created before the previous panel was destroyed.
- Verified exactly one shared UI bundle remained loaded.
- Verified old-panel cleanup preserved the new panel's theme and Korean font asset.
- Released the bundle container with a live panel, verified its resources survived, and reopened successfully.

This reproduces the ordering that previously caused a duplicate AssetBundle load. It exercises Unity asset ownership, not the complete ADOFAI host or render pipeline.

## Frontend and build

- Preact browser and OneJS TypeScript projects passed type checking.
- The OneJS bundle includes the required DOM injection and C# import transformation; its module graph excludes browser renderer dependencies.
- The C# mod and distribution ZIP build passed.
- Biome checks passed on the changed OneJS frontend/build files.
- The obsolete uGUI export implementation and advanced-dialog action were removed. No automatic fallback remains.

The earlier browser preview was exercised at 375px and 1280px, including resolution presets, custom dimensions, validation, codec selection, sidebar toggling, transparent background, and keyboard focus. Those checks do not establish native UI layout correctness.

## Export feature port

`OneJSRuntime/verify-export.ps1` passed against the final built mod and native JS bundle:

- 134 C# checks: portable preset fields reach render options and round-trip through saved settings; raw JSON bridge values decode; built-in/user presets load; invalid dimensions, FPS, delay, audio gain, and incompatible containers are rejected; ProRes retains the saved bitrate; invalid submission chooses the proper tab and field; queue reorder/remove and stale-row handling work.
- The actual OneJS bundle ran in Unity 6000.3.25f1 with UI Toolkit controls. The layout revision dispatched 47 field changes and 31 button clicks across four tabs, covering every action, output-folder blur persistence, filename-variable insertion, and close. The preset-saving foldout was also expanded. Queue-add buttons now occur only in the Queue tab, reducing repeated clicks from the earlier 37.
- The native UI test uses fixtures and a recording bridge. It verifies native event wiring, not actual file dialogs, audio playback, FFmpeg detection, queue execution, or video output. Those actions call the existing game services in `ExportOverlaySession`.

| Former export dialog area | Native implementation |
| --- | --- |
| Presets, custom resolution/bitrate, independent FPS, folder/storage | Basic tab; existing presets and resource estimates |
| Audio capture, compatible codec, dB/percent/slider, preview | Basic tab; existing audio catalog and preview service |
| End delay, BGA, all seven visibility switches | Game tab; corresponding render request fields |
| Recovery, compatible encoder detection/refresh, ProRes, speed/depth | Advanced tab; existing recovery/encoder services |
| Buffer policy/estimate, preview, open-folder switches | Advanced tab; corresponding render request fields |
| Queue full/selection, start/pause/clear, reorder/remove/status/output | Queue tab; existing renderer queue |
| Filename template/help/variables/preview, container, defaults | Shared fields/actions; existing filename parser and settings persistence |
| Full and selected-tile exports | Shared actions; inclusive selection endpoints and existing renderer |

## Delivery gate scope

- Hard Gate PASS for implemented behavior: native controls have C# commands; invalid submission shows field errors and focuses the relevant field; failed initialization shows an error notice. No fabricated content or visual assets were added. Native input routing is covered by the Unity check; real-game output remains outside this gate.
- Purpose Gate PASS: the existing light sidebar and restrained focus accent are retained; transparency exposes the actual game. No new decorative effects were introduced.
- Liveliness PASS for the existing tool layout: ENERGY 1 / RHYTHM 1 / MOTION 1, with settings as the focal point and grouping supplied by field spacing.
- Lifecycle craftsmanship PASS: the Unity regression confirms overlapping opens retain a single bundle and live font/theme references.

## Layout revision delivery gate, 2026-11-13

Direction: the user's choice of a left settings panel plus the existing web/shadcn appearance, recorded in `DESIGN.md`. ENERGY 1 / RHYTHM 2 / MOTION 1.

- Hard Gate PASS for the revised native layout: the full frontend and mod builds passed, all actions remained wired in the Unity check, and 12 actual layout cases passed (four tabs at 375x720, 1280x720, and 1920x1080). Visible fields retained nonzero dimensions and stayed inside the panel; the two footer actions remained on screen. Collapsed preset fields were excluded until expanded.
- Purpose Gate PASS: grouped spacing follows video/audio/output tasks; paired dimensions and FPS reduce scanning; compact checkboxes remove text-field styling from toggles; only Export carries the dark plum emphasis. The panel retains the existing palette and font, with no new visual assets or animation.
- Liveliness PASS: the declared dials match the grouped form, restrained tab states, and single primary action. Structural whitespace separates settings without repeated cards.
- Craftsmanship PASS for this change: `verify-export.ps1 -CaptureLayout` rendered all 12 cases to PNG through Unity's real panel Repaint/Render stages, with geometry assertions. The basic, visibility, and advanced renders were visually inspected. The contrast checker measured secondary text/surface at 6.88:1, primary text/button at 13.08:1, error text/surface at 7.46:1, and input border/white at 3.23:1 (non-text threshold 3:1).

These images use test fixtures and a transparent game area, not a captured ADOFAI chart. The checks do not establish native keyboard traversal or a complete video render in the running game. Long translated labels, real encoder-probe results, and live game input still need in-game observation.

## Dark style and background input, 2026-11-13

- Hard Gate PASS for the changed paths: full frontend/mod builds and the existing 134 C# checks passed. The dark OneJS bundle retained all 47 field changes and 31 button actions. Four tabs rendered in the same 12 viewport combinations. A real DropdownField menu was opened and its dark surface was checked.
- Purpose Gate PASS: the user explicitly requested dark styling. The existing browser dark palette supplies near-black surfaces, light text, and the pink Export/focus accent. Dark USS is separate from layout USS; native popups inherit it through this overlay's panel root.
- Liveliness PASS: ENERGY 1 / RHYTHM 2 / MOTION 1 and the existing groups remain; Export retains the only prominent fill, with no decorative motion or assets.
- Craftsmanship PASS for this change: the actual shared `OverlayInput` implementation passed Unity hit-test/focus/capture checks: the background picked no element and passed input; the settings panel blocked it; text focus blocked shortcuts while background wheel input remained free; a background click released focus; a captured drag blocked background input until release. Open popup input remained local. Secondary text/surface measured 7.72:1, primary button text/fill 7.68:1, and input border/surface 3.67:1 (non-text threshold 3:1).

The game-side gate now uses the overlay's pointer/focus state rather than simply treating an open overlay as modal. Mouse-wheel gating uses pointer state independently of text focus. Busy renders and modal dialogs retain their previous blocking. This was verified in Unity with the real bundle/runtime, not by clicking or rendering a full video in ADOFAI.

## Original header logo restored, 2026-11-13

- Hard Gate PASS: the existing SVG was reused at the user's request. The full frontend build passed, and the actual Unity runtime loaded the generated PNG beside the JS bundle. Existing field/button, popup, input, and viewport checks passed with the image in the header.
- Purpose Gate PASS: the logo identifies OrbitRender using its original geometry and colors. resvg is a build-only dependency; runtime rendering uses a native Image, with fixed dimensions and ignored picking.
- Liveliness PASS: the original orbit/star mark restores the existing product identity. Dials, layout, and Export emphasis remain unchanged.
- Craftsmanship PASS for the logo change: the actual Unity render was visually inspected on the dark header. The build generates a transparent 160px texture and displays it at 36px. The distribution includes `onejs/logo.png`; overlay disposal clears the image cache. ADOFAI itself was not visually driven for this check.

## UI simplification, 2026-11-13

Direction: widen the native panel from 440px to 540px and reduce repeated settings. ENERGY 1 / RHYTHM 2 / MOTION 1. Five tabs follow Basic, Game, Output, Advanced, Queue; their numeric bridge IDs preserve the original four IDs and add Output as 4. Folder, filename, container, storage and defaults now appear only in Output. Single fields align labels horizontally; dimensions and FPS stay paired. Preset saving opens from the section heading. A persistent output summary precedes the two render actions.

- Hard Gate PASS for the changed UI: frontend type checking/build and C# Release/distribution build passed; 131 portable-option/validation checks passed, including switching to Output for an incompatible container. The real OneJS bundle dispatched 32 field changes and 27 button clicks, covering every command. All five tabs passed native geometry assertions at 375x720, 1280x720 and 1920x1080; footer actions remained visible. The added 568x900 render provides a compact preview. Existing loading, empty, field-error, failure-message and disabled-control paths remain connected. No new assets or animation were introduced.
- Purpose Gate PASS: Output removes repeated forms from the other tasks; aligned fields reduce scrolling; gameplay timing and visibility have distinct groups; encoder refresh is beside its dropdown and recovery has its own section. The existing dark palette, Orbit font and original logo are retained. Pink marks the primary render action, checked controls and keyboard focus. The inset filename preview distinguishes generated output from editable fields.
- Liveliness PASS: ENERGY 1 / RHYTHM 2 / MOTION 1 is reflected by a compact tool layout, spacing between tasks, a single primary render action and the existing Orbit identity. No decorative cards, fabricated content or background effects were added.
- Craftsmanship PASS for this change: Unity rendered the actual USS/OneJS controls to PNG; Basic, Game, Advanced, Output and narrow-width layouts were visually inspected. A native NavigationSubmitEvent changed tabs, first visits started at the top and returning restored the previous scroll position. The common ActionButton explicitly dispatches keyboard submit because OneJS ClickEvent handlers alone did not receive it. Actual native dropdown styling and transparent-background input checks passed. Contrast calculations measured secondary text at 7.72:1, preview text at 11.99:1, primary button text at 7.68:1, errors at 10.34:1, input borders at 3.67:1 and focus borders at 6.96:1.

Evidence: `packages/export-layout-0-568.png`, `packages/export-layout-{tab}-{width}.png`, `packages/OneJSExportChecks-6000.3.25f1/verify-export.log` and `packages/ui-refresh-build.log`. These use Korean test fixtures and a recording bridge. Real ADOFAI rendering, OS dialogs, live audio and queue execution were not driven. Full keyboard traversal and 200% text scaling were not certified.

## In-game evidence and limits

The user's supplied ADOFAI log reported `[OneJS] In-game export overlay ready.` before the duplicate-load error. The subsequent duplicate-load path was corrected and covered by the Unity regression. This final build has not been driven through repeated F6 opens or a complete video render in ADOFAI. Linux/macOS asset bundles were built, but their native runtimes were not exercised.
