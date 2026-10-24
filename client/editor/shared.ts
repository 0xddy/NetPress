/** 后台 import map 提供的说明符（单一来源在 editor-sdk/src/vite.ts，与 src/NetPress.Admin/AdminImportMap.cs 一致）：编辑器本体把它们当外部依赖。 */
export { SHARED_SPECIFIERS } from "../editor-sdk/src/vite";

/** vendor 构建的入口：产物名（相对 wwwroot/editor）→ 源文件。 */
export const VENDOR_ENTRIES: Readonly<Record<string, string>> = {
  "vendor/react": "src/vendor/react.ts",
  "vendor/react-dom": "src/vendor/react-dom.ts",
  "vendor/react-dom-client": "src/vendor/react-dom-client.ts",
  "vendor/jsx-runtime": "src/vendor/jsx-runtime.ts",
  "vendor/preact": "src/vendor/preact.ts",
  "vendor/preact-hooks": "src/vendor/preact-hooks.ts",
  "vendor/prosemirror-model": "src/vendor/prosemirror-model.ts",
  "vendor/prosemirror-state": "src/vendor/prosemirror-state.ts",
  "vendor/prosemirror-view": "src/vendor/prosemirror-view.ts",
  "vendor/prosemirror-transform": "src/vendor/prosemirror-transform.ts",
  "vendor/prosemirror-history": "src/vendor/prosemirror-history.ts",
  "vendor/prosemirror-keymap": "src/vendor/prosemirror-keymap.ts",
  "vendor/prosemirror-commands": "src/vendor/prosemirror-commands.ts",
  "vendor/prosemirror-inputrules": "src/vendor/prosemirror-inputrules.ts",
  "vendor/prosemirror-dropcursor": "src/vendor/prosemirror-dropcursor.ts",
  "vendor/prosemirror-gapcursor": "src/vendor/prosemirror-gapcursor.ts",
};
