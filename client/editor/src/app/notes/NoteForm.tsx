import { __ } from "@netpress/editor-sdk";
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../components/Button";
import { safeAddress } from "../../canvas/figure-html";
import { NoteAvatar } from "./NoteCard";
import type { NoteMention } from "./service";

/** 原生受限富文本、主键加回车提交及用户提及；失败保留当前输入。 */
export function NoteForm({ initial = "", label, busy, submit, cancel, autoFocus = true, mentions, placeholder = __("Notes.AddPlaceholder") }: {
  readonly placeholder?: string; readonly initial?: string; readonly label: string; readonly busy: boolean; readonly autoFocus?: boolean;
  readonly submit: (body: string) => Promise<boolean>; readonly cancel: () => void;
  readonly mentions: (search: string) => Promise<readonly NoteMention[]>;
}) {
  const listId = useId();
  const input = useRef<HTMLDivElement>(null);
  const [empty, setEmpty] = useState(!initial);
  const [changed, setChanged] = useState(!initial);
  const [query, setQuery] = useState<string | null>(null);
  const [options, setOptions] = useState<readonly NoteMention[]>([]);
  const [option, setOption] = useState(0);
  const mentionRange = useRef<Range | null>(null);
  const formatRange = useRef<Range | null>(null);
  const [formatting, setFormatting] = useState(false);
  const [linkOpen, setLinkOpen] = useState(false);
  const [link, setLink] = useState("");
  const generation = useRef(0);
  const latestMentions = useRef(mentions); latestMentions.current = mentions;
  const sync = () => {
    setEmpty(!input.current?.textContent?.trim()); setChanged(input.current?.innerHTML !== initial);
    const selection = document.getSelection(); const node = selection?.focusNode;
    if (node instanceof Text && selection?.isCollapsed && input.current?.contains(node)) {
      const text = node.data.slice(0, selection.focusOffset);
      const match = /(?:^|\s)@([^@\s]{0,50})$/.exec(text);
      if (match) {
        const range = document.createRange(); range.setStart(node, selection.focusOffset - match[1]!.length - 1); range.setEnd(node, selection.focusOffset);
        mentionRange.current = range; setQuery(match[1]!); return;
      }
    }
    setQuery(null);
  };
  useLayoutEffect(() => { if (input.current) { input.current.innerHTML = initial; if (autoFocus) input.current.focus(); } }, [initial, autoFocus]);
  useLayoutEffect(() => {
    const selection = () => {
      const current = document.getSelection();
      const inside = !!(current?.rangeCount && input.current?.contains(current.anchorNode) && input.current?.contains(current.focusNode));
      setFormatting(inside && !current!.isCollapsed);
      if (inside) formatRange.current = current!.getRangeAt(0).cloneRange();
    };
    document.addEventListener("selectionchange", selection);
    return () => { generation.current++; document.removeEventListener("selectionchange", selection); };
  }, []);
  useLayoutEffect(() => {
    const request = ++generation.current; setOptions([]); setOption(0);
    if (query === null) return;
    void latestMentions.current(query).then(items => { if (request === generation.current) setOptions(items); }).catch(() => { if (request === generation.current) setOptions([]); });
  }, [query]);
  const insertMention = (person: NoteMention) => {
    const range = mentionRange.current;
    if (!range || !input.current?.contains(range.commonAncestorContainer)) return;
    range.deleteContents(); const span = document.createElement("span"); span.className = `wp-note-mention user-${person.id}`; span.textContent = `@${person.name}`;
    const space = document.createTextNode(" "); range.insertNode(space); range.insertNode(span); range.setStartAfter(space); range.collapse(true);
    const selection = document.getSelection(); selection?.removeAllRanges(); selection?.addRange(range); input.current.focus();
    setQuery(null); sync();
  };
  const restore = () => {
    if (!formatRange.current || !input.current?.contains(formatRange.current.commonAncestorContainer)) return null;
    const selection = document.getSelection(); selection?.removeAllRanges(); selection?.addRange(formatRange.current); input.current.focus(); return formatRange.current;
  };
  const format = (command: "bold" | "italic" | "code" | "link") => {
    const range = restore(); if (!range) return;
    if (command === "link") { setLinkOpen(true); return; }
    if (command === "code") { const code = document.createElement("code"); code.append(range.extractContents()); range.insertNode(code); range.selectNodeContents(code); }
    else document.execCommand(command);
    sync();
  };
  const send = () => {
    const body = input.current?.innerHTML ?? "";
    if (!empty && changed && !busy) void submit(body).then(saved => {
      if (saved && input.current && input.current.innerHTML === body) { input.current.innerHTML = ""; setEmpty(true); setChanged(false); }
    });
  };
  return <form class="npe-notes__form" onClick={event => event.stopPropagation()} onSubmit={event => { event.preventDefault(); send(); }} onKeyDown={event => {
    if ((event.ctrlKey || event.metaKey) && event.key === "Enter") { event.preventDefault(); event.stopPropagation(); send(); return; }
    if (query !== null && options.length) {
      if (event.key === "ArrowDown" || event.key === "ArrowUp") { event.preventDefault(); setOption((option + (event.key === "ArrowDown" ? 1 : -1) + options.length) % options.length); return; }
      if (event.key === "Enter" || event.key === "Tab") { event.preventDefault(); insertMention(options[option]!); return; }
      if (event.key === "Escape") { event.preventDefault(); event.stopPropagation(); setQuery(null); return; }
    }
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") { event.preventDefault(); format("link"); return; }
    if (event.key === "Escape") { event.preventDefault(); event.stopPropagation(); if (!busy) cancel(); }
  }}>
    {formatting && <div class="npe-notes__formats" role="toolbar" aria-label={__("Notes.Formatting")} onMouseDown={event => event.preventDefault()}>
      <Button icon="format-bold" label={__("Notes.Bold")} size="small" disabled={busy} onClick={() => format("bold")} />
      <Button icon="format-italic" label={__("Notes.Italic")} size="small" disabled={busy} onClick={() => format("italic")} />
      <Button icon="link" label={__("Notes.Link")} size="small" disabled={busy} onClick={() => format("link")} />
      <Button icon="code" label={__("Notes.Code")} size="small" disabled={busy} onClick={() => format("code")} />
    </div>}
    {linkOpen && <div class="npe-notes__link"><input aria-label={__("Notes.Link")} type="url" value={link} onInput={event => setLink(event.currentTarget.value)} />
      <Button disabled={busy || !safeAddress(link, true)} onClick={() => { if (restore()) { document.execCommand("createLink", false, link); sync(); } setLinkOpen(false); }}>{__("Notes.ApplyLink")}</Button>
      <Button onClick={() => setLinkOpen(false)}>{__("Common.Cancel")}</Button></div>}
    <div ref={input} class={empty ? "is-empty" : undefined} data-placeholder={placeholder} role="textbox" aria-label={label} aria-multiline="true" aria-autocomplete="list" aria-controls={options.length ? listId : undefined} aria-activedescendant={options.length ? `${listId}-${option}` : undefined} aria-expanded={query !== null && !!options.length}
      contentEditable={!busy} tabIndex={0} onInput={sync} onPaste={event => {
        const html = event.clipboardData?.getData("text/html"); if (!html) return;
        event.preventDefault(); const template = document.createElement("template"); template.innerHTML = html;
        for (const danger of template.content.querySelectorAll("script,style,noscript")) danger.remove();
        for (const node of [...template.content.querySelectorAll("*")].reverse()) {
          if (!["STRONG", "B", "EM", "I", "A", "CODE", "BR", "P"].includes(node.tagName)) { node.replaceWith(...node.childNodes); continue; }
          for (const attribute of [...node.attributes]) if (!(node.tagName === "A" && attribute.name === "href" && safeAddress(attribute.value, true))) node.removeAttribute(attribute.name);
        }
        document.execCommand("insertHTML", false, template.innerHTML); sync();
      }} />
    {query !== null && options.length > 0 && <div id={listId} class="npe-notes__mentions" role="listbox" aria-label={__("Notes.Mentions")}>{options.map((person, index) =>
      <button type="button" disabled={busy} id={`${listId}-${index}`} key={person.id} role="option" aria-selected={index === option} onMouseDown={event => event.preventDefault()} onClick={() => insertMention(person)}>
        <NoteAvatar small userId={person.id} name={person.name} url={person.avatarUrl ?? undefined} />{person.name}<span>@{person.slug}</span>
      </button>)}</div>}
    <div class="npe-notes__actions"><Button type="button" size="compact" disabled={busy} onClick={cancel}>{__("Common.Cancel")}</Button>
      <Button type="submit" size="compact" variant="primary" disabled={empty || !changed || busy} busy={busy}>{label}</Button></div>
  </form>;
}
