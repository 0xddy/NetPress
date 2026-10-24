import { fileURLToPath } from "node:url";
import { defineConfig } from "vitest/config";

export default defineConfig({
  // SDK 直接用源码（dist 不进仓库）
  resolve: {
    alias: {
      "@netpress/editor-sdk": fileURLToPath(new URL("../editor-sdk/src/index.ts", import.meta.url)),
    },
  },
  esbuild: { jsx: "automatic", jsxImportSource: "preact" },
  test: {
    include: ["src/**/*.test.ts", "src/**/*.test.tsx"],
    environment: "jsdom",
    setupFiles: ["src/test-setup.ts"],
  },
});
