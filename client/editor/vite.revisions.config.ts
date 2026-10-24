import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";
import { SHARED_SPECIFIERS } from "./shared";

const here = fileURLToPath(new URL(".", import.meta.url));

// 修订对比页（P06 / E8）的 JS 应用页模块：@netpress/editor/revisions → revisions.js（+ revisions.css），
// 与编辑器本体同一套外部依赖（import map），自己只带对比界面。
export default defineConfig({
  esbuild: { jsx: "automatic", jsxImportSource: "preact" },
  build: {
    cssMinify: false,
    lib: {
      entry: `${here}src/revisions/main.ts`,
      formats: ["es"],
      fileName: () => "revisions.js",
      cssFileName: "revisions",
    },
    outDir: `${here}../../src/NetPress.Admin/wwwroot/editor`,
    emptyOutDir: false,
    sourcemap: true,
    rollupOptions: {
      external: [...SHARED_SPECIFIERS],
    },
  },
});
