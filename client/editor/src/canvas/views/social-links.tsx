/** 社交容器保留真实子树；品牌图来自同源 SDK，链接只在编辑表单中操作。 */
import { __, SOCIAL_LINK_SERVICES, WpIcon } from "@netpress/editor-sdk";
import { render } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, Plugin } from "prosemirror-state";
import {
  Decoration,
  DecorationSet,
  type EditorView,
  type NodeView,
  type ViewMutationRecord,
} from "prosemirror-view";
import { bindingsOf } from "../../bindings/service";
import { wrapperAttrs } from "../../schema/supports";
import type { BlockDefinition } from "../../schema/definitions";
import { findById } from "../../serialize/ids";
import { GROUP_APPEND_EVENT, groupInsertAt, type GroupAppendRequest } from "../group-appender";
import { nodeName } from "../../schema/schema";
import type { Codec } from "../../serialize/json";
import { canInsertChildren, canRemoveBlock } from "../locks";
import type { ViewContext } from "./types";
import "../../../../npui/icons/social-icons/social-links.css";
import "./social-links.css";

export const SOCIAL_EDIT_EVENT = "npe:social-edit";
const children = new WeakMap<EditorView, Set<SocialLinkView>>();
export class SocialLinksView implements NodeView {
  readonly dom = document.createElement("ul");
  readonly contentDOM = this.dom;
  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
  ) {
    this.paint();
  }
  update(node: Node) {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paint();
    return true;
  }
  ignoreMutation(record: ViewMutationRecord) {
    return record.type === "attributes" && record.target === this.dom;
  }
  private paint() {
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    const selected = this.dom.classList.contains("ProseMirror-selectednode");
    this.dom.className = `wp-block-social-links npe-social-links ${attrs.class ?? ""} ${this.node.attrs.size ?? ""}${this.node.attrs.showLabels ? " has-visible-labels" : ""}${selected ? " ProseMirror-selectednode" : ""}`;
    this.dom.dataset.block = this.definition.name;
    this.dom.style.cssText = attrs.style ?? "";
    this.dom.id = attrs.id ?? "";
    this.dom.style.display = "flex";
    this.dom.style.flexWrap = this.node.attrs.layout?.flexWrap ?? "wrap";
    this.dom.style.flexDirection =
      this.node.attrs.layout?.orientation === "vertical" ? "column" : "row";
    const column = this.node.attrs.layout?.orientation === "vertical";
    const across =
      (
        {
          left: "flex-start",
          center: "center",
          right: "flex-end",
          stretch: "stretch",
          "space-between": "space-between",
        } as Record<string, string>
      )[this.node.attrs.layout?.justifyContent ?? this.node.attrs.align] ?? "flex-start";
    const down =
      (
        {
          top: "flex-start",
          center: "center",
          bottom: "flex-end",
          stretch: "stretch",
          "space-between": "space-between",
        } as Record<string, string>
      )[this.node.attrs.layout?.verticalAlignment] ?? (column ? "normal" : "center");
    this.dom.style.alignItems = column ? across : down;
    this.dom.style.justifyContent = column ? down : across;
    const pos = this.getPos();
    this.dom.dataset.insertable = String(
      this.view.editable && pos !== undefined && canInsertChildren(this.view.state.doc, pos),
    );
    for (const child of children.get(this.view) ?? []) child.refresh();
  }
}
export class SocialLinkView implements NodeView {
  readonly dom = document.createElement("li");
  private open = false;
  private destroyed = false;
  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly definition: BlockDefinition,
  ) {
    this.dom.contentEditable = "false";
    let group = children.get(view);
    if (!group) children.set(view, (group = new Set()));
    group.add(this);
    context.events.addEventListener(SOCIAL_EDIT_EVENT, this.edit);
    document.addEventListener("mousedown", this.outside);
    this.refresh();
  }
  private readonly edit = (event: Event) => {
    if ((event as CustomEvent<{ id: string }>).detail.id === this.node.attrs.id) this.show();
  };
  private readonly outside = (event: MouseEvent) => {
    if (this.open && event.target instanceof globalThis.Node && !this.dom.contains(event.target)) {
      this.open = false;
      this.refresh();
    }
  };
  private valid(key = "url") {
    if (this.destroyed || this.view.isDestroyed || !this.view.editable) return false;
    const current = findById(this.view.state.doc, String(this.node.attrs.id));
    // 保存重开可能复用相等的节点视图；只同步内容完全相等的新不可变节点。
    if (!current || !current.node.eq(this.node)) return false;
    this.node = current.node;
    return !bindingsOf(this.node)[key];
  }
  private show() {
    if (!this.valid()) return;
    const pos = this.getPos();
    if (pos === undefined) return;
    this.view.dispatch(
      this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)),
    );
    this.view.dispatch(closeHistory(this.view.state.tr).setMeta("addToHistory", false));
    this.open = true;
    this.refresh();
    this.dom.querySelector("input")?.focus();
  }
  private close() {
    if (!this.view.isDestroyed)
      this.view.dispatch(closeHistory(this.view.state.tr).setMeta("addToHistory", false));
    this.open = false;
    this.refresh();
    this.dom.querySelector("button")?.focus();
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node;
    this.refresh();
    return true;
  }
  selectNode() {
    this.dom.classList.add("ProseMirror-selectednode");
  }
  deselectNode() {
    this.open = false;
    this.dom.classList.remove("ProseMirror-selectednode");
    this.refresh();
  }
  stopEvent() {
    return true;
  }
  ignoreMutation() {
    return true;
  }
  destroy() {
    this.destroyed = true;
    children.get(this.view)?.delete(this);
    document.removeEventListener("mousedown", this.outside);
    this.context.events.removeEventListener(SOCIAL_EDIT_EVENT, this.edit);
    render(null, this.dom);
  }
  refresh() {
    if (!this.view.editable) this.open = false;
    const service = SOCIAL_LINK_SERVICES.find((item) => item.name === this.node.attrs.service);
    const label =
      String(this.node.attrs.label ?? "").trim() ||
      (service ? __(service.titleKey) : __("SocialLinks.IconTitle"));
    const selected = this.dom.classList.contains("ProseMirror-selectednode");
    const wrapper = wrapperAttrs(this.definition, this.node.attrs);
    this.dom.style.cssText = wrapper.style ?? "";
    this.dom.className = `${wrapper.class ?? ""} wp-social-link wp-block-social-link wp-social-link-${service?.name ?? "chain"}${!this.node.attrs.url ? " wp-social-link__is-incomplete" : ""}${selected ? " ProseMirror-selectednode" : ""}`;
    const pos = this.getPos();
    const parent = pos === undefined ? null : this.view.state.doc.resolve(pos).parent;
    for (const [key, property] of [
      ["iconColor", "color"],
      ["iconBackgroundColor", "background-color"],
    ] as const) {
      const slug = parent?.attrs[key];
      const value =
        parent?.attrs[`${key}Value`] ||
        parent?.attrs[`custom${key[0]!.toUpperCase()}${key.slice(1)}`] ||
        (slug ? `var(--np-color-${slug})` : "");
      this.dom.style.removeProperty(property);
      if (
        value &&
        !(
          key === "iconBackgroundColor" &&
          (parent?.attrs.style === "logos-only" ||
            String(parent?.attrs.className ?? "").includes("is-style-logos-only"))
        )
      )
        this.dom.style.setProperty(property, String(value));
    }
    this.dom.dataset.block = "core/social-link";
    this.dom.id = wrapper.id ?? "";
    render(
      <>
        <button
          type="button"
          class="wp-block-social-link-anchor"
          aria-label={label}
          aria-haspopup="dialog"
          aria-expanded={this.open}
          onClick={() => this.show()}
        >
          <WpIcon name={service?.icon ?? "social:chain"} />
          <span class="wp-block-social-link-label">{label}</span>
        </button>
        {this.open && (
          <div
            role="dialog"
            aria-label={__("SocialLinks.EditLink")}
            class="npe-social-link-popover"
          >
            <form
              aria-label={__("SocialLinks.EditLink")}
              onSubmit={(event) => {
                event.preventDefault();
                this.close();
              }}
              onKeyDown={(event) => {
                if (event.key === "Escape") {
                  event.preventDefault();
                  event.stopPropagation();
                  this.close();
                }
              }}
            >
              <input
                aria-label={__("SocialLinks.EnterLink")}
                placeholder={__("SocialLinks.EnterLink")}
                value={String(this.node.attrs.url ?? "")}
                maxLength={8192}
                disabled={!this.valid()}
                onInput={(event) => {
                  if (
                    !this.valid() ||
                    !(this.view.state.selection instanceof NodeSelection) ||
                    this.view.state.selection.node !== this.node
                  )
                    return;
                  const pos = this.getPos();
                  if (pos !== undefined)
                    this.view.dispatch(
                      this.view.state.tr.setNodeAttribute(pos, "url", event.currentTarget.value),
                    );
                }}
                onKeyDown={(event) => {
                  const pos = this.getPos();
                  if (
                    ["Backspace", "Delete"].includes(event.key) &&
                    !this.node.attrs.url &&
                    this.valid() &&
                    pos !== undefined &&
                    canRemoveBlock(this.view.state.doc, pos) &&
                    this.view.state.selection instanceof NodeSelection &&
                    this.view.state.selection.node === this.node
                  ) {
                    event.preventDefault();
                    this.view.dispatch(
                      closeHistory(this.view.state.tr.delete(pos, pos + this.node.nodeSize)),
                    );
                    this.view.focus();
                  }
                }}
              />
              <button type="submit">{__("Rss.Apply")}</button>
            </form>
          </div>
        )}
      </>,
      this.dom,
    );
  }
}

/** 追加器属于编辑装饰；只给空容器或当前选中的社交容器显示。 */
export function socialLinksAppenderPlugin(_codec: Codec): Plugin {
  let editor: EditorView | undefined;
  return new Plugin({
    view(view) {
      editor = view;
      return {
        update() {
          for (const child of children.get(view) ?? []) child.refresh();
        },
      };
    },
    props: {
      decorations(state) {
        if (editor && !editor.editable) return DecorationSet.empty;
        const widgets: Decoration[] = [];
        state.doc.descendants((node, pos) => {
          if (node.type.name !== nodeName("core/social-links")) return true;
          const selected = state.selection.from >= pos && state.selection.to <= pos + node.nodeSize;
          if ((node.childCount && !selected) || !canInsertChildren(state.doc, pos)) return false;
          const id = String(node.attrs.id);
          widgets.push(
            Decoration.widget(
              pos + node.nodeSize - 1,
              (view) => {
                const box = document.createElement("li");
                box.className = "npe-social-appender";
                box.contentEditable = "false";
                render(
                  <button
                    type="button"
                    aria-label={__("SocialLinks.AddIcon")}
                    aria-haspopup="dialog"
                    aria-expanded="false"
                    data-group-appender={id}
                    hidden={!view.editable}
                    onMouseDown={(event) => event.preventDefault()}
                    onClick={(event) => {
                      if (view.isDestroyed || groupInsertAt(view, id) == null) return;
                      const button = event.currentTarget;
                      button.focus();
                      view.dom.dispatchEvent(
                        new CustomEvent<GroupAppendRequest>(GROUP_APPEND_EVENT, {
                          detail: { id, button },
                        }),
                      );
                    }}
                  >
                    <WpIcon name="plus" />
                  </button>,
                  box,
                );
                return box;
              },
              {
                key: `social-appender-${id}`,
                side: 1,
                stopEvent: () => true,
                ignoreSelection: true,
                destroy: (dom) => render(null, dom),
              },
            ),
          );
          return false;
        });
        return DecorationSet.create(state.doc, widgets);
      },
    },
  });
}
