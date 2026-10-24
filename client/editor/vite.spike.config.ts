import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";

const here = fileURLToPath(new URL(".", import.meta.url));

// 第 1 周的技术验证页：自包含的静态页，产物在 artifacts/editor-spike，由 E2E 项目的基准测试起一个静态服务器打开。
export default defineConfig({
  root: `${here}spike`,
  base: "./",
  esbuild: { jsx: "automatic", jsxImportSource: "preact" },
  build: {
    outDir: `${here}../../artifacts/editor-spike`,
    emptyOutDir: true,
    sourcemap: true,
  },
});
