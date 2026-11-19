/** 独立公式的源码与安全 MathML 一起进入文档历史，弹层本身不持久化。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { render } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import { Popover } from "../../app/components/Popover";
import { bindingsOf } from "../../bindings/service";
import type { BlockDefinition } from "../../schema/definitions";
import { normalizeBlockMath } from "../../schema/inline-math";
import { wrapperAttrs } from "../../schema/supports";
import { selectOnMouseDown } from "./chrome";
import type { ViewContext } from "./types";
import "./math.css";

export async function renderBlockMath(latex: string) {
  if (!latex) return { latex: "", mathML: "" };
  if (latex.length > 4096) throw new Error(__("InlineMath.Invalid"));
  const { default: temml } = await import("temml");
  const template = document.createElement("template");
  template.innerHTML = temml.renderToString(latex, {
    displayMode: true, annotate: true, trust: false, throwOnError: true,
  });
  const math = template.content.querySelector("math");
  const attrs = math && normalizeBlockMath(latex, math.innerHTML);
  if (!attrs) throw new Error(__("InlineMath.Invalid"));
  return attrs;
}

export class MathView implements NodeView {
  readonly dom = document.createElement("div");
  private readonly preview = document.createElement("div");
  private readonly host = document.createElement("div");
  private generation = 0;
  private destroyed = false;
  private dismissed = false;
  private source = "";
  private error = "";
  private observedDoc;
  private observedSelection;
  constructor(private node: Node, private readonly view: EditorView,
    private readonly getPos: () => number | undefined, private readonly definition: BlockDefinition,
    private readonly context: ViewContext) {
    this.observedDoc = view.state.doc;
    this.observedSelection = view.state.selection;
    this.dom.contentEditable = "false";
    this.dom.dataset.block = definition.name;
    this.dom.append(this.preview);
    selectOnMouseDown(this.dom, view, getPos);
    this.dom.addEventListener("mousedown", () => { this.dismissed = false; this.paintPopover(); });
    view.dom.addEventListener("npe:layout", this.refresh);
    this.paint();
    // 打开旧公式补齐非持久投影，随下一次作者保存带出，不制造 dirty 或额外撤销步骤。
    if (this.source && !node.attrs.mathML) void this.convert(this.source, false);
  }
  private live() {
    if (this.destroyed || this.view.isDestroyed) return null;
    const pos = this.getPos();
    const node = pos === undefined ? null : this.view.state.doc.nodeAt(pos);
    return node?.type === this.node.type && node.attrs.id === this.node.attrs.id ? { pos: pos!, node } : null;
  }
  private selected() {
    const live = this.live(), selection = this.view.state.selection;
    return !!live && selection instanceof NodeSelection && selection.from === live.pos;
  }
  private editable() {
    return this.view.editable && !bindingsOf(this.node).latex && !bindingsOf(this.node).mathML && this.node.attrs.lock?.editing !== true;
  }
  private readonly refresh = () => {
    if (this.observedDoc !== this.view.state.doc || !this.observedSelection.eq(this.view.state.selection) || !this.editable()) {
      ++this.generation;
      this.source = String(this.node.attrs.latex ?? "");
      this.observedDoc = this.view.state.doc;
      this.observedSelection = this.view.state.selection;
    }
    if (!this.selected()) this.dismissed = false;
    this.paintPopover();
  };
  private async convert(latex: string, persist: boolean) {
    const generation = ++this.generation, state = this.view.state;
    let mathML = "", error = "";
    try { mathML = (await renderBlockMath(latex)).mathML; }
    catch (failure) { error = failure instanceof Error ? failure.message : String(failure); }
    if (!persist) {
      const live = this.live();
      // 其他旧公式的初次投影会更新文档；仍是同一源码且尚无投影时，不能互相作废。
      if (!live || live.node.attrs.latex !== latex || live.node.attrs.mathML) return;
      this.error = error;
      if (!error && this.editable()) {
        this.view.dispatch(this.view.state.tr.setNodeAttribute(live.pos, "mathML", mathML)
          .setMeta("mathInitialProjection", true).setMeta("addToHistory", false));
      } else this.paintPreview(mathML);
      this.paintPopover();
      return;
    }
    // 每次布局通知永久作废离开过原文档、选区或权限的请求。
    if (generation !== this.generation || !this.live() || this.live()!.node.attrs.latex !== latex || this.view.state.doc !== state.doc || !this.view.state.selection.eq(state.selection) || !this.editable() || (persist && !this.selected())) return;
    this.error = error;
    if (persist) {
      const live = this.live()!;
      // 源码输入已建立历史；异步投影只补同一公式，不能再增加一次撤销。
      if (live.node.attrs.mathML !== mathML)
        this.view.dispatch(this.view.state.tr.setNodeAttribute(live.pos, "mathML", mathML).setMeta("addToHistory", false));
      this.error = error;
      if (error) this.context.announce(sprintf(__("MathBlock.ParseError"), error));
    }
    this.paintPopover();
  }
  private write(latex: string) {
    const live = this.live();
    if (!live || !this.selected() || !this.editable()) return;
    this.error = "";
    // 即使模块尚未加载、随后立刻离开弹层，也必须先保存作者输入并清掉旧预览。
    const tr = closeHistory(this.view.state.tr).setNodeMarkup(live.pos, undefined, { ...live.node.attrs, latex, mathML: "" });
    this.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, live.pos)));
    this.view.dispatch(closeHistory(this.view.state.tr));
    if (this.live()?.node.attrs.latex === latex) void this.convert(latex, true);
  }
  private paintPreview(mathML: unknown) {
    const safe = normalizeBlockMath(this.source, mathML);
    this.preview.replaceChildren();
    if (!this.source || !safe?.mathML) { this.preview.textContent = "\u200b"; return; }
    const math = document.createElementNS("http://www.w3.org/1998/Math/MathML", "math");
    math.setAttribute("display", "block");
    math.innerHTML = safe.mathML;
    this.preview.append(math);
  }
  private paint() {
    this.source = String(this.node.attrs.latex ?? "");
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    this.dom.className = `np-block-math wp-block-math npe-math ${attrs.class ?? ""}`;
    this.dom.classList.toggle("ProseMirror-selectednode", this.selected());
    this.dom.id = attrs.id ?? "";
    this.dom.style.cssText = attrs.style ?? "";
    this.paintPreview(this.node.attrs.mathML);
    this.paintPopover();
  }
  private paintPopover() {
    render(this.selected() && !this.dismissed ? <Popover anchor={this.dom} placement="bottom-start" offset={8} focusOnMount={false}
      class="npe-math-popover" onClose={() => { ++this.generation; this.dismissed = true; this.paintPopover(); }}>
      <textarea aria-label={__("MathBlock.Syntax")} placeholder={__("MathBlock.Placeholder")} maxLength={4096}
        value={this.source} disabled={!this.editable()} onInput={event => {
          this.write(event.currentTarget.value);
        }} />
      {this.error && <div class="npe-math__error">{sprintf(__("MathBlock.Error"), this.error)}</div>}
    </Popover> : null, this.host);
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    if (node.attrs.latex !== this.node.attrs.latex || node.attrs.mathML !== this.node.attrs.mathML) this.error = "";
    this.node = node; this.paint(); return true;
  }
  selectNode() { this.dom.classList.add("ProseMirror-selectednode"); this.paintPopover(); }
  deselectNode() { ++this.generation; this.dom.classList.remove("ProseMirror-selectednode"); this.paintPopover(); }
  stopEvent() { return false; }
  ignoreMutation(mutation: ViewMutationRecord) { return mutation.type !== "selection"; }
  destroy() {
    this.destroyed = true; ++this.generation;
    this.view.dom.removeEventListener("npe:layout", this.refresh);
    render(null, this.host);
  }
}
