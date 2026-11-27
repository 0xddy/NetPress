import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";
import { SHARED_SPECIFIERS } from "./shared";

const here = fileURLToPath(new URL(".", import.meta.url));

// @netpress/editor-sdk 的运行时：一个 ES 模块（editor-sdk.js），后台 import map 把说明符指到它；
// 编辑器本体与插件的编辑模块共用这一份。preact 等共享依赖不打包，同样由 import map 解析。
export default defineConfig({
  esbuild: { jsx: "automatic", jsxImportSource: "preact" },
  build: {
    lib: {
      entry: `${here}../editor-sdk/src/index.ts`,
      formats: ["es"],
      fileName: () => "editor-sdk.js",
    },
    outDir: `${here}../../src/NetPress.Admin/wwwroot/editor`,
    // vendor 构建先清空目录，这里不再清
    emptyOutDir: false,
    sourcemap: true,
    minify: "esbuild",
    rollupOptions: {
      external: SHARED_SPECIFIERS.filter((name) => name !== "@netpress/editor-sdk" && name !== "@netpress/editor-sdk/errors"),
    },
  },
});
