import type { Node } from "prosemirror-model";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { colorAttrs } from "../../schema/colors";
import { spacingAttrs } from "../../schema/spacing";
import { borderDeclarations } from "../../schema/border";
import { cssLength } from "../../schema/css-length";
import { iconLibrary, iconSvg } from "../../icon-library";
import { selectOnMouseDown } from "./chrome";
import type { ViewContext } from "./types";
import "./icon.css";

/** 外层承载对齐和外边距，SVG 承载颜色、边框、内边距及变换。 */
export class IconView implements NodeView {
  readonly dom = document.createElement("div");
  private content = "";
  private requested: unknown;
  private alive = true;
  constructor(
    private node: Node,
    private readonly view: EditorView,
    getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
    private readonly context: ViewContext,
  ) {
    this.dom.contentEditable = "false";
    this.dom.dataset.block = "core/icon";
    selectOnMouseDown(this.dom, view, getPos);
    this.load(view);
  }
  private load(view: EditorView) {
    if (this.requested !== this.node.attrs.icon) {
      const name = this.node.attrs.icon;
      this.requested = name;
      this.content = "";
      if (typeof name === "string" && name)
        void iconLibrary(view, this.context.plugins?.host)
          .icon(name)
          .then((icon) => {
            if (!this.alive || this.requested !== name) return;
            this.content = icon?.content ?? "";
            this.paint();
          })
          .catch(() => {
            /* 无效或已删除目录项沿用原生占位。 */
          });
    }
    this.paint();
  }
  private paint() {
    const selected = this.dom.classList.contains("ProseMirror-selectednode");
    const a = this.node.attrs;
    const outer = wrapperAttrs(this.definition, a);
    const colors = colorAttrs(this.definition, a);
    const padding = spacingAttrs(
      { ...this.definition, supports: { ...this.definition.supports, margin: [] } },
      a,
    );
    const border = borderDeclarations(a);
    const moved = [
      colors.style,
      padding.style,
      ...Object.entries(border).map(([key, value]) => `${key}:${value}`),
    ]
      .filter(Boolean)
      .join(";")
      .split(";");
    const innerClasses = [...colors.classes, ...padding.classes];
    if (border["border-color"]) {
      innerClasses.push("has-border-color");
      const preset = /^var\(--np-color-([a-z0-9-]+)\)$/.exec(border["border-color"]);
      if (preset) innerClasses.push(`has-${preset[1]}-border-color`);
    }
    this.dom.className = [
      "np-block-icon",
      "wp-block-icon",
      ...(outer.class?.split(" ") ?? []).filter(
        (c) =>
          !innerClasses.includes(c) ||
          String(a.className ?? "")
            .split(" ")
            .includes(c),
      ),
    ].join(" ");
    if (selected) this.dom.classList.add("ProseMirror-selectednode");
    const declarations = (outer.style ?? "").split(";");
    for (const declaration of moved) {
      const index = declarations.indexOf(declaration);
      if (index >= 0) declarations.splice(index, 1);
    }
    this.dom.style.cssText = declarations.join(";");
    if (outer.id) this.dom.id = outer.id;
    else this.dom.removeAttribute("id");
    const svg =
      iconSvg(this.content) ??
      iconSvg(
        '<svg xmlns="http://www.w3.org/2000/svg" class="wp-block-icon__placeholder" viewBox="0 0 60 60" preserveAspectRatio="none" fill="none"><rect width="60" height="60" fill="currentColor" fill-opacity="0.1"/><path vector-effect="non-scaling-stroke" stroke="currentColor" stroke-opacity="0.25" d="M60 60 0 0"/></svg>',
      )!;
    if (a.flipHorizontal) innerClasses.push("is-flip-horizontal");
    if (a.flipVertical) innerClasses.push("is-flip-vertical");
    svg.classList.add(...innerClasses);
    svg.style.cssText = moved.filter(Boolean).join(";");
    if (svg.classList.contains("wp-block-icon__placeholder")) svg.style.height = "auto";
    const width = typeof a.width === "string" ? cssLength(a.width) : null;
    if (width) svg.style.width = width;
    if (typeof a.rotation === "number" && Number.isFinite(a.rotation))
      svg.style.rotate = `${Math.trunc(a.rotation)}deg`;
    const label = a.ariaLabel && a.ariaLabel !== "0" ? String(a.ariaLabel) : "";
    if (label) {
      svg.removeAttribute("focusable");
      svg.removeAttribute("aria-hidden");
      svg.setAttribute("role", "img");
      svg.setAttribute("aria-label", label);
    } else {
      svg.removeAttribute("role");
      svg.removeAttribute("aria-label");
      svg.setAttribute("aria-hidden", "true");
      svg.setAttribute("focusable", "false");
    }
    this.dom.replaceChildren(svg);
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node;
    this.load(this.view);
    return true;
  }
  ignoreMutation(record: ViewMutationRecord) {
    return record.type !== "selection";
  }
  destroy() {
    this.alive = false;
  }
}
