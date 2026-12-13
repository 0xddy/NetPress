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
export type { Block, BlockAttributes, BlockBinding, BlockTree, BlockVisibility } from "./blocks.js";
export { defineBindingEditor, type BindingEditor, type BindingEditorContext } from "./binding-editor.js";
export { newBlockId } from "./blocks.js";
export { SOCIAL_LINK_SERVICES, type SocialLinkService } from "./ui/social-icons.g.js";
export type {
  AttributeSchemaInfo,
  BlockDefinitionInfo,
  BlockEditContext,
  BlockEditProps,
  BlockEditorDefinition,
} from "./editor.js";
export { ApiError, apiFetch, controlId, pluginApi, isAbortError, readApiError } from "./helpers.js";
export type { ApiErrorDetails, FieldErrors } from "./errors.js";
export { defineBlockEditor, isBlockEditor } from "./editor.js";
export type {
  PreviewClient,
  PreviewClientOptions,
  PreviewContext,
  PreviewDependency,
  PreviewResult,
  PreviewTemplatePart,
  ServerPreviewProps,
  ServerPreviewState,
} from "./preview.js";
export {
  PREVIEW_DEBOUNCE,
  ServerPreview,
  createPreviewClient,
  nullPreviewClient,
  previewKey,
  useServerPreview,
} from "./preview.js";
export type { InspectorPanelProps } from "./panel.js";
export { InspectorPanel } from "./panel.js";
export type { MediaArtwork, MediaChoice, MediaDisplay, MediaPicker, MediaVariant, PickOptions } from "./host.js";
export { mediaPicker } from "./host.js";
export type {
  ClassicEditorHandle,
  ClassicShortcodeActionReason,
  ClassicShortcodeActionResult,
  ClassicShortcodeApi,
  ClassicShortcodeAtomView,
  ClassicShortcodeContainerHeaderView,
  ClassicShortcodeKind,
  ClassicShortcodeRenderContext,
  ClassicShortcodeViewSpec,
} from "./classic.js";
export * from "./controls/index.js";
export { Icon, WpIcon, hasWpIcon, iconPath, iconSvg } from "./ui/icon.js";
export type { Localizer, PluralTranslation, TranslationDomain, Translations } from "./i18n.js";
export {
  __,
  _n,
  _nx,
  _x,
  createLocalizer,
  currentLocale,
  setTranslations,
  sprintf,
} from "./i18n.js";
