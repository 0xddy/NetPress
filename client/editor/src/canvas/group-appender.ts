/** 容器追加器是编辑装饰，不参与序列化，也不替代正文。 */
import { h, render } from "preact";
import { __, WpIcon } from "@netpress/editor-sdk";
import { NodeSelection, Plugin, PluginKey } from "prosemirror-state";
import { Decoration, DecorationSet, type EditorView } from "prosemirror-view";
import { nodeName } from "../schema/schema";
import { findById } from "../serialize/ids";
import { groupChoices, groupLayout } from "../inspector/layout/group-layout";
import { canInsertChildren } from "./locks";
import { isSharedNavigation } from "./navigation-menu";
import "./group-appender.css";

export const GROUP_APPEND_EVENT = "npe:group-append";
export interface GroupAppendRequest {
  readonly id: string;
  readonly button: HTMLButtonElement;
}
export function groupInsertAt(view: EditorView, id: string): number | null {
  const found = findById(view.state.doc, id);
  return view.editable &&
    !!found &&
    [nodeName("core/group"), nodeName("core/column"), nodeName("core/social-links"), nodeName("core/navigation")].includes(found.node.type.name) &&
    !isSharedNavigation(found.node) &&
    canInsertChildren(view.state, found.pos)
    ? found.pos + 1 + found.node.content.size
    : null;
}
const chooserKey = new PluginKey<ReadonlySet<string>>("npe-group-chooser");
export function emptyGroupAppenderPlugin(): Plugin {
  let editor: EditorView | undefined;
  const emptySelected = (view: EditorView) =>
    view.state.selection instanceof NodeSelection &&
    view.state.selection.node.type.name === nodeName("core/group") &&
    view.state.selection.node.childCount === 0;
  return new Plugin<ReadonlySet<string>>({
    key: chooserKey,
    state: {
      init: () => new Set<string>(),
      apply(tr, previous) {
        const ids = new Set(previous);
        const created = tr.getMeta("npe.group-new") as string | undefined;
        const chosen = tr.getMeta("npe.group-chosen") as string | undefined;
        if (created) ids.add(created);
        if (chosen) ids.delete(chosen);
        for (const id of ids) {
          const found = findById(tr.doc, id);
          if (!found || found.node.childCount) ids.delete(id);
        }
        return ids;
      },
    },
    view(view) {
      editor = view;
      return {};
    },
    props: {
      decorations(state) {
        if (editor && !editor.editable) return DecorationSet.empty;
        const decorations: Decoration[] = [];
        state.doc.descendants((node, pos) => {
          if (
            ![nodeName("core/group"), nodeName("core/column")].includes(node.type.name) ||
            node.childCount !== 0 ||
            !canInsertChildren(state, pos)
          )
            return true;
          const id: unknown = node.attrs.id;
          if (typeof id !== "string") return false;
          if (chooserKey.getState(state)?.has(id)) {
            decorations.push(
              Decoration.widget(
                pos + 1,
                (view) => {
                  const box = view.dom.ownerDocument.createElement("div");
                  box.className = "npe-group-chooser";
                  box.contentEditable = "false";
                  const title = view.dom.ownerDocument.createElement("p");
                  title.textContent = __("GroupLayout.ChooseLayout");
                  box.append(title);
                  const choices = view.dom.ownerDocument.createElement("div");
                  choices.setAttribute("role", "group");
                  choices.setAttribute("aria-label", __("GroupLayout.Transform"));
                  const descriptions = {
                    group: __("Common.GatherBlocksInALayoutContainer"),
                    row: __("GroupLayout.RowDescription"),
                    stack: __("GroupLayout.StackDescription"),
                    grid: __("GroupLayout.GridDescription"),
                  };
                  for (const item of groupChoices()) {
                    const button = view.dom.ownerDocument.createElement("button");
                    button.type = "button";
                    button.setAttribute("aria-label", `${item.label}: ${descriptions[item.value]}`);
                    button.title = descriptions[item.value];
                    render(h(WpIcon, { name: item.icon, size: 48 }), button);
                    button.addEventListener("mousedown", (event) => event.preventDefault());
                    button.addEventListener("click", () => {
                      const current = findById(view.state.doc, id);
                      if (!current || groupInsertAt(view, id) == null) return;
                      view.dispatch(
                        view.state.tr
                          .setNodeAttribute(
                            current.pos,
                            "layout",
                            groupLayout(current.node.attrs.layout, item.value),
                          )
                          .setMeta("npe.group-chosen", id),
                      );
                      [...view.dom.querySelectorAll<HTMLButtonElement>("[data-group-appender]")]
                        .find((button) => button.dataset.groupAppender === id)
                        ?.focus();
                    });
                    choices.append(button);
                  }
                  box.append(choices);
                  return box;
                },
                {
                  key: `group-chooser-${id}`,
                  side: -1,
                  stopEvent: () => true,
                  ignoreSelection: true,
                },
              ),
            );
            return false;
          }
          decorations.push(
            Decoration.widget(
              pos + 1,
              (view) => {
                const button = view.dom.ownerDocument.createElement("button");
                button.type = "button";
                button.className = "npe-group-appender";
                button.contentEditable = "false";
                button.setAttribute("aria-label", __("ListView.AddBlock"));
                button.setAttribute("aria-haspopup", "dialog");
                button.setAttribute("aria-expanded", "false");
                button.dataset.groupAppender = id;
                button.hidden = !view.editable;
                render(h(WpIcon, { name: "plus", size: 24 }), button);
                button.addEventListener("mousedown", (event) => event.preventDefault());
                button.addEventListener("click", () => {
                  if (groupInsertAt(view, id) == null) return;
                  button.focus();
                  view.dom.dispatchEvent(
                    new CustomEvent<GroupAppendRequest>(GROUP_APPEND_EVENT, {
                      detail: { id, button },
                    }),
                  );
                });
                return button;
              },
              {
                key: `group-appender-${id}`,
                side: -1,
                stopEvent: () => true,
                ignoreSelection: true,
              },
            ),
          );
          return false;
        });
        return DecorationSet.create(state.doc, decorations);
      },
      handleKeyDown(view, event) {
        if (
          !emptySelected(view) ||
          event.ctrlKey ||
          event.metaKey ||
          event.altKey ||
          event.key.length !== 1
        )
          return false;
        event.preventDefault();
        return true;
      },
      handleTextInput(view) {
        return emptySelected(view);
      },
      handleDOMEvents: {
        beforeinput(view, event) {
          if (!emptySelected(view) || !(event as InputEvent).inputType?.startsWith("insert"))
            return false;
          event.preventDefault();
          return true;
        },
        compositionstart(view, event) {
          if (!emptySelected(view)) return false;
          event.preventDefault();
          const id =
            view.state.selection instanceof NodeSelection ? view.state.selection.node.attrs.id : "";
          [...view.dom.querySelectorAll<HTMLButtonElement>("[data-group-appender]")]
            .find((button) => button.dataset.groupAppender === id)
            ?.focus();
          return true;
        },
      },
    },
  });
}
