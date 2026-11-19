import { apiFetch } from "@netpress/editor-sdk";
import { avatarSize } from "../canvas/views/avatar-resize";
import { ImageDuotoneControl } from "../toolbar/ImageDuotoneControl";
/** 头像设置与样式使用独立标签；用户选择只改本区块。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import type { MountContext } from "../context";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { NumberControl, ToggleControl } from "./controls";
import { QuerySection } from "./query/QueryPanel";
import { SupportsPanels } from "./supports";
import "./NavigationQueryTitlePanel.css";

export function AvatarPanel({ store, node, definition, prefix, sidebar, announce, beforeAdvanced }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
  readonly prefix: string; readonly sidebar: boolean; readonly announce: (text: string) => void;
  readonly beforeAdvanced?: ComponentChildren;
}) {
  const [, refreshPreview] = useState(0);
  useEffect(() => {
    const view = store.canvas.view;
    const located = findById(view.state.doc, String(node.attrs.id));
    const root = located && view.nodeDOM(located.pos);
    if (!(root instanceof HTMLElement)) return;
    const observer = new MutationObserver(() => refreshPreview(value => value + 1));
    observer.observe(root, { childList: true, subtree: true });
    return () => observer.disconnect();
  }, [store, node]);
  const [tab, setTab] = useState("settings");
  const [hidden, setHidden] = useState<readonly string[]>([]);
  const view = store.canvas.view;
  const target = blockTarget(view.state);
  const located = findById(view.state.doc, String(node.attrs.id));
  const position = located && view.state.doc.resolve(located.pos);
  const marker = located && (view.nodeDOM(located.pos) as HTMLElement | null)?.querySelector('[data-np-avatar-kind="comment"]');
  const comment = !!marker || !!position && Array.from({ length: position.depth }, (_, i) => position.node(i + 1).type.name).includes("core_comment_template");
  const defaults = { size: 96, isLink: false, linkTarget: "_self", userId: undefined };
  const keys = ["size", "isLink", ...(node.attrs.isLink ? ["linkTarget"] : []), ...(!comment ? ["userId"] : [])] as (keyof typeof defaults)[];
  const labels = { size: __("Avatar.Size"), isLink: __("Avatar.LinkToProfile"), linkTarget: __("Avatar.OpenNewTab"), userId: __("Avatar.User") };
  const reset = comment ? { size: 96, isLink: false, linkTarget: "_self" } : defaults;
  const can = (names: readonly string[]) => {
    const view = store.canvas.view;
    return !view.isDestroyed && view.editable && findById(view.state.doc, String(node.attrs.id))?.node === node
      && blockTarget(view.state)?.node === node && names.every(name => name in node.attrs && !bindingsOf(node)[name]);
  };
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (!can(Object.keys(patch)) || Object.entries(patch).every(([key, value]) => JSON.stringify(value) === JSON.stringify(node.attrs[key]))) return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, tr => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  return <>
    <div class="npe-navigation-query-tabs" role="tablist" aria-label={definition.title}>
      {["settings", "styles"].map(value => <button type="button" key={value} role="tab" id={`${prefix}-tab-${value}`}
        aria-selected={tab === value} aria-controls={`${prefix}-${value}`} tabIndex={tab === value ? 0 : -1}
        onClick={() => setTab(value)} onKeyDown={event => {
          if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
          event.preventDefault();
          const next = event.key === "Home" ? "settings" : event.key === "End" ? "styles" : value === "settings" ? "styles" : "settings";
          setTab(next); document.getElementById(`${prefix}-tab-${next}`)?.focus();
        }}><WpIcon name={value === "settings" ? "cog" : "styles"} /><span class="np-sr">{__(value === "settings" ? "Cover.Settings" : "Cover.Styles")}</span></button>)}
    </div>
    <div role="tabpanel" id={`${prefix}-${tab}`} aria-labelledby={`${prefix}-tab-${tab}`}>
      {tab === "settings" && <QuerySection title={__("Cover.Settings")} menu={[
        { items: keys.map(key => ({ id: key, label: labels[key], checked: !hidden.includes(key), disabled: !can([key]),
          shortcut: node.attrs[key] !== defaults[key] ? __("Common.Reset") : undefined,
          onSelect: () => { if (!hidden.includes(key)) change({ [key]: defaults[key] }); setHidden(hidden.includes(key) ? hidden.filter(item => item !== key) : [...hidden, key]); } })) },
        { items: [{ id: "reset-all", label: __("GallerySettings.ResetAll"), disabled: !can(Object.keys(reset)), onSelect: () => change(reset) }] },
      ]}>
        {!hidden.includes("size") && <>
          <label for={`${prefix}-range`}>{labels.size}</label>
          <input id={`${prefix}-range`} type="range" min="24" max="240" value={avatarSize(node.attrs.size)} disabled={!can(["size"])} onInput={event => change({ size: avatarSize(event.currentTarget.value) })} />
          <NumberControl id={`${prefix}-size`} label={labels.size} value={avatarSize(node.attrs.size)} min={24} max={240} step={1} disabled={!can(["size"])} onChange={value => change({ size: avatarSize(value) })} />
        </>}
        {!hidden.includes("isLink") && <ToggleControl id={`${prefix}-isLink`} label={labels.isLink} value={!!node.attrs.isLink} disabled={!can(["isLink"])} onChange={isLink => change({ isLink })} />}
        {node.attrs.isLink && !hidden.includes("linkTarget") && <ToggleControl id={`${prefix}-linkTarget`} label={labels.linkTarget} value={node.attrs.linkTarget === "_blank"} disabled={!can(["linkTarget"])} onChange={value => change({ linkTarget: value ? "_blank" : "_self" })} />}
        {!comment && !hidden.includes("userId") && <AvatarUser store={store} node={node} prefix={prefix} disabled={!can(["userId"])} onChange={userId => change({ userId })} />}

      </QuerySection>}
      {tab === "styles" && target && <ImageDuotoneControl props={{ store, target, definition, announce, openLink: () => {},
        can: command => view.editable && command(view.state), run: command => { if (view.editable) command(view.state, view.dispatch); } }} />}
      <SupportsPanels store={store} node={node} definition={definition} palette={store.palette} prefix={prefix} sidebar={sidebar}
        section={tab === "settings" ? "advanced" : "styles"} announce={announce} beforeAdvanced={beforeAdvanced}
        onChange={(name, value) => change({ [name]: value })} onChangeMany={change} />
    </div>
  </>;
}

/** 只请求公开作者名称；取消过期搜索，保持未知 ID。 */
function AvatarUser({ store, node, prefix, disabled, onChange }: {
  readonly store: EditorStore; readonly node: Node; readonly prefix: string; readonly disabled: boolean;
  readonly onChange: (id: number | undefined) => void;
}) {
  const value = typeof node.attrs.userId === "number" ? node.attrs.userId : undefined;
  const located = findById(store.canvas.view.state.doc, String(node.attrs.id));
  const marker = located && (store.canvas.view.nodeDOM(located.pos) as HTMLElement | null)?.querySelector<HTMLElement>("[data-np-avatar-name]");
  const initialLabel = marker && marker.dataset.npAvatarUser === String(value) ? marker.dataset.npAvatarName : undefined;
  return <AuthorCombobox context={store.context} prefix={prefix} label={__("Avatar.User")} help={__("Avatar.UserHelp")}
    value={value} initialLabel={initialLabel} disabled={disabled} clearable onChange={onChange} />;
}

/** 复用可搜索的作者选项；头像可以清空，文章始终选中一位作者。 */
export function AuthorCombobox({ context, prefix, label, help, value, initialLabel, disabled, clearable, onChange }: {
  readonly context: MountContext | null; readonly prefix: string; readonly label: string;
  readonly help?: string; readonly value: number | undefined; readonly initialLabel: string | undefined;
  readonly disabled?: boolean; readonly clearable?: boolean;
  readonly onChange: (id: number | undefined) => void;
}) {
  const [query, setQuery] = useState("");
  const [open, setOpen] = useState(false);
  const [items, setItems] = useState<readonly { id: number; name: string }[]>([]);
  const [failed, setFailed] = useState(false);
  const [retry, setRetry] = useState(0);
  const [loading, setLoading] = useState(false);
  const [active, setActive] = useState(0);
  const [known, setKnown] = useState<Record<number, string>>({});
  const selectedName = value === undefined ? "" : known[value] ?? initialLabel ?? String(value);
  useEffect(() => {
    if (!open || !context || disabled) return;
    const controller = new AbortController();
    setItems([]); setLoading(true); setFailed(false); setActive(0);
    const timer = window.setTimeout(() => {
      void apiFetch<{ items: { id: number; name: string }[] }>(context,
        `${context.apiBase.replace(/\/+$/, "")}/users/authors?search=${encodeURIComponent(query)}&page=1&pageSize=100`, { signal: controller.signal })
        .then(page => { if (!controller.signal.aborted) { setItems(page.items); setKnown(previous => ({ ...previous, ...Object.fromEntries(page.items.map(item => [item.id, item.name])) })); } })
        .catch(() => { if (!controller.signal.aborted) setFailed(true); })
        .finally(() => { if (!controller.signal.aborted) setLoading(false); });
    }, 300);
    return () => { clearTimeout(timer); controller.abort(); };
  }, [context, query, open, disabled, retry]);
  const choose = (id: number | undefined) => { if (!disabled) { onChange(id); setOpen(false); setQuery(""); } };
  return <div class="npe-avatar-user">
    <label for={`${prefix}-userId`}>{label}</label>
    <input id={`${prefix}-userId`} role="combobox" autoComplete="off" value={open ? query : selectedName} disabled={disabled}
      aria-expanded={open && !disabled} aria-controls={`${prefix}-users`} aria-autocomplete="list" aria-describedby={help ? `${prefix}-user-help` : undefined}
      aria-activedescendant={open && items[active] ? `${prefix}-user-${active}` : undefined}
      onFocus={() => { setQuery(""); setOpen(true); }}
      onInput={event => { setQuery(event.currentTarget.value); setOpen(true); }}
      onBlur={event => { if (!event.currentTarget.parentElement?.contains(event.relatedTarget as globalThis.Node | null)) setOpen(false); }}
      onKeyDown={event => {
        if (event.key === "Escape") { setOpen(false); return; }
        if (event.key === "ArrowDown" || event.key === "ArrowUp") { event.preventDefault(); setOpen(true); setActive(Math.max(0, Math.min(items.length - 1, active + (event.key === "ArrowDown" ? 1 : -1)))); }
        if (event.key === "Enter" && open && items[active]) { event.preventDefault(); choose(items[active]!.id); }
      }} />
    {clearable && value !== undefined && <button type="button" disabled={disabled} aria-label={__("RefControl.Clear")} onClick={() => choose(undefined)}>×</button>}
    {help && <p id={`${prefix}-user-help`}>{help}</p>}
    {open && !disabled && <div id={`${prefix}-users`} role="listbox" aria-label={label} aria-busy={loading}>
      {items.map((item, index) => <button type="button" role="option" id={`${prefix}-user-${index}`} key={item.id} aria-selected={value === item.id}
        onMouseDown={event => event.preventDefault()} onClick={() => choose(item.id)}>{item.name}</button>)}
      {failed && <button type="button" onClick={() => setRetry(value => value + 1)}>{__("Preview.Retry")}</button>}
    </div>}
  </div>;
}
