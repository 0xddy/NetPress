/**
 * 经典编辑器短代码可视化扩展与句柄公共契约（供 `@netpress/editor/classic` 与 `window.npui.classic` 共用）。
 */

/** 短代码视图类型：原子卡片或框内直编容器。 */
export type ClassicShortcodeKind = "atom" | "container";

/** 结构插入/包裹命令的失败原因。 */
export type ClassicShortcodeActionReason =
  | "nested"
  | "inactive"
  | "readonly"
  | "unsupported-selection";

/** 结构插入/包裹命令返回结果。 */
export type ClassicShortcodeActionResult =
  | { readonly ok: true }
  | { readonly ok: false; readonly reason: ClassicShortcodeActionReason };

/** 经典编辑器对外暴露的操作句柄。 */
export interface ClassicEditorHandle {
  /** 编辑器外壳元素（`.npc-wrap`）。 */
  readonly element: HTMLElement;
  /** 当前编辑模式（可视化或代码）。 */
  getMode(): "tmce" | "html";
  /** 当前句柄是否仍挂载且处于可编辑状态。 */
  isActive(): boolean;
  /** 聚焦当前模式的编辑区域。 */
  focus(): void;
  /** 读取当前选区的纯文本内容。 */
  getSelectionText(): string;
  /** 在当前光标/选区处插入 HTML 片段（替代外部模拟粘贴）。 */
  insertHtml(html: string): boolean;
  /** 插入原子短代码卡片（可视化态插节点，代码态插源码）。 */
  insertShortcodeAtom(
    tag: string,
    attrs?: Readonly<Record<string, string>>,
    raw?: string,
  ): boolean;
  /** 插入或原地包裹为容器短代码（可视化态保留选区富文本，代码态包裹选区或插入）。 */
  insertOrWrapShortcodeContainer(
    tag: string,
    attrs?: Readonly<Record<string, string>>,
    fallbackText?: string,
  ): ClassicShortcodeActionResult;
}

/** 传给插件短代码渲染器的上下文。 */
export interface ClassicShortcodeRenderContext {
  readonly tag: string;
  readonly kind: ClassicShortcodeKind;
  readonly attrs: Readonly<Record<string, string>>;
  readonly args: readonly string[];
  readonly raw?: string | undefined;
  readonly openRaw?: string | undefined;
  readonly editor: ClassicEditorHandle;
  readonly readonly: boolean;
  /** 局部补丁或替换属性；传 `null`/`undefined` 表示删除该键。 */
  updateAttrs(nextAttrs: Readonly<Record<string, string | null | undefined>>): boolean;
  /** 解除容器包装并保留内部正文块。 */
  unwrap(): boolean;
  /** 删除当前短代码节点。 */
  remove(): boolean;
  /** 选中当前短代码节点。 */
  selectNode(): boolean;
  /** 将光标聚焦到容器正文内部（原子卡片退化为选中节点）。 */
  focusContent(): boolean;
}

/** 原子短代码视图实例。 */
export interface ClassicShortcodeAtomView {
  dom: HTMLElement;
  update?: ((next: ClassicShortcodeRenderContext) => boolean) | undefined;
  destroy?: (() => void) | undefined;
}

/** 容器短代码顶栏视图实例。 */
export interface ClassicShortcodeContainerHeaderView {
  dom: HTMLElement;
  className?: string | undefined;
  update?: ((next: ClassicShortcodeRenderContext) => boolean) | undefined;
  destroy?: (() => void) | undefined;
}

/** 插件注册的短代码可视化渲染规格。 */
export interface ClassicShortcodeViewSpec {
  tag: string;
  kind: ClassicShortcodeKind;
  renderAtom?: ((ctx: ClassicShortcodeRenderContext) => ClassicShortcodeAtomView) | undefined;
  renderContainerHeader?:
    | ((ctx: ClassicShortcodeRenderContext) => ClassicShortcodeContainerHeaderView)
    | undefined;
}

/** 挂在 `@netpress/editor/classic` 与 `window.npui.classic` 上的公共门面。 */
export interface ClassicShortcodeApi {
  registerClassicShortcodeView(spec: ClassicShortcodeViewSpec): () => void;
  getClassicEditor(target?: Element | null): ClassicEditorHandle | null;
  onClassicEditorReady(
    target: Element | string | null | undefined,
    cb: (editor: ClassicEditorHandle) => void,
  ): () => void;
}
