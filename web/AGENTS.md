# Web and OneJS overlay

- Use Preact. Do not reintroduce Next.js or a browser-based level viewer.
- Keep browser preview components in `src/`; their React imports resolve through Vite's Preact compatibility aliases. Preserve the existing shadcn library.
- Keep the native OneJS entry in `onejs/`. Import Preact via `preact` / `preact/hooks`; the native tsconfig and esbuild resolve these to `onejs-preact`.
- Do not import shadcn, Base UI, React DOM, browser APIs, or browser CSS into the OneJS entry. Use UI Toolkit intrinsic controls and USS.
- Share defaults and validation through `src/settings.ts`.
- Keep the game area transparent and non-pickable. Only actual controls should intercept pointer input.
- Validate with `bun run build`, which type-checks and builds both targets. Keep native bundle imports free of browser renderer packages.
- Do not describe the overlay as integrated with ADOFAI until its C# runtime loader and settings bridge have been implemented and tested in game.
