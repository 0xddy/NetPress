/** [[ 文章链接建议：仅改写仍属于当前视图的输入范围。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { Plugin, TextSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { useContentSearch } from "../content-search";
import type { EditorStore } from "../ui/store";
import { normalizeHref } from "../canvas/marks";
import { finiteBlocked } from "../canvas/finite";
import { Popover } from "../app/components/Popover";
import "./link-search.css";

const updates = new EventTarget();
const keys = new WeakMap<EditorView, (event: KeyboardEvent) => boolean>();
interface Range { readonly from: number; readonly to: number; readonly text: string }
interface Session { readonly view: EditorView; readonly range: Range }

function currentRange(view: EditorView): Range | null {
  if (view.isDestroyed || !view.editable || view.composing || !view.hasFocus()) return null;
  const selection = view.state.selection;
  if (!(selection instanceof TextSelection) || !selection.empty ||
    !selection.$from.parent.inlineContent || selection.$from.parent.type.spec.code ||
    !view.state.schema.marks.link || !selection.$from.parent.type.allowsMarkType(view.state.schema.marks.link) ||
    finiteBlocked(view.state, selection.$from.before()) ||
    selection.$from.marks().some(mark => mark.type.name === "code" || mark.type.name === "link")) return null;
  const text = selection.$from.parent.textBetween(0, selection.$from.parentOffset, "\ufffc", "\ufffc");
  const match = /\[\[([^[\]\n\ufffc]{0,120})$/.exec(text);
  return match ? { from: selection.from - match[0].length, to: selection.from, text: match[0] } : null;
}

/** 插件只转发当前真实视图；共享正文镜像不使用主画布的旧选区。 */
export function postLinkPlugin(): Plugin {
  const notify = (view: EditorView) => updates.dispatchEvent(new CustomEvent("change", { detail: view }));
  return new Plugin({
    props: {
      handleKeyDown: (view, event) => !event.isComposing && !view.composing && (keys.get(view)?.(event) ?? false),
      handleDOMEvents: {
        focus: view => { notify(view); return false; },
        blur: view => { queueMicrotask(() => notify(view)); return false; },
      },
    },
    view(view) {
      return { update: () => notify(view), destroy: () => { keys.delete(view); notify(view); } };
    },
  });
}

/** 建议保留画布焦点，方向键选项后 Enter 原位插入标题链接。 */
export function PostLinkAutocomplete({ store, active = true }: { readonly store: EditorStore; readonly active?: boolean }) {
  const [session, setSession] = useState<Session | null>(null);
  const [selected, setSelected] = useState(0);
  const dismissed = useRef<{ view: EditorView; from: number } | null>(null);
  const id = useId();
  const sessionRef = useRef(session);
  const list = useRef<HTMLDivElement>(null);
  sessionRef.current = session;
  const query = session?.range.text.slice(2).trim() ?? "";
  const results = useContentSearch(active && session ? store.context : null, query, { suggestions: true, scope: session });
  const hits = results.filter(hit => hit.title.trim() && normalizeHref(hit.url)).slice(0, 10);
  const close = () => {
    if (session) dismissed.current = { view: session.view, from: session.range.from };
    setSession(null);
  };
  useLayoutEffect(() => {
    list.current?.querySelector<HTMLElement>('[aria-selected="true"]')?.scrollIntoView?.({ block: "nearest" });
  }, [selected, results]);
  useLayoutEffect(() => {
    if (!active) { setSession(null); return; }
    const update = (event: Event) => {
      const view = (event as CustomEvent<EditorView>).detail;
      const previous = sessionRef.current;
      if (view.isDestroyed || view.state !== store.state) {
        if (previous?.view === view) setSession(null);
        return;
      }
      if (!view.hasFocus()) {
        if (previous?.view === view) setSession(null);
        return;
      }
      const range = currentRange(view);
      if (!range) { dismissed.current = null; setSession(null); return; }
      if (dismissed.current?.view === view && dismissed.current.from === range.from) return;
      if (previous?.view === view && previous.range.from === range.from &&
        previous.range.to === range.to && previous.range.text === range.text) return;
      setSelected(0);
      setSession({ view, range });
    };
    updates.addEventListener("change", update);
    return () => updates.removeEventListener("change", update);
  }, [store, active]);

  const apply = (index: number) => {
    const hit = hits[index];
    if (!active || !session || !hit) return;
    const { view, range } = session;
    const now = currentRange(view);
    if (view.state !== store.state || !now || now.from !== range.from || now.to !== range.to || now.text !== range.text) { close(); return; }
    const href = normalizeHref(hit.url);
    const link = view.state.schema.marks.link;
    if (!href || !link) return;
    const marks = (view.state.storedMarks ?? view.state.selection.$from.marks()).filter(mark => mark.type !== link);
    const text = view.state.schema.text(hit.title, [...marks, link.create({ href })]);
    const tr = closeHistory(view.state.tr).replaceWith(range.from, range.to, text);
    tr.setSelection(TextSelection.create(tr.doc, range.from + text.nodeSize));
    // 后续输入不继承新链接，也不并入这次替换的撤销步骤。
    tr.setStoredMarks(marks);
    view.dispatch(tr.scrollIntoView());
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
    setSession(null);
  };

  useLayoutEffect(() => {
    if (!session || !active) return;
    const { view } = session;
    const handler = (event: KeyboardEvent) => {
      if (event.key === "Escape") { close(); return true; }
      if (!hits.length) return false;
      if (event.key === "ArrowDown" || event.key === "ArrowUp") {
        setSelected(value => (value + (event.key === "ArrowDown" ? 1 : -1) + hits.length) % hits.length);
        return true;
      }
      if (event.key === "Enter") { apply(selected); return true; }
      return false;
    };
    keys.set(view, handler);
    view.dom.setAttribute("aria-controls", id);
    view.dom.setAttribute("aria-autocomplete", "list");
    if (hits[selected]) view.dom.setAttribute("aria-activedescendant", `${id}-${selected}`);
    return () => {
      if (keys.get(view) === handler) keys.delete(view);
      view.dom.removeAttribute("aria-controls");
      view.dom.removeAttribute("aria-autocomplete");
      view.dom.removeAttribute("aria-activedescendant");
    };
  }, [session, active, selected, results]);
  if (!active || !session || !hits.length) return null;
  return <Popover anchor={session.view.dom} anchorRect={() => {
    const rect = session.view.coordsAtPos(session.range.to);
    return new DOMRect(rect.left, rect.top, 0, rect.bottom - rect.top);
  }} onClose={close} onEscape={close} role="listbox" label={__("WpLinkPopover.SiteContent")}
    focusOnMount={false} trapFocus={false} class="npe-wlink npe-wlink-search">
    <div ref={list} id={id} class="npe-wlink-search__list" role="listbox" aria-label={__("WpLinkPopover.SiteContent")}>
      {hits.map((hit, index) => <button key={hit.url} id={`${id}-${index}`} type="button" role="option"
        class="npe-wlink-search__item" tabIndex={-1} aria-selected={index === selected}
        onMouseDown={event => event.preventDefault()} onMouseEnter={() => setSelected(index)} onClick={() => apply(index)}>
        <WpIcon name="page" size={24} /><span class="npe-wlink-search__text">
          <span class="npe-wlink-search__title">{hit.title}</span><span class="npe-wlink-search__url">{hit.url}</span>
        </span><span class="npe-wlink-search__type">{hit.type === "post" ? __("Linkoptions.Posts") : hit.type === "page" ? __("Linkoptions.Pages") : hit.type}</span>
      </button>)}
    </div>
  </Popover>;
}
