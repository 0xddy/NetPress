/**
 * 插件区块的节点视图（38 决定 7、E1「活动卡片 · 插件」）：
 * - 定义带 editor 模块：动态 import 后把模块的 edit() 画进来（Preact），模块自己的界面可交互；
 * - 没有模块：POST /blocks/render 的单块预览（防抖、缓存、可取消），点一下选中整块；
 * - 没有宿主（验证页、测试）：静态占位（区块名）。
 * 外层 `.npe-plugin[data-block][data-state]`，左上角一个「名字 · 插件」的小标（核心区块没有）。
 * 同步样板的引用块（core/pattern-ref）也用这个视图：小标换成「同步样板 · 名字」（见 pattern.ts）。
 */
import { sprintf, __ } from "@netpress/editor-sdk";
import type { BlockEditorDefinition } from "@netpress/editor-sdk";
import { h, render } from "preact";
import type { Node as ProseMirrorNode } from "prosemirror-model";
import type { EditorView, NodeView } from "prosemirror-view";
import { isPluginBlock } from "../../inserter/catalog";
import { blockEditProps } from "../../plugins/props";
import { ModuleSlot } from "../../plugins/ModuleSlot";
import { forgetModuleFailure, moduleFailed } from "../../plugins/module-errors";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { flexItemStyle, readGridSpan } from "../../schema/layout";
import { LAYOUT_PREVIEW_CLASS, isPreviewLayoutProperty } from "../../schema/layout-preview";
import { spacingAttrs } from "../../schema/spacing";
import { viewportStyleClass } from "../../schema/viewport-css";
import type { Codec } from "../../serialize/json";
import { el, inChrome } from "./chrome";
import type { ViewContext } from "./types";
import { NodeSelection } from "prosemirror-state";

type PluginState = "module" | "loading" | "preview" | "static";

/** 视图的可选项（同步样板的引用块用）。 */
export interface PluginViewOptions {
  /** 初次预览的原生只读占位；返回值只用于显示。 */
  readonly initialHtml?: ((node: ProseMirrorNode) => string) | undefined;
  /** 左上角小标的文字；不给就按插件区块的「名字 · 插件」（核心区块不画）。 */
  readonly tag?: ((node: ProseMirrorNode) => string) | undefined;
  /** 小标的文字会变（样板列表取回来了）：订阅，变了重画；返回退订函数。 */
  readonly subscribe?: ((listener: () => void) => () => void) | undefined;
  /** 预览是空的时候的提示。 */
  readonly emptyText?: string | undefined;
  readonly inlinePart?: boolean | undefined;
}

/** 插件区块视图。 */
export class PluginBlockView implements NodeView {
  readonly dom: HTMLElement;
  private readonly body: HTMLElement;
  private readonly inline: HTMLElement | null;
  private readonly tag: HTMLElement | null = null;
  private node: ProseMirrorNode;
  private selected = false;
  private module: BlockEditorDefinition | null | undefined;
  private readonly unsubscribe: () => void;
  private readonly unsubscribeTag: () => void;
  private destroyed = false;
  private previewSuspended = false;

  constructor(
    node: ProseMirrorNode,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly codec: Codec,
    private readonly definition: BlockDefinition,
    private readonly options: PluginViewOptions = {},
  ) {
    this.node = node;
    this.dom = el("div", "npe-plugin");
    this.dom.dataset.block = definition.name;
    if (options.tag || isPluginBlock(definition)) {
      this.tag = el("span", "npe-plugin__tag", this.tagText());
      this.tag.setAttribute("contenteditable", "false");
      this.dom.appendChild(this.tag);
    }
    this.unsubscribeTag = options.subscribe?.(() => this.renderTag()) ?? (() => {});
    this.body = el("div", "npe-plugin__body");
    this.body.setAttribute("contenteditable", "false");
    this.dom.appendChild(this.body);
    this.inline = options.inlinePart ? el("div", "npe-plugin__inline") : null;
    if (this.inline) {
      this.dom.tabIndex = -1;
      this.inline.contentEditable = "false";
      this.dom.appendChild(this.inline);
    }
    // 预览、只读模块与崩溃提示可以选中整块；可交互模块的界面自己处理输入。
    this.body.addEventListener("mousedown", (event) => {
      if (event.button !== 0 || this.moduleOwnsInput()) return;
      const target = event.target;
      if (target instanceof Element && target.closest("button, input, a, textarea, select")) return;
      const pos = this.getPos();
      if (pos === undefined) return;
      event.preventDefault();
      this.view.dispatch(
        this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)),
      );
      this.view.focus();
    });

    const plugins = context.plugins;
    this.module = plugins?.modules.get(definition.name);
    if (plugins && this.module === undefined && definition.editor) {
      this.unsubscribe = plugins.modules.subscribe((name) => {
        if (name === definition.name) this.refresh();
      });
      void plugins.modules.load(definition);
    } else {
      this.unsubscribe = () => {};
    }
    this.render();
  }

  update(node: ProseMirrorNode): boolean {
    if (node.type !== this.node.type) return false;
    if (node.attrs.id !== this.node.attrs.id && this.context.plugins)
      forgetModuleFailure(this.context.plugins, String(this.node.attrs.id));
    this.node = node;
    this.renderTag();
    this.render();
    return true;
  }

  selectNode(): void {
    this.selected = true;
    this.dom.classList.add("ProseMirror-selectednode");
    this.render();
  }

  deselectNode(): void {
    this.selected = false;
    this.dom.classList.remove("ProseMirror-selectednode");
    this.render();
  }

  stopEvent(event: Event): boolean {
    if (event.target instanceof Node && this.inline?.contains(event.target)) return true;
    // 模块的界面自己处理一切（除了拖动把手）；预览里只有「重试」这类按钮是自己的
    if (this.moduleOwnsInput()) return !event.type.startsWith("drag") && inChrome(event, this.body);
    return (
      event.target instanceof Element &&
      event.target.closest("button, input, a, textarea, select") !== null
    );
  }

  ignoreMutation(): boolean {
    return true;
  }

  private moduleOwnsInput(): boolean {
    const { plugins } = this.context;
    return !!(
      plugins &&
      this.module?.edit &&
      this.module.canvasInteractive !== false &&
      !moduleFailed(plugins, String(this.node.attrs.id), this.module)
    );
  }

  destroy(): void {
    this.destroyed = true;
    this.unsubscribe();
    this.unsubscribeTag();
    render(null, this.body);
    if (this.context.plugins) forgetModuleFailure(this.context.plugins, String(this.node.attrs.id));
  }

  /** 由已挂载的内联编辑视图接管时，暂停隐藏的服务端预览。 */
  protected suspendPreview(suspended: boolean): void {
    if (this.previewSuspended === suspended) return;
    this.previewSuspended = suspended;
    if (suspended) render(null, this.body);
    else this.render();
  }

  private tagText(): string {
    return this.options.tag
      ? this.options.tag(this.node)
      : sprintf(__("Plugin.Plugin"), this.definition.title);
  }

  private renderTag(): void {
    if (this.destroyed || !this.tag) return;
    const text = this.tagText();
    if (this.tag.textContent !== text) this.tag.textContent = text;
  }

  private refresh(): void {
    if (this.destroyed) return;
    this.module = this.context.plugins?.modules.get(this.definition.name);
    this.render();
  }

  private state(): PluginState {
    const plugins = this.context.plugins;
    if (!plugins) return "static";
    if (this.module?.edit) return "module";
    if (
      this.module === undefined &&
      this.definition.editor &&
      !plugins.modules.settled(this.definition.name)
    )
      return "loading";
    return "preview";
  }

  private render(): void {
    if (this.previewSuspended) return;
    const state = this.state();
    this.dom.dataset.state = state;
    const layoutClass = LAYOUT_PREVIEW_CLASS[this.definition.name];
    if (layoutClass) {
      const attrs = this.node.attrs;
      const customCss = this.definition.attributes.customCss && attrs.customCss;
      // 自定义选择器的间距仍由原渲染元素承载。
      const customMargin = typeof customCss === "string" && /(?:^|[;{])\s*margin(?:-[a-z-]+)?\s*:/i.test(customCss);
      const plainPreview = !customMargin && (state === "preview" || state === "static");
      this.dom.classList.toggle(layoutClass, plainPreview);
      if (this.definition.name === "core/avatar") {
        const classes = typeof attrs.className === "string" ? attrs.className.split(/\s+/) : [];
        for (const align of ["left", "center", "right"])
          this.dom.classList.toggle(`align${align}`, plainPreview &&
            (attrs.align === align || classes.includes(`align${align}`)));
      }
      this.dom.style.cssText = plainPreview
        ? [spacingAttrs(this.definition, attrs, true).style?.split(";")
            .filter(entry => isPreviewLayoutProperty(entry.split(":")[0]!)).join(";"),
          flexItemStyle(attrs.flexItem)].filter(Boolean).join(";")
        : "";
      const previousGrid = this.dom.dataset.npePreviewGrid;
      if (previousGrid) this.dom.classList.remove(previousGrid);
      const grid = plainPreview && readGridSpan(attrs.gridSpan, attrs.gridPosition);
      if (grid) {
        this.dom.classList.add(grid.className);
        this.dom.dataset.npePreviewGrid = grid.className;
      } else delete this.dom.dataset.npePreviewGrid;
      if (plainPreview) this.dom.dataset.npeLayoutPreview = viewportStyleClass(this.definition, attrs) ?? "";
      else delete this.dom.dataset.npeLayoutPreview;
    }
    const plugins = this.context.plugins;
    if (state === "static" || !plugins) {
      const initialHtml = this.options.initialHtml?.(this.node);
      render(
        initialHtml
          ? h("div", {
              class: "npe-plugin__static",
              dangerouslySetInnerHTML: { __html: initialHtml },
            })
          : h("div", { class: "npe-plugin__static" }, this.definition.title),
        this.body,
      );
      return;
    }
    if (state === "loading") {
      render(
        h(
          "div",
          { class: "npe-preview npe-preview--loading", role: "status" },
          __("Plugin.LoadingTheEditorModule"),
        ),
        this.body,
      );
      return;
    }
    const props = blockEditProps({
      codec: this.codec,
      view: this.view,
      plugins,
      definition: this.definition,
      node: this.node,
      pos: this.getPos,
      selected: this.selected,
      emptyText: this.options.emptyText,
      initialHtml: this.options.initialHtml?.(this.node),
    });
    const module = this.module;
    render(
      module?.edit
        ? h(
            "div",
            { class: "npe-plugin__edit" },
            h(ModuleSlot, { support: plugins, module, slot: "edit", editProps: props }),
          )
        : props.preview(),
      this.body,
    );
  }
}

/** 要不要用插件视图：插件的原子区块，或任何带编辑模块的原子区块。 */
export function usesPluginView(definition: BlockDefinition): boolean {
  if (definition.content.kind !== "none") return false;
  // 本地镜像之外的核心原子区块（文章标题、日期这类按上下文出数据的）也用服务端预览
  return isPluginBlock(definition) || Boolean(definition.editor) || !MIRRORED.has(definition.name);
}

/** 本地镜像里的核心区块（有自己的画布形状）。 */
const MIRRORED: ReadonlySet<string> = new Set(CORE_BLOCKS.map((definition) => definition.name));

/** 工厂（给 nodeViews 表）。 */
export function pluginView(
  context: ViewContext,
  codec: Codec,
  definition: BlockDefinition,
  options?: PluginViewOptions,
) {
  return (node: ProseMirrorNode, view: EditorView, getPos: () => number | undefined) =>
    new PluginBlockView(node, view, getPos, context, codec, definition, options);
}
