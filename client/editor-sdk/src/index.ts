/**
 * `@netpress/editor-sdk`：插件写区块编辑模块用的 API（38 §五「编辑器 SDK」）。
 * - 存储格式的类型（Block / BlockTree）与 newBlockId；
 * - defineBlockEditor 与编辑模块的 props；
 * - 服务端预览（createPreviewClient / useServerPreview / ServerPreview）；
 * - 检查器面板 InspectorPanel 与控件库（Text / Number / Toggle / Select / Color / Media / Ref / Json / RichText）；
 * - 规范图标 Icon。
 * 运行期这是后台 import map 里的一个共享模块（/_content/NetPress.Admin/editor/editor-sdk.js），编辑器本体与插件模块
 * 拿到的是同一份；React（实为 preact/compat）、preact 等也由 import map 提供，插件包里不要再打包副本。
 */
export type { Block, BlockAttributes, BlockBinding, BlockTree, BlockVisibility } from "./blocks";
export { newBlockId } from "./blocks";
export type {
  AttributeSchemaInfo,
  BlockDefinitionInfo,
  BlockEditContext,
  BlockEditProps,
  BlockEditorDefinition,
} from "./editor";
export { ApiError, apiFetch, controlId, pluginApi } from "./helpers";
export { defineBlockEditor, isBlockEditor } from "./editor";
export type {
  PreviewClient,
  PreviewClientOptions,
  PreviewContext,
  PreviewResult,
  ServerPreviewProps,
  ServerPreviewState,
} from "./preview";
export {
  PREVIEW_DEBOUNCE,
  ServerPreview,
  createPreviewClient,
  nullPreviewClient,
  previewKey,
  useServerPreview,
} from "./preview";
export type { InspectorPanelProps } from "./panel";
export { InspectorPanel } from "./panel";
export type { MediaChoice, MediaDisplay, MediaPicker, MediaVariant, PickOptions } from "./host";
export { mediaPicker } from "./host";
export * from "./controls";
export { Icon, WpIcon, hasWpIcon, iconPath, iconSvg } from "./ui/icon";
export type { Localizer, PluralTranslation, TranslationDomain, Translations } from "./i18n";
export { __, _n, _nx, _x, createLocalizer, currentLocale, setTranslations, sprintf } from "./i18n";
