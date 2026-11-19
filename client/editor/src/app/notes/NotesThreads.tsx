import { __ } from "@netpress/editor-sdk";
import { Fragment, type ComponentChildren, type RefObject } from "preact";
import type { EditorStore } from "../../ui/store";
import { noteBlocks, type NoteAnchor } from "../../canvas/editor-notes";
import { Button } from "../components/Button";
import { useFloatingBoard } from "./useFloatingBoard";
import type { EditorNote } from "./service";

/** 两种原生侧栏共用线程树；只负责呈现、键盘和卡片布局。 */
export function NotesThreads({ store, panel, floating, roots, items, selected, anchor, documentVersion, select, renderNote, renderReply, renderCreate, backToBlock }: {
  readonly store: EditorStore; readonly panel: RefObject<HTMLElement | null>; readonly floating: boolean;
  readonly roots: readonly EditorNote[]; readonly items: readonly EditorNote[]; readonly selected: number | null;
  readonly anchor: NoteAnchor | null; readonly documentVersion: unknown;
  readonly select: (id: number | null) => void;
  readonly renderNote: (note: EditorNote, root: EditorNote, selected: boolean) => ComponentChildren;
  readonly renderReply: (root: EditorNote) => ComponentChildren; readonly renderCreate: () => ComponentChildren;
  readonly backToBlock: (id: number) => void;
}) {
  const positions = useFloatingBoard(store, panel, roots.map(root => root.id), selected, anchor, floating, documentVersion);
  const highlight = (id: number, active: boolean) => {
    const block = noteBlocks(store, id)[0];
    const element = block && store.canvas.view.nodeDOM(block.pos);
    if (element instanceof HTMLElement) element.classList.toggle("is-note-highlighted", active);
  };
  const firstResolved = roots.findIndex(root => root.status === "approved" && noteBlocks(store, root.id).length);
  const create = anchor && <section role="treeitem" aria-label={__("Notes.NewNote")} tabIndex={0} data-note-thread="new"
    class="npe-notes__thread is-selected" style={floating ? { top: positions.new ?? 0, opacity: positions.new === undefined ? 0 : undefined } : undefined}>{renderCreate()}</section>;
  return <>
    {!floating && create}
    {roots.map((root, index) => {
      const expanded = selected === root.id;
      const replies = items.filter(item => item.parentId === root.id);
      const exists = noteBlocks(store, root.id).length > 0;
      return <Fragment key={root.id}>
        {!floating && index === firstResolved && <div class="npe-notes__separator">{__("Notes.ResolvedGroup")}</div>}
        <section key={root.id} role="treeitem" aria-expanded={expanded} aria-label={root.body.replace(/<[^>]*>/g, "").slice(0, 100)}
          tabIndex={0} data-note-thread={root.id} class={`npe-notes__thread${expanded ? " is-selected" : ""}`}
          style={floating ? { top: positions[root.id] ?? 0 } : undefined}
          onClick={() => select(root.id)} onMouseEnter={() => highlight(root.id, true)} onMouseLeave={() => highlight(root.id, false)}
          onFocus={() => highlight(root.id, true)} onBlur={event => {
            if (event.relatedTarget instanceof Node && event.currentTarget.contains(event.relatedTarget)) return;
            if (event.relatedTarget instanceof Element && event.relatedTarget.closest('[role="menu"], [role="dialog"], .npe-c-popover')) return;
            highlight(root.id, false);
            if (!(event.relatedTarget instanceof Element) || !event.relatedTarget.closest("[data-note-thread]")) select(null);
          }}
          onKeyDown={event => {
            if (event.key === "Escape") { event.preventDefault(); event.stopPropagation(); select(null); event.currentTarget.focus(); return; }
            if (event.target !== event.currentTarget) return;
            if (event.key === "Enter" || event.key === (expanded ? "ArrowLeft" : "ArrowRight")) { event.preventDefault(); select(expanded ? null : root.id); return; }
            const move = event.key === "ArrowDown" ? index + 1 : event.key === "ArrowUp" ? index - 1 : event.key === "Home" ? 0 : event.key === "End" ? roots.length - 1 : -1;
            if (move < 0 || move >= roots.length) return;
            event.preventDefault(); panel.current?.querySelector<HTMLElement>(`[data-note-thread="${roots[move]!.id}"]`)?.focus();
          }}>
          <Button class="npe-notes__skip" variant="secondary" size="compact" onClick={event => { event.stopPropagation(); select(root.id); requestAnimationFrame(() => panel.current?.querySelector<HTMLElement>(`[data-note-thread="${root.id}"] [role="textbox"]`)?.focus()); }}>{__("Notes.AddReply")}</Button>
          {!exists && <p class="npe-notes__status">{__("Notes.DeletedBlock")}</p>}
          {renderNote(root, root, expanded)}
          {expanded ? replies.map(reply => renderNote(reply, root, true)) : <>
            {replies.length > 1 && <div class="npe-notes__separator"><Button variant="tertiary" size="compact" onClick={() => select(root.id)}>{replies.length - 1} {__("Notes.MoreReplies")}</Button></div>}
            {replies.length > 0 && renderNote(replies[replies.length - 1]!, root, false)}
          </>}
          {expanded && renderReply(root)}
          {exists && <Button class="npe-notes__skip npe-notes__skip--block" variant="secondary" size="compact" onClick={event => { event.stopPropagation(); backToBlock(root.id); }}>{__("Notes.BackToBlock")}</Button>}
        </section>
      </Fragment>;
    })}
    {floating && create}
  </>;
}
