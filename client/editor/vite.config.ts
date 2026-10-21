import { fileURLToPath } from "node:url";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

const here = fileURLToPath(new URL(".", import.meta.url));

// 产物是 ES 模块，由宿主通过 import map 加载；React 等共享依赖由宿主提供，不重复打包。
export default defineConfig({
  plugins: [react()],
  build: {
    lib: {
      entry: `${here}src/main.tsx`,
      formats: ["es"],
      fileName: () => "editor.js",
      cssFileName: "editor",
    },
    outDir: `${here}../../src/NetPress.Admin/wwwroot/editor`,
    emptyOutDir: true,
    sourcemap: true,
    rollupOptions: {
      external: ["react", "react-dom", "react-dom/client", "react/jsx-runtime"],
    },
  },
});
