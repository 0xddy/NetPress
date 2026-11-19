/**
 * 引用控件：属性里存目标的 ID，目标由 schema 的 to 给（content:{类型} / term:{分类法} / user）。
 * 一行 npe-pick 显示当前引用，点「选择」展开搜索框：打字防抖 250ms 请求列表，↑↓ 走、回车或点选中。
 * 没有 apiBase（编辑器单独跑）时退化成一个 ID 输入框。
 */
import { useEffect, useRef, useState } from "preact/hooks";
import { __, sprintf } from "../i18n.js";
import { Icon } from "../ui/icon.js";
import { describedBy, FieldFrame } from "./FieldFrame.js";
import type { RefControlProps } from "./types.js";

/** 防抖。 */
const DELAY = 250;

/** 一页取几条。 */
const PAGE_SIZE = 10;

/** 列表里的一项。 */
interface Found {
  readonly id: number;
  readonly label: string;
  readonly note?: string | undefined;
}

/** 目标：取哪个端点、画哪个图标。 */
interface Target {
  readonly path: string;
  readonly icon: string;
}

/** 把 schema 的 to 翻成端点。 */
function target(to: string): Target | null {
  if (to === "user" || to === "users") return { path: "/users", icon: "user" };
  const [kind, rest] = to.split(":", 2);
  if (kind === "content" && rest !== undefined && rest.length > 0) {
    return { path: `/content/${encodeURIComponent(rest)}`, icon: "posts" };
  }
  if (kind === "term" && rest !== undefined && rest.length > 0) {
    return { path: `/terms/${encodeURIComponent(rest)}`, icon: "tag" };
  }
  return null;
}

/** 响应里的一项变列表项：内容看 title / status，术语看 name，用户看 displayName。 */
function read(raw: unknown): Found | null {
  if (typeof raw !== "object" || raw === null) return null;
  const row = raw as Record<string, unknown>;
  const id = typeof row.id === "number" ? row.id : Number(row.id);
  if (!Number.isFinite(id)) return null;
  const label = [row.title, row.name, row.displayName, row.userName].find(
    (value): value is string => typeof value === "string" && value.length > 0,
  );
  const note = typeof row.status === "string" ? row.status : undefined;
  return { id: Math.trunc(id), label: label ?? `#${Math.trunc(id)}`, note };
}

/** 引用控件。 */
export function RefControl(props: RefControlProps) {
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState("");
  const [items, setItems] = useState<readonly Found[]>([]);
  const [active, setActive] = useState(0);
  const [state, setState] = useState<"idle" | "loading" | "failed">("idle");
  const search = useRef<HTMLInputElement>(null);
  const seq = useRef(0);

  const where = target(props.to);
  const base = props.apiBase;
  const live = base !== undefined && base.length > 0 && where !== null;
  const off = props.disabled === true;
  const fetcher: typeof fetch = props.fetcher ?? ((input, init) => fetch(input, init));

  // 开了就聚焦搜索框
  useEffect(() => {
    if (open) search.current?.focus();
  }, [open]);

  // 打字后防抖取列表（刚开时空串也取，给头十条）
  useEffect(() => {
    if (!open || !live || where === null || base === undefined) return undefined;
    const mine = ++seq.current;
    setState("loading");
    const timer = window.setTimeout(() => {
      const url = `${trim(base)}${where.path}?search=${encodeURIComponent(query)}&pageSize=${PAGE_SIZE}`;
      fetcher(url, { credentials: "same-origin", headers: { Accept: "application/json" } })
        .then(async (response) => {
          if (!response.ok) throw new Error(String(response.status));
          return (await response.json()) as unknown;
        })
        .then((body) => {
          if (mine !== seq.current) return;
          const rows = Array.isArray((body as { items?: unknown }).items)
            ? ((body as { items: readonly unknown[] }).items as readonly unknown[])
            : [];
          setItems(rows.map(read).filter((item): item is Found => item !== null));
          setActive(0);
          setState("idle");
        })
        .catch(() => {
          if (mine !== seq.current) return;
          setItems([]);
          setState("failed");
        });
    }, DELAY);
    return () => window.clearTimeout(timer);
  }, [open, query, live, base, where?.path]);

  // 没有宿主的 API：只能手填 ID
  if (!live) {
    return (
      <FieldFrame id={props.id} label={props.label} help={props.help}>
        <input
          class="np-input np-input--sm npe-num"
          id={props.id}
          type="number"
          min={1}
          value={props.value === null ? "" : String(props.value)}
          disabled={off}
          aria-label={sprintf(__("RefControl.ID"), props.label)}
          aria-describedby={describedBy(props.id, props.help)}
          onInput={(event) => {
            const text = event.currentTarget.value.trim();
            if (text.length === 0) {
              props.onChange(null);
              return;
            }
            const id = Number(text);
            if (Number.isFinite(id) && id > 0) props.onChange(Math.trunc(id));
          }}
        />
      </FieldFrame>
    );
  }

  const choose = (item: Found) => {
    props.onChange(item.id);
    setOpen(false);
    setQuery("");
  };

  const label =
    props.value === null
      ? __("MediaControl.NoneSelected")
      : props.title !== undefined && props.title.length > 0
        ? props.title
        : `#${props.value}`;

  return (
    <FieldFrame id={props.id} label={props.label} help={props.help} htmlFor={false}>
      <div class="npe-pick" id={props.id}>
        <span class="npe-pick__icon">
          <Icon name={where?.icon ?? "posts"} size={18} />
        </span>
        <span class="npe-pick__text">
          <span class="npe-pick__name">{label}</span>
        </span>
        <button
          type="button"
          class="np-btn np-btn--sm"
          disabled={off}
          aria-expanded={open ? "true" : "false"}
          onClick={() => setOpen(!open)}
        >
          {props.value === null ? __("MediaControl.Select") : __("MediaControl.Replace")}
        </button>
        {props.value !== null && (
          <button
            type="button"
            class="np-btn np-btn--sm np-btn--ghost"
            disabled={off}
            onClick={() => props.onChange(null)}
          >
            {__("RefControl.Clear")}
          </button>
        )}
      </div>
      {open && (
        <div class="npe-ref">
          <input
            ref={search}
            class="np-input np-input--sm"
            type="search"
            value={query}
            placeholder={__("Common.Search")}
            aria-label={sprintf(__("RefControl.Search"), props.label)}
            onInput={(event) => setQuery(event.currentTarget.value)}
            onKeyDown={(event) => {
              if (event.key === "ArrowDown") {
                event.preventDefault();
                setActive(items.length === 0 ? 0 : (active + 1) % items.length);
              } else if (event.key === "ArrowUp") {
                event.preventDefault();
                setActive(items.length === 0 ? 0 : (active - 1 + items.length) % items.length);
              } else if (event.key === "Enter") {
                event.preventDefault();
                const item = items[active];
                if (item) choose(item);
              } else if (event.key === "Escape") {
                event.preventDefault();
                setOpen(false);
              }
            }}
          />
          {state === "loading" && <span class="np-help">{__("RefControl.Searching")}</span>}
          {state === "failed" && (
            <span class="np-field-error">
              {__("RefControl.CouldNotLoadResultsTryAnotherSearch")}
            </span>
          )}
          {state === "idle" && items.length === 0 && (
            <span class="np-help">{__("RefControl.NoResults")}</span>
          )}
          {items.length > 0 && (
            <ul
              class="npe-ref__list"
              role="listbox"
              aria-label={sprintf(__("RefControl.ResultsFor"), props.label)}
            >
              {items.map((item, index) => (
                <li
                  key={item.id}
                  class={index === active ? "npe-ref__item is-active" : "npe-ref__item"}
                  role="option"
                  aria-selected={index === active ? "true" : "false"}
                  onMouseDown={(event) => {
                    event.preventDefault();
                    choose(item);
                  }}
                >
                  <span class="npe-ref__label">{item.label}</span>
                  {item.note !== undefined && <span class="npe-ref__note">{item.note}</span>}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </FieldFrame>
  );
}

/** 去掉基址末尾的斜杠。 */
function trim(base: string): string {
  return base.endsWith("/") ? base.slice(0, -1) : base;
}
