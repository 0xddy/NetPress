/** 内联图片复用附件选择器；异步结果只写回仍在编辑的原选区。 */
import { __ } from "@netpress/editor-sdk";
import { useEffect, useId, useRef, useState } from "preact/hooks";
import { NodeSelection, type EditorState } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { inlineObjectEditable } from "./inline-editable";
import { inlineImageAttrs } from "../canvas/figure-html";
import { Popover } from "../app/components/Popover";
import type { EditorStore } from "../ui/store";
import "./inline-image.css";

export function imageEditable(store: EditorStore, view: EditorView) {
  return inlineObjectEditable(store, view, "inlineImage");
}

const imageRequests = new WeakMap<EditorView, number>();

export function useInlineImage(
  store: EditorStore,
  view: EditorView,
  state: EditorState,
  anchor: HTMLElement | null,
  className?: string,
) {
  const [dismissed, setDismissed] = useState<unknown>(null);
  const selected =
    state.selection instanceof NodeSelection && state.selection.node.type.name === "inlineImage"
      ? state.selection
      : null;
  useEffect(() => {
    if (!selected) setDismissed(null);
  }, [selected]);
  useEffect(() => {
    const reopen = (event: MouseEvent) => {
      if (event.target instanceof Element && event.target.closest("img")) setDismissed(null);
    };
    view.dom.addEventListener("mousedown", reopen);
    return () => view.dom.removeEventListener("mousedown", reopen);
  }, [view]);
  const insert = async () => {
    if (!store.media.canPick || !imageEditable(store, view)) return;
    const snapshot = view.state;
    const outer = store.canvas.view.state;
    const generation = (imageRequests.get(view) ?? 0) + 1;
    imageRequests.set(view, generation);
    let invalidated = false;
    const current = () =>
      !invalidated &&
      imageRequests.get(view) === generation &&
      !view.isDestroyed &&
      !store.canvas.view.isDestroyed &&
      imageEditable(store, view) &&
      view.state.doc.eq(snapshot.doc) &&
      view.state.selection.eq(snapshot.selection) &&
      store.canvas.view.state.doc.eq(outer.doc) &&
      store.canvas.view.state.selection.eq(outer.selection);
    // 工具栏可随弹窗焦点正常卸载；请求只跟随原编辑视图，真正离开目标后永久作废。
    const unsubscribe = store.subscribe(() => {
      if (!current()) invalidated = true;
    });
    try {
      const item = (await store.media.pick({ mime: "image/", multiple: false }))?.[0];
      if (!current()) return;
      unsubscribe();
      if (item) {
        const width =
          item.width && Number.isFinite(item.width) && item.width > 0
            ? Math.min(item.width, 150)
            : 150;
        const image = view.dom.ownerDocument.createElement("img");
        image.setAttribute("src", item.url);
        image.setAttribute("alt", item.alt);
        image.setAttribute("class", `wp-image-${item.id}`);
        image.setAttribute("style", `width: ${width}px;`);
        const attrs = inlineImageAttrs(image);
        if (!attrs) {
          view.focus();
          return;
        }
        const node = view.state.schema.nodes.inlineImage!.create(attrs);
        const tr = view.state.tr.replaceSelectionWith(node);
        tr.setSelection(NodeSelection.create(tr.doc, snapshot.selection.from));
        view.dispatch(tr);
      }
      view.focus();
    } catch {
      if (current()) view.focus();
    } finally {
      unsubscribe();
    }
  };
  const popover =
    selected && dismissed !== selected.node && imageEditable(store, view) ? (
      <InlineImagePopover
        key={`${selected.from}-${selected.node.attrs.src}`}
        store={store}
        view={view}
        selection={selected}
        anchor={anchor}
        className={className}
        onClose={() => setDismissed(selected.node)}
      />
    ) : null;
  return { insert, popover };
}

function InlineImagePopover(props: {
  readonly store: EditorStore;
  readonly view: EditorView;
  readonly selection: NodeSelection;
  readonly anchor: HTMLElement | null;
  readonly className?: string | undefined;
  readonly onClose: () => void;
}) {
  const id = useId();
  const expectedNode = useRef(props.selection.node);
  const [width, setWidth] = useState(
    String(props.selection.node.attrs.style ?? "").match(/width:\s*([\d.]+)px/)?.[1] ?? "",
  );
  const [alt, setAlt] = useState(String(props.selection.node.attrs.alt ?? ""));
  const unchanged =
    width ===
      (String(props.selection.node.attrs.style ?? "").match(/width:\s*([\d.]+)px/)?.[1] ?? "") &&
    alt === props.selection.node.attrs.alt;
  const close = () => {
    props.onClose();
    // 外部点击正在进入另一个编辑目标；Escape 的焦点返回由 Popover 的真实锚点处理。
  };
  return (
    <Popover
      anchor={props.anchor}
      anchorRect={() => {
        const dom = props.view.nodeDOM(props.selection.from);
        return dom instanceof Element
          ? dom.getBoundingClientRect()
          : props.view.dom.getBoundingClientRect();
      }}
      focusOnMount={false}
      role="dialog"
      label={__("BlockFormats.InlineImage")}
      class={props.className}
      width={280}
      onClose={close}
    >
      <form
        class="npe-inline-image"
        onSubmit={(event) => {
          event.preventDefault();
          const view = props.view;
          if (
            !imageEditable(props.store, view) ||
            view.state.doc.nodeAt(props.selection.from) !== expectedNode.current
          ) {
            close();
            return;
          }
          const number = Number(width);
          if (width && (!Number.isFinite(number) || number <= 0)) return;
          const tr = view.state.tr.setNodeMarkup(props.selection.from, undefined, {
            ...props.selection.node.attrs,
            alt,
            style: width ? `width: ${number}px;` : "",
          });
          tr.setSelection(NodeSelection.create(tr.doc, props.selection.from));
          expectedNode.current = tr.doc.nodeAt(props.selection.from)!;
          view.dispatch(tr);
          view.focus();
        }}
      >
        <label for={`${id}-width`}>{__("Common.Width")}</label>
        <input
          id={`${id}-width`}
          class="np-input"
          type="number"
          min="1"
          step="any"
          value={width}
          onInput={(event) => setWidth(event.currentTarget.value)}
        />
        <label for={`${id}-alt`}>{__("Common.AlternativeText")}</label>
        <textarea
          id={`${id}-alt`}
          class="np-input"
          value={alt}
          onInput={(event) => setAlt(event.currentTarget.value)}
        />
        <p>
          <a
            href="https://www.w3.org/WAI/tutorials/images/decision-tree/"
            target="_blank"
            rel="noopener noreferrer"
          >
            {__("BlockFormats.DescribeImagePurpose")}
          </a>
          <br />
          {__("BlockFormats.DecorativeImage")}
        </p>
        <button class="np-btn np-btn--primary" type="submit" disabled={unchanged}>
          {__("Linktoolbar.Apply")}
        </button>
      </form>
    </Popover>
  );
}
