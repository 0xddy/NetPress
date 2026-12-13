/**
 * 给插件的 editor 工程用的构建期常量（`import { netpressExternals } from "@netpress/editor-sdk/vite"`）：
 * 后台 import map 提供的说明符——打包编辑模块时全部 external，运行期由后台解析，包里不要带副本。
 * 与 src/NetPress.Admin/AdminImportMap.cs 的 Shared 表一致；后台加了共享依赖这里要跟着加。
 * 这个文件不要从 index.ts 导出（它是 node 里跑的构建配置，不进 editor-sdk.js）。
 */

/** import map 里的说明符。 */
export const SHARED_SPECIFIERS: readonly string[] = [
  "react",
  "react-dom",
  "react-dom/client",
  "react/jsx-runtime",
  "preact",
  "preact/hooks",
  "preact/jsx-runtime",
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
  "@netpress/editor-sdk/errors",
  "@netpress/editor/classic",
];

/** 给 vite / rollup 的 `external`：仅外置宿主 import map 实际提供的说明符，避免运行时无法解析未映射子路径。 */
export function netpressExternals(): (id: string) => boolean {
  const shared = new Set(SHARED_SPECIFIERS);
  return (id) => shared.has(id);
}
