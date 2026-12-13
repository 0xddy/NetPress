import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";
import { SHARED_SPECIFIERS } from "./shared";

const here = fileURLToPath(new URL(".", import.meta.url));

// 经典编辑器（默认的编辑方式，照 WordPress）：@netpress/editor/classic → classic.js（+ classic.css），
// 与编辑器本体同一套外部依赖（import map）；prosemirror-schema-list 不在 import map 里，打进来。
export default defineConfig({
  esbuild: { jsx: "automatic", jsxImportSource: "preact" },
  build: {
    cssMinify: false,
    lib: {
      entry: `${here}src/classic/main.ts`,
      formats: ["es"],
      fileName: () => "classic.js",
      cssFileName: "classic",
    },
    outDir: `${here}../../src/NetPress.Admin/wwwroot/editor`,
    emptyOutDir: false,
    sourcemap: true,
    rollupOptions: {
      external: SHARED_SPECIFIERS.filter((name) => name !== "@netpress/editor/classic"),
    },
  },
});
