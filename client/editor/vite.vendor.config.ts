import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";
import { VENDOR_ENTRIES } from "./shared";

const here = fileURLToPath(new URL(".", import.meta.url));

// 共享依赖：每个说明符一个文件（相互之间的公共部分成为带哈希的 chunk），后台 import map 指向这些文件。
export default defineConfig({
  build: {
    lib: {
      entry: Object.fromEntries(
        Object.entries(VENDOR_ENTRIES).map(([name, file]) => [name, here + file]),
      ),
      formats: ["es"],
      fileName: (_format, name) => `${name}.js`,
    },
    outDir: `${here}../../src/NetPress.Admin/wwwroot/editor`,
    emptyOutDir: true,
    sourcemap: true,
    minify: "esbuild",
    rollupOptions: {
      output: { chunkFileNames: "vendor/chunk-[name]-[hash].js" },
    },
  },
});
