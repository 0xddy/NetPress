import { defineConfig } from "vite";

/**
 * 后台 import map 提供的说明符（与 NetPress.Admin 的 AdminImportMap 一致）：这些一律当外部依赖，
 * 别打包进来——后台与插件必须用同一份 preact / ProseMirror / editor-sdk，各打一份会出两套实例。
 */
const SHARED = [
  "react",
  "react-dom",
  "react-dom/client",
  "react/jsx-runtime",
  "preact",
  "preact/hooks",
  "prosemirror-model",
  "prosemirror-state",
  "prosemirror-view",
  "prosemirror-transform",
  "prosemirror-history",
  "prosemirror-keymap",
  "prosemirror-commands",
  "prosemirror-inputrules",
  "prosemirror-dropcursor",
  "prosemirror-gapcursor",
  "@netpress/editor-sdk",
];

/** 产物开头的出处：生成的文件要提交进仓库，得让人一眼看出别手改。 */
const BANNER =
  "// 由 editor/src/callout.tsx 生成，别手改：cd editor && pnpm install && pnpm build。\n" +
  "// 产物提交进仓库，所以装这个插件的站点不需要 node。依赖由后台的 import map 提供，这里只写说明符。\n";

/**
 * 编辑模块的构建：一个 ES 模块，直接输出到插件的 wwwroot，由插件项目的 Content 项复制与进包。
 * `pnpm build` → ../wwwroot/admin/callout.js。
 * JSX 走 react/jsx-runtime（import map 里的那一个，实为 preact/compat），所以产物里一个依赖都不打包。
 * 不压缩、不出 sourcemap：产物要提交进仓库，保持能读。
 */
export default defineConfig({
  plugins: [
    {
      name: "banner",
      generateBundle(_options, bundle) {
        for (const chunk of Object.values(bundle)) {
          if (chunk.type === "chunk") chunk.code = BANNER + chunk.code;
        }
      },
    },
  ],
  esbuild: { jsx: "automatic", jsxImportSource: "react" },
  build: {
    lib: {
      entry: "src/callout.tsx",
      formats: ["es"],
      fileName: () => "callout.js",
    },
    // 直接写进插件的 wwwroot；这个目录里还有手写的 callout.css，所以不清空
    outDir: "../wwwroot/admin",
    emptyOutDir: false,
    sourcemap: false,
    minify: false,
    rollupOptions: { external: SHARED },
  },
});
