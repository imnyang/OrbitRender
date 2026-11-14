import { copyFile, mkdir, readFile, writeFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";
import { Resvg } from "@resvg/resvg-js";
import { build } from "esbuild";
import { importTransformationPlugin } from "onejs-core/scripts/esbuild/index.mjs";

const root = fileURLToPath(new URL("../", import.meta.url));
await mkdir(new URL("../dist-onejs/", import.meta.url), { recursive: true });
const logoSvg = await readFile(
  new URL("../public/logo.svg", import.meta.url),
  "utf8",
);
await writeFile(
  new URL("../dist-onejs/logo.png", import.meta.url),
  new Resvg(logoSvg, { fitTo: { mode: "width", value: 160 } }).render().asPng(),
);
await build({
  absWorkingDir: root,
  entryPoints: ["onejs/index.tsx"],
  outfile: "dist-onejs/app.js",
  bundle: true,
  plugins: [importTransformationPlugin()],
  inject: ["onejs-core/dist/index.js"],
  format: "iife",
  platform: "neutral",
  target: "es2022",
  tsconfig: "tsconfig.onejs.json",
  jsx: "transform",
  jsxFactory: "h",
  alias: { preact: "onejs-preact" },
  external: ["UnityEngine", "UnityEngine/*", "System", "System/*", "puerts"],
  loader: { ".uss": "text" },
  metafile: true,
}).then(async (result) => {
  const browserImports = Object.keys(result.metafile.inputs).filter((path) =>
    /node_modules\/(?:react|react-dom|@base-ui|next|preact)\//.test(
      path.replaceAll("\\", "/"),
    ),
  );
  if (browserImports.length)
    throw new Error(
      `Browser dependencies in OneJS bundle: ${browserImports.join(", ")}`,
    );
});
await mkdir(new URL("../dist-onejs/", import.meta.url), { recursive: true });
await copyFile(
  new URL("../onejs/overlay.uss", import.meta.url),
  new URL("../dist-onejs/overlay.uss", import.meta.url),
);
await copyFile(
  new URL("../onejs/overlay-dark.uss", import.meta.url),
  new URL("../dist-onejs/overlay-dark.uss", import.meta.url),
);
console.log("OneJS bundle: dist-onejs/app.js (styles embedded)");
