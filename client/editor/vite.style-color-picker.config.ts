import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";
import { SHARED_SPECIFIERS } from "./shared";

const here = fileURLToPath(new URL(".", import.meta.url));

// 站点样式弹层只加载取色器，共享 Preact 和编辑器 SDK 由后台 import map 解析。
export default defineConfig({
  esbuild: { jsx: "automatic", jsxImportSource: "preact" },
  build: {
    lib: {
      entry: `${here}src/style-color-picker.ts`,
      formats: ["es"],
      fileName: () => "style-color-picker.js",
      cssFileName: "style-color-picker",
    },
    outDir: `${here}../../src/NetPress.Admin/wwwroot/editor`,
    emptyOutDir: false,
    sourcemap: true,
    minify: "esbuild",
    rollupOptions: {
      external: [...SHARED_SPECIFIERS],
    },
  },
});
