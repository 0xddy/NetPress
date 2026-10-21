import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";

const here = fileURLToPath(new URL(".", import.meta.url));

export default defineConfig({
  build: {
    lib: {
      entry: `${here}src/index.ts`,
      formats: ["es"],
      fileName: () => "admin.js",
      cssFileName: "admin",
    },
    outDir: `${here}../../src/NetPress.Admin/wwwroot/admin`,
    emptyOutDir: true,
    sourcemap: true,
  },
});
