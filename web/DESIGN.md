# Export overlay

Direction selected by the user on 2026-11-13: a left settings panel that leaves the game visible, retaining the existing web/shadcn appearance.

The screen is a render configuration tool for ADOFAI editors. The user checks video, sound, and output before exporting the current chart or selection. The game remains the visual focus outside the panel.

ENERGY 1 / RHYTHM 2 / MOTION 1. Orbit typography carries the product identity. The user requested the in-game dark stylesheet on 2026-11-13: near-black surfaces and a restrained pink Export/focus accent follow the existing browser dark palette. No decorative assets or animation.

The panel is 540px wide, capped at 95% of the viewport, following the user's request to add 100px and simplify the UI. A compact fixed header, five task tabs, and two export actions surround one scrollable settings area. The tab order is Basic, Game, Output, Advanced, Queue. Output fields occur only in Output, removing repeated filename, folder, and defaults forms from every task. Each tab remembers its scroll position. Validation opens the tab containing the invalid field.

Related dimensions and FPS share rows with labels above their inputs. Single fields align labels on the left to shorten scanning and scrolling; long paths and filename templates keep full-width inputs. Gameplay timing and visibility are separate groups. Encoder refresh sits beside the encoder; recovery has its own section. Preset saving opens from the preset heading and occupies no separate row until requested. The footer summarizes actual dimensions, video FPS, codec, and container before the two render actions; a disabled selection action explains its requirement in a tooltip. Section spacing and aligned controls establish the hierarchy instead of cards. The filename preview uses a quiet inset surface so literal output can be distinguished from editable configuration.

In-game input surfaces are dark grey, labels light, borders visible, with 5px corners matching the browser components. Toggle checkboxes and sliders retain their native shapes rather than inheriting text-input styling. Native UI Toolkit controls provide keyboard behavior; focus uses a pink border. Long labels wrap. Only the panel receives pointer input. The separate dark USS also covers native popup menus. Browser preview styling remains independent.

The user also requested interactive game background on 2026-11-13. Pointer input passes through the transparent area. A background click releases text focus and allows editor selection. The settings panel, text editing, and captured panel drags retain local input; render operations and modal notices still block game input.

The existing `public/logo.svg` orbit/star mark is restored next to the header text at the user's request. Its original geometry, gradient, and transparency are preserved through build-time rasterization; it is not a new illustration or icon choice.
