import { __, WpIcon } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../components/Button";
import type { EditorNote } from "./service";

const COLORS = ["#6F42C1", "#D94145", "#FBBF24", "#FF35EE", "#879F11", "#0F766E", "#00CFFF"];
export const noteColor = (userId: number | null) => COLORS[Math.abs(userId ?? 0) % COLORS.length]!;
export function NoteAvatar({ userId, name, url, small = false }: {
  readonly userId: number | null; readonly name: string; readonly url?: string | undefined; readonly small?: boolean;
}) {
  return <span class={`npe-notes__avatar${small ? " is-small" : ""}`} style={{ borderColor: noteColor(userId) }}>
    {url ? <img src={url} alt={name} /> : <WpIcon name="user" size={small ? 16 : 20} />}
  </span>;
}
function humanDate(date: Date, locale: string, timeZone: string): string {
  const seconds = (date.getTime() - Date.now()) / 1000;
  if (Math.abs(seconds) >= 30 * 86400) return date.toLocaleDateString(locale, { timeZone });
  const unit: Intl.RelativeTimeFormatUnit = Math.abs(seconds) >= 86400 ? "day" : Math.abs(seconds) >= 3600 ? "hour" : Math.abs(seconds) >= 60 ? "minute" : "second";
  const divisor = unit === "day" ? 86400 : unit === "hour" ? 3600 : unit === "minute" ? 60 : 1;
  return new Intl.RelativeTimeFormat(locale, { numeric: "auto" }).format(Math.round(seconds / divisor), unit);
}
export function NoteByline({ note, locale, timeZone, avatarUrl, actions }: {
  readonly note: Pick<EditorNote, "userId" | "authorName"> & Partial<Pick<EditorNote, "createdAt">>;
  readonly locale: string; readonly timeZone: string; readonly avatarUrl?: string | undefined; readonly actions?: ComponentChildren;
}) {
  const date = note.createdAt ? new Date(note.createdAt) : null;
  return <div class="npe-notes__byline"><NoteAvatar userId={note.userId} name={note.authorName} url={avatarUrl} />
    <div class="npe-notes__author"><span>{note.authorName}</span>{date && <time dateTime={date.toISOString()}
      title={date.toLocaleString(locale, { dateStyle: "long", timeStyle: "short", timeZone })}>{humanDate(date, locale, timeZone)}</time>}</div>
    <div class="npe-notes__note-actions" onClick={event => event.stopPropagation()}>{actions}</div>
  </div>;
}
export function NoteBody({ note }: { readonly note: EditorNote }) {
  const content = useRef<HTMLDivElement>(null);
  const [expanded, setExpanded] = useState(false);
  const [overflow, setOverflow] = useState(false);
  useLayoutEffect(() => { setExpanded(false); }, [note.body]);
  useLayoutEffect(() => {
    const measure = () => { if (content.current && !expanded) setOverflow(content.current.scrollHeight > content.current.clientHeight); };
    measure(); const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(measure);
    if (content.current) observer?.observe(content.current);
    return () => observer?.disconnect();
  }, [note.body, expanded]);
  return <><div ref={content} class={`npe-notes__body${expanded ? "" : " is-collapsed"}${note.statusChange ? " npe-notes__status" : ""}`}>
    {note.statusChange && <span>{note.statusChange === "resolved" ? __("Notes.Resolved") : __("Notes.Reopened")}{note.body ? ": " : ""}</span>}
    <div dangerouslySetInnerHTML={{ __html: note.body }} />
  </div>{overflow && <Button variant="link" size="small" onClick={event => { event.stopPropagation(); setExpanded(!expanded); }}>{expanded ? __("Notes.ShowLess") : __("Notes.ShowMore")}</Button>}</>;
}
