/** 与画布同寿命的批注面板；网络响应只作用于发起请求的文章会话。 */
import { createPortal } from "preact";
import { __, ApiError } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { NOTE_CREATE_EVENT, attachNote, canCreateNote, clearNote, jumpToNote, mapNoteAnchor, noteBlocks, type NoteAnchor } from "../../canvas/editor-notes";
import { useEditorState } from "../../ui/store";
import { NoteForm } from "./NoteForm";
import { NoteAvatar, NoteBody, NoteByline, noteColor } from "./NoteCard";
import { NotesThreads } from "./NotesThreads";
import { useViewportMatch } from "../components/useViewportMatch";
import { blockTarget, selectBlockAt } from "../../canvas/blocks";
import { Button } from "../components/Button";
import { DropdownMenu } from "../components/DropdownMenu";
import { Modal } from "../components/Modal";
import { useApp, usePost } from "../services";
import { useUi } from "../ui";
import { notesService, type EditorNote } from "./service";
import "./notes.css";

export interface NotesProps {
  readonly active: boolean; readonly area: "all" | "floating" | null;
  readonly onAreaChange: (area: "all" | "floating" | null) => void;
  readonly pinned: boolean; readonly onPinnedChange: (pinned: boolean) => void;
  readonly onAvailabilityChange: (available: boolean) => void;
}
export function Notes({ active, area, onAreaChange, pinned, onPinnedChange, onAvailabilityChange }: NotesProps) {
  const app = useApp();
  const post = usePost(app.post);
  const ui = useUi(app.ui);
  const documentVersion = useEditorState(app.store);
  const medium = useViewportMatch("(min-width: 782px)");
  const id = post.record.id;
  const type = post.record.type;
  const supported = app.data.type.supports.includes("editorNotes") && !app.data.region && !app.overlayRoot && typeof id === "number" && id > 0;
  const visible = active && supported && ui.mode === "visual" && !ui.distractionFree;
  const allowed = useRef(false); allowed.current = !!visible;
  const open = area !== null;
  const [slot, setSlot] = useState<HTMLElement | null>(null);
  const [items, setItems] = useState<EditorNote[]>([]);
  const [busy, setBusy] = useState(false);
  const busyRef = useRef(false);
  const [loading, setLoading] = useState(false);
  const listGeneration = useRef(0);
  const [error, setError] = useState("");
  const [bodyWarning, setBodyWarning] = useState("");
  const [editing, setEditing] = useState<number | null>(null);
  const [deleting, setDeleting] = useState<EditorNote | null>(null);
  const [selected, setSelected] = useState<number | null>(null);
  const [creating, setCreating] = useState(false);
  const anchor = useRef<NoteAnchor | null>(null);
  const panel = useRef<HTMLDivElement>(null);
  const opener = useRef<HTMLElement | null>(null);
  const focusedArea = useRef<NotesProps["area"]>(null);
  const restoreAfterClose = useRef(false);

  const session = useRef<{ service: ReturnType<typeof notesService>; controller: AbortController } | null>(null);
  const valid = (value: typeof session.current) => value !== null && value === session.current && !value.controller.signal.aborted && allowed.current && !app.store.canvas.view.isDestroyed && app.post.current().id === id && app.post.current().type === type;
  const refresh = async (value = session.current) => {
    if (!value || !valid(value)) return;
    const generation = ++listGeneration.current;
    const current = () => valid(value) && generation === listGeneration.current;
    setLoading(true);
    try { const notes = await value.service.list(); if (current()) { setItems(notes); setDeleting(target => target ? notes.find(note => note.id === target.id) ?? null : null); setError(""); } }
    catch (cause) { if (current()) setError(cause instanceof Error ? cause.message : __("Notes.Failed")); }
    finally { if (current()) setLoading(false); }
  };
  useLayoutEffect(() => {
    setItems([]); setEditing(null); setDeleting(null); setCreating(false); setError(""); setBodyWarning("");
    setBusy(false); busyRef.current = false; anchor.current = null;
    if (!visible || !id) { session.current = null; return; }
    const controller = new AbortController();
    const value = { service: notesService(app.context, type, id, controller.signal), controller };
    session.current = value;
    void refresh(value);
    return () => { controller.abort(); if (session.current === value) session.current = null; };
  }, [app, id, type, visible]);
  useLayoutEffect(() => {
    const create = (event: Event) => {
      if (!allowed.current || !canCreateNote(app)) return;
      anchor.current = { ...(event as CustomEvent<NoteAnchor>).detail };
      opener.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
      setCreating(true); onAreaChange(area === "all" ? "all" : medium ? "floating" : "all"); setEditing(null);
    };
    const click = (event: Event) => {
      const target = event.target instanceof Element ? event.target.closest<HTMLElement>("mark.wp-note[data-id]") : null;
      const noteId = Number(target?.dataset.id);
      if (!allowed.current || !items.some(item => item.id === noteId)) return;
      opener.current = target; setSelected(noteId); onAreaChange(items.find(note => note.id === noteId)?.status === "approved" || !medium || area === "all" ? "all" : "floating");
    };
    const unmap = app.store.subscribe(transaction => { if (anchor.current) mapNoteAnchor(anchor.current, transaction); });
    app.store.canvas.events.addEventListener(NOTE_CREATE_EVENT, create);
    app.store.canvas.view.dom.addEventListener("click", click);
    return () => { unmap(); app.store.canvas.events.removeEventListener(NOTE_CREATE_EVENT, create); app.store.canvas.view.dom.removeEventListener("click", click); };
  }, [app, items, area, medium]);
  useLayoutEffect(() => {
    if (!open || !visible) { focusedArea.current = null; return; }
    const input = creating ? panel.current?.querySelector<HTMLElement>('[role="textbox"]') : null;
    if (creating || area === "all" && focusedArea.current !== area) (input ?? panel.current)?.focus();
    focusedArea.current = area;
    const key = (event: KeyboardEvent) => { if (event.key === "Escape" && !event.defaultPrevented && !deleting && panel.current?.contains(event.target as Node)) { event.preventDefault(); event.stopPropagation(); close(); } };
    document.addEventListener("keydown", key);
    return () => document.removeEventListener("keydown", key);
  }, [open, visible, deleting, creating, area]);
  useLayoutEffect(() => {
    // 等外壳移除手机画布的 inert 后再恢复焦点，不能在关闭状态尚未提交时抢焦点。
    if (open || !restoreAfterClose.current) return;
    restoreAfterClose.current = false;
    if (opener.current?.matches("mark.wp-note")) app.store.canvas.view.focus();
    else if (opener.current?.isConnected) opener.current.focus(); else app.store.canvas.view.focus();
  }, [app, open]);
  useLayoutEffect(() => {
    if (open && selected !== null) panel.current?.querySelector<HTMLElement>(`[data-note-thread="${selected}"]`)?.scrollIntoView?.({ block: "nearest" });
  }, [open, selected]);
  const close = () => {
    if (busyRef.current) return;
    restoreAfterClose.current = true;
    setCreating(false); anchor.current = null;
    onAreaChange(null);
  };
  const mutate = async (operation: (service: ReturnType<typeof notesService>) => Promise<void>, bodyChange?: () => void): Promise<boolean> => {
    const value = session.current;
    if (!valid(value) || busyRef.current || !value) return false;
    busyRef.current = true; setBusy(true); setError("");
    try {
      await operation(value.service);
      if (!valid(value)) return false;
      bodyChange?.();
      await refresh(value);
      return valid(value);
    } catch (cause) {
      if (valid(value)) {
        if (cause instanceof ApiError && (cause.status === 409 || cause.status === 412)) { await refresh(value); if (valid(value)) setError(__("Notes.Conflict")); }
        else setError(cause instanceof Error ? cause.message : __("Notes.Failed"));
      }
      return false;
    } finally { if (valid(value)) { busyRef.current = false; setBusy(false); } }
  };
  const availability = visible && (items.some(item => !item.parentId) || !medium);
  const lastAvailability = useRef<boolean | null>(null);
  useLayoutEffect(() => {
    if (lastAvailability.current !== availability) { lastAvailability.current = availability; onAvailabilityChange(availability); }
  }, [availability, onAvailabilityChange]);
  useLayoutEffect(() => {
    const element = app.store.canvas.view.dom.closest(".npe-app")?.querySelector<HTMLElement>("[data-npe-note-indicator]") ?? null;
    if (element !== slot) setSlot(element);
  });
  const unresolved = items.some(item => !item.parentId && item.status === "pending" && noteBlocks(app.store, item.id).length);
  useLayoutEffect(() => {
    if (!visible) return;
    if (area === "floating" && !medium) onAreaChange("all");
    else if (area === "floating" && !unresolved && !creating && selected === null) onAreaChange(null);
    else if (area === null && medium && !ui.sidebarOpen && (unresolved || creating || selected !== null)) onAreaChange("floating");
  }, [visible, medium, area, ui.sidebarOpen, unresolved, creating, selected, onAreaChange]);
  useLayoutEffect(() => () => {
    app.store.canvas.view.dom.querySelectorAll(".is-note-highlighted").forEach(element => element.classList.remove("is-note-highlighted"));
  }, [app, visible, area, items]);
  const selectedBlockId = blockTarget(documentVersion)?.node.attrs.id as string | undefined;
  const previousBlockId = useRef<string | undefined>(selectedBlockId);
  useLayoutEffect(() => {
    if (previousBlockId.current === selectedBlockId || creating) return;
    previousBlockId.current = selectedBlockId;
    const related = items.filter(item => !item.parentId && noteBlocks(app.store, item.id).some(block => block.node.attrs.id === selectedBlockId));
    if (!related.some(item => item.id === selected)) setSelected(related.find(item => item.status === "pending")?.id ?? related[related.length - 1]?.id ?? null);
  }, [app, selectedBlockId, items, selected, creating]);
  if (!visible) return null;
  const markerStarts = new Map<number, number>();
  documentVersion.doc.descendants((node, pos) => { for (const mark of node.marks) if (mark.type.name === "note" && !markerStarts.has(mark.attrs.id)) markerStarts.set(mark.attrs.id, pos); });
  const roots = items.filter(item => !item.parentId).sort((a, b) => {
    const ap = noteBlocks(app.store, a.id)[0]?.pos;
    const bp = noteBlocks(app.store, b.id)[0]?.pos;
    const group = (note: EditorNote, pos: number | undefined) => pos === undefined ? 1 : note.status === "approved" ? 2 : 0;
    return group(a, ap) - group(b, bp) || (ap ?? 0) - (bp ?? 0) || (markerStarts.get(a.id) ?? Number.MAX_SAFE_INTEGER) - (markerStarts.get(b.id) ?? Number.MAX_SAFE_INTEGER) || a.id - b.id;
  });
  const floating = medium && area === "floating";
  const shown = floating ? roots.filter(root => root.status === "pending" && noteBlocks(app.store, root.id).length) : roots;
  const mentions = (search: string) => session.current?.service.mentions(search) ?? Promise.resolve([]);
  const select = (noteId: number | null) => {
    setSelected(noteId);
    const block = noteId === null ? null : noteBlocks(app.store, noteId)[0];
    const { view } = app.store.canvas;
    if (block && !view.isDestroyed) selectBlockAt(block.pos)(view.state, view.dispatch, view);
  };
  const changeStatus = (root: EditorNote, body?: string) => mutate(service => service.update(root, {
    status: root.status === "approved" ? "pending" : "approved", ...(body === undefined ? {} : { body }),
  }).then(() => undefined), () => {
    if (root.status !== "approved" && !clearNote(app.store, root.id, false)) {
      setBodyWarning(__("Notes.BodyNotUpdated")); app.notices.notify(__("Notes.BodyNotUpdated"));
    }
    setSelected(null); if (floating) jumpToNote(app.store, root.id);
  });
  const renderNote = (item: EditorNote, root: EditorNote, expanded: boolean) => <div class="npe-notes__note" key={item.id}>
    <NoteByline note={item} locale={app.context.locale} timeZone={app.data.site.timeZone} avatarUrl={item.avatarUrl ?? undefined} actions={expanded && !item.statusChange && <>
      {!item.parentId && <Button icon="published" label={__("Notes.Resolve")} size="small" disabled={busy || root.status === "approved"} accessibleWhenDisabled onClick={() => void changeStatus(root)} />}
      <DropdownMenu icon="more-vertical" label={__("Notes.Actions")} toggleProps={{ disabled: busy || (!!item.parentId && root.status === "approved"), size: "small" }} groups={[{ items: [
        ...(root.status !== "approved" ? [{ id: "edit", label: __("Notes.Edit"), onSelect: () => setEditing(item.id) }] : !item.parentId ? [{ id: "reopen", label: __("Notes.Reopen"), onSelect: () => void changeStatus(root) }] : []),
        { id: "delete", label: __("Common.Delete"), destructive: true, onSelect: () => setDeleting(item) },
      ] }]} />
    </>} />
    {editing === item.id ? <NoteForm initial={item.body} label={__("Notes.Update")} busy={busy} mentions={mentions}
      submit={body => mutate(service => service.update(item, { body }).then(() => undefined), () => setEditing(null))} cancel={() => setEditing(null)} /> : <NoteBody note={item} />}
  </div>;
  const currentBlock = blockTarget(app.store.state);
  const currentThreads = roots.filter(root => noteBlocks(app.store, root.id).some(block => block.node.attrs.id === currentBlock?.node.attrs.id));
  const primary = currentThreads.find(root => root.status === "pending") ?? currentThreads[currentThreads.length - 1];
  const participants = primary ? [...new Map([primary, ...items.filter(item => item.parentId === primary.id)].map(item => [item.userId ?? item.authorName, item])).values()] : [];
  const highlightCss = roots.filter(root => root.status === "pending").map(root => {
    const selector = `.npe-doc mark.wp-note[data-id="${root.id}"]`;
    const color = noteColor(root.userId);
    return `${selector}{background-color:${color}${selected === root.id ? "80" : "40"}}${selector}:hover{background-color:${color}80}`;
  }).join("");
  return <>
    <style>{highlightCss}</style>
    {slot && primary && createPortal(<Button tabIndex={-1} class="npe-notes__indicator" label={__("Notes.ViewNotes")} onClick={() => {
      onAreaChange(primary.status === "approved" || !medium || area === "all" ? "all" : "floating"); select(primary.id);
      requestAnimationFrame(() => panel.current?.querySelector<HTMLElement>(`[data-note-thread="${primary.id}"]`)?.focus());
    }}>{participants.slice(0, participants.length > 3 ? 2 : 3).map(person => <NoteAvatar key={person.userId ?? person.authorName} userId={person.userId} name={person.authorName} url={person.avatarUrl ?? undefined} small />)}
      {participants.length > 3 && <span>+{participants.length - 2}</span>}
    </Button>, slot)}
    {open && <aside class={`npe-notes${floating ? " npe-notes--floating" : ""}`} role="region" aria-label={floating ? __("Notes.Unresolved") : __("Notes.AllNotes")} aria-busy={busy || loading}>
      {!floating && <header><h2>{__("Notes.AllNotes")}</h2><div>
        <Button icon="pin" label={pinned ? __("Notes.Unpin") : __("Notes.Pin")} pressed={pinned} onClick={() => onPinnedChange(!pinned)} />
        <Button icon="close" label={__("Notes.Close")} disabled={busy} onClick={close} />
      </div></header>}
      <div ref={panel} class="npe-notes__panel" role="tree" aria-label={floating ? __("Notes.Unresolved") : __("Notes.AllNotes")} tabIndex={-1}>
        {error && <div role="alert"><p>{error}</p><Button disabled={busy || loading} onClick={() => void refresh()}>{__("Notes.Refresh")}</Button></div>}
        {bodyWarning && <p role="status">{bodyWarning}</p>}{loading && <p role="status">{__("Notes.Loading")}</p>}
        <NotesThreads store={app.store} panel={panel} floating={floating} roots={shown} items={items} selected={selected} anchor={creating ? anchor.current : null}
          documentVersion={documentVersion} select={select} renderNote={renderNote} backToBlock={noteId => jumpToNote(app.store, noteId)}
          renderReply={root => <NoteForm key={`reply-${root.id}`} autoFocus={false} mentions={mentions} placeholder={__("Notes.ReplyPlaceholder")} busy={busy} label={root.status === "approved" ? __("Notes.ReopenReply") : __("Notes.Reply")}
            cancel={() => { setSelected(null); panel.current?.querySelector<HTMLElement>(`[data-note-thread="${root.id}"]`)?.focus(); }}
            submit={body => root.status === "approved" ? changeStatus(root, body) : mutate(service => service.create(body, root.id).then(() => undefined))} />}
          renderCreate={() => <><NoteByline note={{ userId: app.context.user.id, authorName: app.context.user.name }} locale={app.context.locale} timeZone={app.data.site.timeZone} />
            <NoteForm label={__("Notes.Add")} busy={busy} mentions={mentions} cancel={() => {
              setCreating(false); anchor.current = null;
              if (!medium) close(); else app.store.canvas.view.focus();
            }} submit={async body => {
              let saved: EditorNote | undefined; const original = anchor.current;
              return mutate(async service => { saved = await service.create(body); }, () => {
                if (saved && original) {
                  const attached = attachNote(app.store, original, saved.id);
                  if (!attached) { setBodyWarning(__("Notes.Detached")); app.notices.notify(__("Notes.Detached")); }
                  else { setBodyWarning(""); app.notices.notify(__("Notes.SaveBody")); }
                  setSelected(saved.id); setCreating(false); anchor.current = null;
                }
              });
            }} /></>} />
      </div>
    </aside>}
    {deleting && <Modal title={__("Common.Delete")} onClose={() => setDeleting(null)} busy={busy} size="small">
      {error && <p role="alert">{error}</p>}<p>{deleting.parentId ? __("Notes.DeleteReply") : __("Notes.DeleteThread")}</p>
      <Button destructive variant="primary" disabled={busy} busy={busy} onClick={() => {
        const target = deleting; const index = roots.findIndex(root => root.id === target.id);
        void mutate(service => service.remove(target), () => {
          if (!target.parentId && !clearNote(app.store, target.id, true)) { setBodyWarning(__("Notes.DeletedBodyNotUpdated")); app.notices.notify(__("Notes.DeletedBodyNotUpdated")); }
          const next = target.parentId ?? roots[index + 1]?.id ?? roots[index - 1]?.id ?? null;
          setDeleting(null); select(next); requestAnimationFrame(() => { if (next) panel.current?.querySelector<HTMLElement>(`[data-note-thread="${next}"]`)?.focus(); else app.store.canvas.view.focus(); });
        });
      }}>{__("Common.Delete")}</Button><Button disabled={busy} onClick={() => setDeleting(null)}>{__("Common.Cancel")}</Button>
    </Modal>}
  </>;
}
