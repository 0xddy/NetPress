import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";
import { SHARED_SPECIFIERS } from "./shared";

const here = fileURLToPath(new URL(".", import.meta.url));

// 编辑器本体：ES 模块，共享依赖（react = preact/compat、prosemirror-*、editor-sdk）不打包，运行期由后台的 import map 解析。
export default defineConfig({
  esbuild: { jsx: "automatic", jsxImportSource: "preact" },
  build: {
    cssMinify: false,
    lib: {
      entry: `${here}src/main.ts`,
      formats: ["es"],
      fileName: () => "editor.js",
      cssFileName: "editor",
    },
    outDir: `${here}../../src/NetPress.Admin/wwwroot/editor`,
    // vendor 构建先清空目录，这里不再清
    emptyOutDir: false,
    sourcemap: true,
    rollupOptions: {
      external: [...SHARED_SPECIFIERS],
    },
  },
});
