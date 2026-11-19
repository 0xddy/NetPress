/** 数学对象使用 Temml 生成 MathML；异步结果只属于打开时的编辑视图和选区。 */
import { __ } from "@netpress/editor-sdk";
import { useEffect, useId, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, TextSelection, type EditorState } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import type { Node as PmNode } from "prosemirror-model";
import { inlineObjectEditable } from "./inline-editable";
import { Popover } from "../app/components/Popover";
import type { EditorStore } from "../ui/store";
import { normalizeInlineMath } from "../schema/inline-math";
import "./inline-math.css";

export function mathEditable(store: EditorStore, view: EditorView): boolean {
  return inlineObjectEditable(store, view, "inlineMath");
}

export async function renderInlineMath(latex: string): Promise<{ latex: string; mathML: string }> {
  if (latex.length > 4096) throw new Error(__("InlineMath.Invalid"));
  if (!latex) return { latex: "", mathML: "" };
  const { default: temml } = await import("temml");
  const template = document.createElement("template");
  template.innerHTML = temml.renderToString(latex, {
    displayMode: false,
    annotate: true,
    throwOnError: true,
    trust: false,
  });
  const math = template.content.querySelector("math");
  if (!math) throw new Error(__("InlineMath.Invalid"));
  const attrs = normalizeInlineMath(latex, math.innerHTML);
  if (!attrs) throw new Error(__("InlineMath.Invalid"));
  return attrs;
}

/** 永久作废离开过原目标的请求，避免选择返回旧位置后误写。 */
function ownRequest(store: EditorStore, view: EditorView) {
  const original = view.state,
    outer = store.canvas.view.state;
  let invalid = false;
  const matches = () =>
    !invalid &&
    mathEditable(store, view) &&
    view.state.doc.eq(original.doc) &&
    view.state.selection.eq(original.selection) &&
    store.canvas.view.state.doc.eq(outer.doc) &&
    store.canvas.view.state.selection.eq(outer.selection);
  const unsubscribe = store.subscribe(() => {
    if (!matches()) invalid = true;
  });
  return { current: matches, dispose: unsubscribe };
}

const requests = new WeakMap<EditorView, number>();
export function useInlineMath(
  store: EditorStore,
  view: EditorView,
  state: EditorState,
  anchor: HTMLElement | null,
  className?: string,
) {
  const selected =
    state.selection instanceof NodeSelection && state.selection.node.type.name === "inlineMath"
      ? state.selection
      : null;
  const [dismissed, setDismissed] = useState<number | null>(null);
  const [failure, setFailure] = useState<{ node: PmNode; error: string } | null>(null);
  useEffect(() => {
    if (!selected) setDismissed(null);
  }, [selected]);
  useEffect(() => {
    const reopen = (event: MouseEvent) => {
      if (event.target instanceof Element && event.target.closest("math")) setDismissed(null);
    };
    view.dom.addEventListener("mousedown", reopen);
    return () => view.dom.removeEventListener("mousedown", reopen);
  }, [view]);
  const toggle = async () => {
    if (!mathEditable(store, view)) return;
    const selection = view.state.selection;
    if (selection instanceof NodeSelection && selection.node.type.name === "inlineMath") {
      const latex = String(selection.node.attrs.latex ?? "");
      const tr = closeHistory(view.state.tr).replaceWith(
        selection.from,
        selection.to,
        latex ? view.state.schema.text(latex, selection.node.marks) : [],
      );
      tr.setSelection(TextSelection.create(tr.doc, selection.from, selection.from + latex.length));
      view.dispatch(tr);
      view.focus();
      return;
    }
    if (!(selection instanceof TextSelection) || !selection.$from.sameParent(selection.$to)) return;
    const latex = view.state.doc.textBetween(selection.from, selection.to, "", (node) =>
      String(node.attrs.latex ?? ""),
    );
    const request = ownRequest(store, view),
      generation = (requests.get(view) ?? 0) + 1;
    requests.set(view, generation);
    let attrs = { latex, mathML: "" },
      error = "";
    try {
      attrs = await renderInlineMath(latex);
    } catch (reason) {
      error = reason instanceof Error ? reason.message : String(reason);
    }
    try {
      if (!request.current() || requests.get(view) !== generation) return;
      request.dispose();
      const object = view.state.schema.nodes.inlineMath!.create(attrs);
      setFailure(error ? { node: object, error } : null);
      setDismissed(null);
      const tr = closeHistory(view.state.tr).replaceSelectionWith(object);
      tr.setSelection(NodeSelection.create(tr.doc, selection.from));
      view.dispatch(tr);
      view.focus();
    } finally {
      request.dispose();
    }
  };
  const editable = mathEditable(store, view);
  const popover =
    selected && editable && dismissed !== selected.from ? (
      <InlineMathPopover
        key={selected.from}
        store={store}
        view={view}
        selection={selected}
        anchor={anchor}
        className={className}
        initialError={failure?.node === selected.node ? failure.error : ""}
        onClose={() => setDismissed(selected.from)}
      />
    ) : null;
  return { toggle, popover, active: !!selected, editable };
}

function InlineMathPopover(props: {
  readonly store: EditorStore;
  readonly view: EditorView;
  readonly selection: NodeSelection;
  readonly anchor: HTMLElement | null;
  readonly className?: string | undefined;
  readonly initialError: string;
  readonly onClose: () => void;
}) {
  const id = useId(),
    expected = useRef(props.selection.node),
    generation = useRef(0),
    alive = useRef(true);
  const [value, setValue] = useState(String(props.selection.node.attrs.latex ?? ""));
  const [error, setError] = useState(props.initialError);
  const pending = useRef<Promise<void> | null>(null);
  useEffect(() => {
    if (props.selection.node !== expected.current) {
      generation.current++;
      expected.current = props.selection.node;
      setValue(String(props.selection.node.attrs.latex ?? ""));
      setError(props.initialError);
    }
  }, [props.selection.node]);
  useEffect(
    () => () => {
      alive.current = false;
      generation.current++;
    },
    [],
  );
  const close = () => {
    generation.current++;
    props.onClose();
    if (!props.view.isDestroyed) props.view.focus();
  };
  const change = async (latex: string) => {
    setValue(latex);
    const current = ++generation.current,
      request = ownRequest(props.store, props.view);
    try {
      const attrs = await renderInlineMath(latex);
      if (
        !alive.current ||
        current !== generation.current ||
        !request.current() ||
        props.view.state.doc.nodeAt(props.selection.from) !== expected.current
      )
        return;
      setError("");
      request.dispose();
      const tr = props.view.state.tr.setNodeMarkup(props.selection.from, undefined, attrs);
      tr.setSelection(NodeSelection.create(tr.doc, props.selection.from));
      expected.current = tr.doc.nodeAt(props.selection.from)!;
      props.view.dispatch(tr);
    } catch (reason) {
      if (alive.current && current === generation.current && request.current())
        setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      request.dispose();
    }
  };
  return (
    <Popover
      anchor={props.anchor}
      anchorRect={() => {
        if (!props.view.isDestroyed) {
          const dom = props.view.nodeDOM(props.selection.from);
          if (dom instanceof Element) return dom.getBoundingClientRect();
        }
        return props.view.dom.getBoundingClientRect();
      }}
      width={300}
      role="dialog"
      label={__("InlineMath.Syntax")}
      class={props.className}
      onClose={() => {
        void (pending.current ?? Promise.resolve()).then(close);
      }}
    >
      <form
        class="npe-inline-math"
        onKeyDown={(event) => {
          if (event.key === "Enter" && !event.isComposing) {
            event.preventDefault();
            event.stopPropagation();
            void (pending.current ?? Promise.resolve()).then(close);
          }
        }}
        onSubmit={async (event) => {
          event.preventDefault();
          await pending.current;
          close();
        }}
      >
        <label for={id}>{__("InlineMath.Syntax")}</label>
        <input
          id={id}
          class="np-input"
          type="text"
          autoComplete="off"
          placeholder={__("InlineMath.Placeholder")}
          value={value}
          aria-invalid={!!error}
          aria-describedby={error ? `${id}-error` : undefined}
          onInput={(event) => {
            pending.current = change(event.currentTarget.value);
          }}
        />
        {error && (
          <p id={`${id}-error`} class="npe-inline-math__error" role="alert">
            {error}
          </p>
        )}
      </form>
    </Popover>
  );
}
