import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";

const here = fileURLToPath(new URL(".", import.meta.url));

export default defineConfig({
  build: {
    cssMinify: false,
    lib: {
      entry: `${here}src/index.ts`,
      formats: ["es"],
      fileName: () => "npui.js",
      cssFileName: "npui",
    },
    outDir: `${here}../../src/NetPress.UI/wwwroot`,
    emptyOutDir: true,
    sourcemap: true,
  },
});
