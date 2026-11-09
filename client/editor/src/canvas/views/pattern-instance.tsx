import { __, type Block, type BlockTree } from "@netpress/editor-sdk";
import { render } from "preact";
import { redo, undo } from "prosemirror-history";
import type { Node as ProseMirrorNode } from "prosemirror-model";
import { NodeSelection, TextSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { Button } from "../../app/components/Button";
import { TextControl } from "../../app/sidebar/controls/controls";
import { setPatternInstanceContent } from "../../patterns/commands";
import { changedPatternContent, hasPatternContent, overridableAttributes, projectPattern, resetPatternContent } from "../../patterns/overrides";
import { findPattern } from "../../patterns/service";
import type { BlockDefinition } from "../../schema/definitions";
import { docToTree, treeToDoc, type Codec } from "../../serialize/json";
import { findById, newId } from "../../serialize/ids";
import { BlockTools } from "../../toolbar/BlockTools";
import { createStore, useEditorState, type EditorStore } from "../../ui/store";
import { blockTarget, setBlockAttrs } from "../blocks";
import { createCanvas, type Canvas } from "../create";
import { blockEditingMode } from "../editing-mode";
import { PluginBlockView, type PluginViewOptions } from "./plugin";
import type { ViewContext } from "./types";
import "./pattern-instance.css";

/** 引用节点保留服务端预览，选中时才为当前实例挂载受限区块画布。 */
export class PatternInstanceView extends PluginBlockView {
  private readonly host: HTMLElement;
  private readonly tools: HTMLElement;
  private readonly projection: HTMLElement;
  private readonly unsubscribeSource: () => void;
  private source: BlockTree | null = null;
  private canvas: Canvas | null = null;
  private store: EditorStore | null = null;
  private baseline: BlockTree | null = null;
  private active = false;
  private pending = false;
  private hasFields = false;
  private writing = false;
  private generation = 0;

  constructor(
    private current: ProseMirrorNode,
    private readonly owner: EditorView,
    private readonly position: () => number | undefined,
    private readonly hostContext: ViewContext,
    codec: Codec,
    definition: BlockDefinition,
    private readonly definitions: readonly BlockDefinition[],
    options: PluginViewOptions,
  ) {
    super(current, owner, position, hostContext, codec, definition, { ...options, inlinePart: true });
    this.host = this.dom.querySelector<HTMLElement>(".npe-plugin__inline")!;
    this.host.classList.add("npe-pattern-instance");
    this.tools = document.createElement("div");
    this.tools.className = "npe-pattern-instance__tools";
    this.projection = document.createElement("div");
    this.projection.className = "npe-pattern-instance__canvas";
    this.unsubscribeSource = hostContext.patterns!.subscribe((changedId) => {
      if (changedId !== this.current.attrs.ref || (!this.canvas && !this.pending)) return;
      const focused = this.canvas?.view.hasFocus() ?? false;
      this.close();
      if (this.active) void this.open(focused);
    });
    this.dom.addEventListener("click", () => { if (this.active) void this.open(); });
    this.host.addEventListener("keydown", this.onHistoryKey, true);
    this.host.addEventListener("keydown", this.onEscape);
  }

  override update(node: ProseMirrorNode): boolean {
    if (!super.update(node)) return false;
    const previous = this.current;
    this.current = node;
    if (previous.attrs.ref !== node.attrs.ref || previous.attrs.id !== node.attrs.id) {
      const wasOpen = this.canvas !== null;
      this.hasFields = false;
      this.close();
      if (this.active && wasOpen) void this.open();
    } else if (!this.writing && JSON.stringify(previous.attrs.content) !== JSON.stringify(node.attrs.content)) {
      this.sync();
    }
    return true;
  }

  override selectNode(): void {
    super.selectNode();
    this.active = true;
    this.owner.dom.addEventListener("keydown", this.onEnter, true);
  }

  override deselectNode(): void {
    super.deselectNode();
    this.active = false;
    this.owner.dom.removeEventListener("keydown", this.onEnter, true);
    this.close();
  }

  override destroy(): void {
    this.active = false;
    this.unsubscribeSource();
    this.owner.dom.removeEventListener("keydown", this.onEnter, true);
    this.close(false);
    super.destroy();
  }

  private async open(focus = false): Promise<void> {
    if (!this.active || !this.canEdit()) return;
    if (this.canvas) {
      if (focus) this.focusCanvas(this.canvas);
      return;
    }
    const ref = this.current.attrs.ref;
    if (this.pending || typeof ref !== "number" || !Number.isSafeInteger(ref) || ref <= 0) return;
    const generation = ++this.generation;
    this.pending = true;
    try {
      const tree = await this.hostContext.patterns!.read(ref, true);
      if (generation !== this.generation || !this.active || !this.canEdit()) return;
      const byId = new Map<string, Block>();
      const collect = (block: Block): Block => {
        const id = block.id && !byId.has(block.id) ? block.id : newId();
        const current = { ...block, id };
        byId.set(id, current);
        return { ...current, ...(block.children && { children: block.children.map(collect) }) };
      };
      const source = { ...tree, blocks: tree.blocks.map(collect) };
      const fields = new Set([...byId].filter(([, block]) => overridableAttributes(block).length).map(([id]) => id));
      this.hasFields = fields.size > 0;
      if (!fields.size) return;
      this.source = source;
      this.host.append(this.tools, this.projection);
      const canvas = createCanvas(this.projection, {
        definitions: this.definitions,
        tree: projectPattern(source, this.current.attrs.content),
        media: this.hostContext.media,
        plugins: this.hostContext.plugins,
        patterns: this.hostContext.patterns,
        announce: this.hostContext.announce,
        isIsolatedEditor: true,
        patternInstance: {
          fields,
          accepts: (before, after) => this.canEdit() && !!changedPatternContent(source, before, after, this.current.attrs.content),
        },
        onTransaction: (transaction) => this.store?.notify(transaction),
        onChange: (after) => this.commit(after),
      });
      this.canvas = canvas;
      this.baseline = canvas.getTree();
      this.store = createStore(canvas, null, this.hostContext.media);
      this.dom.dataset.patternInstanceOpen = "";
      this.suspendPreview(true);
      this.draw(byId);
      if (focus) this.focusCanvas(canvas);
    } catch {
      if (generation === this.generation) this.close();
    } finally {
      if (generation === this.generation) this.pending = false;
    }
  }

  private canEdit(): boolean {
    const pos = this.position();
    return !this.owner.isDestroyed && this.owner.editable && pos !== undefined && this.current.attrs.lock?.editing !== true &&
      blockEditingMode(this.owner.state, pos) !== "disabled";
  }

  private focusCanvas(canvas: Canvas): void {
    const { state } = canvas.view;
    state.doc.descendants((node, pos) => {
      if (canvas.view.state !== state) return false;
      if (blockEditingMode(state, pos) !== "contentOnly") return;
      const selection = node.isTextblock
        ? TextSelection.create(state.doc, pos + 1)
        : NodeSelection.create(state.doc, pos);
      canvas.view.dispatch(state.tr.setSelection(selection));
      return false;
    });
    canvas.view.focus();
  }

  private draw(byId: ReadonlyMap<string, Block>): void {
    if (!this.store) return;
    render(<InstanceTools store={this.store} byId={byId} container={this.host} announce={this.hostContext.announce}
      readContent={() => this.current.attrs.content} reset={(name) => this.write(resetPatternContent(this.current.attrs.content, name), true)} />,
    this.tools);
  }

  private commit(after: BlockTree): void {
    if (!this.source || !this.baseline) return;
    const next = changedPatternContent(this.source, this.baseline, after, this.current.attrs.content);
    this.baseline = after;
    if (!next) return;
    this.writing = true;
    try { this.write(next); }
    finally { this.writing = false; }
    this.sync();
  }

  private write(content: Readonly<Record<string, unknown>>, separate = false): void {
    const pos = this.position();
    if (pos === undefined || !this.canEdit()) return;
    setPatternInstanceContent(pos, content, separate)(this.owner.state, this.owner.dispatch, this.owner);
  }

  private sync(): void {
    const { canvas, source } = this;
    if (!canvas || !source) return;
    const projected = projectPattern(source, this.current.attrs.content);
    const canonical = docToTree(canvas.codec, treeToDoc(canvas.codec, projected));
    if (JSON.stringify(this.baseline) === JSON.stringify(canonical)) {
      this.store?.notify();
      return;
    }
    const selection = canvas.view.state.selection;
    const target = blockTarget(canvas.view.state);
    const offset = target ? selection.head - target.pos : 0;
    canvas.setTree(projected);
    this.baseline = canvas.getTree();
    const current = target && findById(canvas.view.state.doc, String(target.node.attrs.id));
    if (current) {
      const state = canvas.view.state;
      const next = selection instanceof NodeSelection
        ? NodeSelection.create(state.doc, current.pos)
        : TextSelection.near(state.doc.resolve(current.pos + Math.min(Math.max(offset, 1), current.node.nodeSize - 1)));
      canvas.view.dispatch(state.tr.setSelection(next));
    }
    this.store?.notify();
  }

  private close(resumePreview = true): void {
    ++this.generation;
    this.pending = false;
    render(null, this.tools);
    this.canvas?.destroy();
    this.canvas = this.store = this.source = this.baseline = null;
    this.host.replaceChildren();
    delete this.dom.dataset.patternInstanceOpen;
    if (resumePreview) this.suspendPreview(false);
  }

  private onEnter = (event: KeyboardEvent) => {
    if (event.defaultPrevented || event.target !== this.owner.dom || event.key !== "Enter" || event.isComposing ||
        event.altKey || event.ctrlKey || event.metaKey || event.shiftKey || !this.active || !this.canEdit()) return;
    const pattern = findPattern(this.hostContext.patterns!.loaded(), Number(this.current.attrs.ref));
    const hasFields = (blocks: readonly Block[]): boolean =>
      blocks.some(block => overridableAttributes(block).length > 0 || hasFields(block.children ?? []));
    if (!this.hasFields && pattern && !hasFields(pattern.content.blocks)) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    void this.open(true);
  };

  private onHistoryKey = (event: KeyboardEvent) => {
    if (!(event.ctrlKey || event.metaKey) || event.altKey || event.isComposing ||
        event.target instanceof Element && event.target.closest("input, textarea, select")) return;
    const key = event.key.toLowerCase();
    if (key !== "z" && key !== "y") return;
    event.preventDefault();
    event.stopPropagation();
    const action = event.shiftKey || key === "y" ? redo : undo;
    action(this.owner.state, this.owner.dispatch);
  };

  private onEscape = (event: KeyboardEvent) => {
    if (event.key !== "Escape" || event.defaultPrevented || event.isComposing) return;
    event.preventDefault();
    event.stopPropagation();
    this.close();
    this.owner.focus();
  };
}

function InstanceTools({ store, byId, container, announce, readContent, reset }: {
  store: EditorStore; byId: ReadonlyMap<string, Block>; container: HTMLElement;
  announce: (text: string) => void; readContent: () => unknown; reset: (name: string) => void;
}) {
  const state = useEditorState(store);
  const target = blockTarget(state);
  const source = target && byId.get(String(target.node.attrs.id));
  if (!target || !source?.name) return null;
  const fields = overridableAttributes(source);
  if (!fields.length) return null;
  const { view } = store.canvas;
  const field = (name: string, label: string) => fields.includes(name) && <TextControl
    label={label} value={String(target.node.attrs[name] ?? "")} onChange={(value) =>
      setBlockAttrs({ [name]: value })(view.state, view.dispatch, view)} />;
  return <>
    <BlockTools store={store} container={container} announce={announce} />
    <div class="npe-pattern-instance__actions">
      {source.type === "core/image" && <details>
        <summary>{__("Common.Edit")}</summary>
        {field("alt", __("Common.AlternativeText"))}
        {field("title", __("ImageDialog.Title"))}
      </details>}
      {hasPatternContent(readContent(), source.name) && <Button size="compact" variant="tertiary" onClick={() => {
        reset(source.name!);
        view.focus();
      }}>{__("Common.Reset")}</Button>}
    </div>
  </>;
}
