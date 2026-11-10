import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import { __, apiFetch, sprintf, WpIcon } from "@netpress/editor-sdk";
import type { MountContext } from "../../context";
import "./query-terms.css";

export interface QueryTermSelection {
  readonly ids: readonly number[];
  readonly slugs: readonly string[];
}

interface Term {
  readonly id: number;
  readonly name: string;
  readonly slug: string;
  readonly parentId: number | null;
}

interface Token {
  readonly key: string;
  readonly name: string;
  readonly id?: number;
  readonly slug?: string;
}

interface QueryPickerProps {
  readonly context: MountContext | undefined;
  readonly id: string;
  readonly label: string;
}

/** 循环查询的现有术语多选；解析名称只更新界面，用户增删才写回筛选值。 */
export function QueryTermPicker(props: QueryPickerProps & {
  readonly taxonomy: string;
  readonly value: QueryTermSelection;
  readonly unavailable?: QueryTermSelection;
  readonly onChange: (value: QueryTermSelection) => void;
}) {
  return <QueryReferencePicker {...props} resource="terms" />;
}

/** 作者沿用原生令牌多选交互，名称解析不修改文档。 */
export function QueryAuthorPicker(props: QueryPickerProps & {
  readonly value: readonly number[];
  readonly onChange: (value: readonly number[]) => void;
}) {
  return <QueryReferencePicker {...props} resource="users" taxonomy=""
    value={{ ids: props.value, slugs: [] }} onChange={(value) => props.onChange(value.ids)} />;
}

/** 父级候选来自当前查询的内容类型，和作者使用相同的可移除令牌。 */
export function QueryParentPicker(props: QueryPickerProps & {
  readonly postType: string;
  readonly value: readonly number[];
  readonly onChange: (value: readonly number[]) => void;
}) {
  return <QueryReferencePicker {...props} resource="content" taxonomy={props.postType}
    value={{ ids: props.value, slugs: [] }} onChange={(value) => props.onChange(value.ids)} />;
}

/** 可选文章形式来自主题；令牌保存 slug，名称只用于查找和显示。 */
export function QueryFormatPicker(props: Omit<QueryPickerProps, "context"> & {
  readonly options: readonly { readonly value: string; readonly label: string }[];
  readonly value: readonly string[];
  readonly onChange: (value: readonly string[]) => void;
}) {
  const choices = props.options.map(({ value, label }, index) => ({
    id: index + 1, name: label, slug: value, parentId: null,
  }));
  return <QueryReferencePicker {...props} context={undefined} resource="formats" taxonomy="" choices={choices}
    value={{ ids: [], slugs: props.value }} onChange={(value) => props.onChange(value.slugs)} />;
}

function QueryReferencePicker({
  context, taxonomy, id, label, value, unavailable, onChange, resource, choices,
}: QueryPickerProps & {
  readonly resource: "terms" | "users" | "content" | "formats";
  readonly taxonomy: string;
  readonly choices?: readonly Term[];
  readonly value: QueryTermSelection;
  readonly unavailable?: QueryTermSelection;
  readonly onChange: (value: QueryTermSelection) => void;
}) {
  // 调用方每次渲染都会构造数组，以序列为依赖避免重新解析和请求循环。
  const idsKey = JSON.stringify(value.ids);
  const slugsKey = JSON.stringify(value.slugs);
  const ids = useMemo(() => [...new Set(value.ids)], [idsKey]);
  const slugs = useMemo(() => [...new Set(value.slugs)], [slugsKey]);
  const typed = resource === "terms" || resource === "content";
  const base = `${context?.apiBase.replace(/\/$/u, "")}/${resource}${typed ? `/${encodeURIComponent(taxonomy)}` : ""}`;
  const read = (row: Term & { displayName?: string; userName?: string; title?: string }): Term =>
    resource === "terms" ? row : {
      id: row.id, name: row.title || row.displayName || row.userName || row.name || `#${row.id}`,
      slug: "", parentId: null,
    };
  const [names, setNames] = useState<{ base: string; terms: readonly Term[] }>({ base, terms: [] });
  const [query, setQuery] = useState("");
  const [open, setOpen] = useState(false);
  const [activeId, setActiveId] = useState<number | null>(null);
  const [result, setResult] = useState<{
    key: string;
    terms: readonly Term[];
    failed: boolean;
  }>();
  const input = useRef<HTMLInputElement>(null);
  const composing = useRef(false);
  const searchRequest = useRef<AbortController | undefined>(undefined);
  const searchKey = JSON.stringify([base, query.trim()]);
  const listId = `${id}-suggestions`;

  useEffect(() => {
    setQuery("");
    setOpen(false);
    setActiveId(null);
  }, [context, taxonomy, resource]);

  useEffect(() => {
    if (!context) return;
    const controller = new AbortController();
    const options = { signal: controller.signal };
    const requests: Promise<readonly Term[]>[] = ids.map((termId) =>
      apiFetch<Term>(context, `${base}/${termId}`, options).then((term) => [read(term)]),
    );
    if (slugs.length > 0)
      requests.push(
        apiFetch<{ items: readonly Term[] }>(
          context,
          `${base}?slug=${encodeURIComponent(slugs.join(","))}&pageSize=${Math.max(20, slugs.length)}`,
          options,
        ).then((page) => page.items),
      );
    void Promise.allSettled(requests).then((responses) => {
      if (controller.signal.aborted) return;
      const found = responses.flatMap((response) =>
        response.status === "fulfilled" ? response.value : [],
      );
      setNames((previous) => ({
        base,
        terms: [
          ...new Map(
            [...(previous.base === base ? previous.terms : []), ...found].map((term) => [
              term.id,
              term,
            ]),
          ).values(),
        ],
      }));
    });
    return () => controller.abort();
  }, [context, base, ids, slugs]);

  useEffect(() => {
    setResult(undefined);
    if (!context || !open) return;
    const controller = new AbortController();
    searchRequest.current = controller;
    const timer = window.setTimeout(() => {
      void apiFetch<{ items: readonly Term[] }>(
        context,
        `${base}${resource === "users" ? "/authors" : ""}?search=${encodeURIComponent(query.trim())}&pageSize=20`,
        { signal: controller.signal },
      )
        .then((page) => {
          if (!controller.signal.aborted)
            setResult({ key: searchKey, terms: page.items.map(read), failed: false });
        })
        .catch(() => {
          if (!controller.signal.aborted) setResult({ key: searchKey, terms: [], failed: true });
        });
    }, 300);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [context, base, open, query, searchKey]);

  const currentResult = choices ? {
    terms: choices.filter((item) => item.name.toLocaleLowerCase().includes(query.trim().toLocaleLowerCase())),
    failed: false,
  } : result?.key === searchKey ? result : undefined;
  const known = new Map(
    [...(choices ?? (names.base === base ? names.terms : [])), ...(currentResult?.terms ?? [])].map((term) => [
      term.id,
      term,
    ]),
  );
  const bySlug = new Map([...known.values()].map((term) => [term.slug, term]));
  const tokens: Token[] = ids.map((termId) => ({
    key: `id-${termId}`,
    id: termId,
    name: known.get(termId)?.name ?? (resource === "terms" ? sprintf(__("QueryTermPicker.Label"), termId) : `#${termId}`),
  }));
  for (const slug of slugs) {
    const term = bySlug.get(slug);
    if (term && resource !== "formats") {
      if (!tokens.some((token) => token.id === term.id))
        tokens.push({ key: `id-${term.id}`, id: term.id, name: term.name });
    } else tokens.push({ key: `slug-${slug}`, slug, name: term?.name ?? slug });
  }
  const candidates = [
    ...new Map((currentResult?.terms ?? []).map((term) => [term.id, term])).values(),
  ].filter(
    (term) =>
      !tokens.some((token) => token.id === term.id || token.slug === term.slug) &&
      !unavailable?.ids.includes(term.id) &&
      !unavailable?.slugs.includes(term.slug),
  );
  const active = candidates.find((term) => term.id === activeId);
  const expanded = open && (context !== undefined || choices !== undefined);

  const close = () => {
    searchRequest.current?.abort();
    setOpen(false);
    setActiveId(null);
  };
  const change = (next: readonly Token[]) => {
    onChange({
      ids: next.flatMap((token) => (token.id === undefined ? [] : [token.id])),
      slugs: next.flatMap((token) => (token.slug === undefined ? [] : [token.slug])),
    });
  };
  const add = (term: Term) => {
    setNames({ base, terms: [...known.values()] });
    const token = resource === "formats"
      ? { key: `slug-${term.slug}`, slug: term.slug, name: term.name }
      : { key: `id-${term.id}`, id: term.id, name: term.name };
    change([...tokens, token]);
    setQuery("");
    setActiveId(null);
    input.current?.focus();
  };
  const remove = (token: Token) => {
    change(tokens.filter((item) => item.key !== token.key));
    input.current?.focus();
  };
  const onKeyDown = (event: KeyboardEvent) => {
    if (composing.current || event.isComposing || event.keyCode === 229) return;
    if (event.key === "Escape") {
      event.preventDefault();
      event.stopPropagation();
      close();
    } else if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      setOpen(true);
      const index = candidates.findIndex((term) => term.id === activeId);
      const next =
        event.key === "ArrowDown"
          ? (index + 1) % candidates.length
          : (index <= 0 ? candidates.length : index) - 1;
      setActiveId(candidates[next]?.id ?? null);
    } else if (event.key === "Enter" && !context && resource === "users" && /^[1-9]\d*$/u.test(query)) {
      const id = Number(query);
      if (Number.isSafeInteger(id) && !tokens.some((token) => token.id === id)) {
        event.preventDefault();
        add({ id, name: `#${id}`, slug: "", parentId: null });
      }
    } else if (event.key === "Enter" && expanded) {
      event.preventDefault();
      const term = active ?? candidates[0];
      if (term) add(term);
    } else if (event.key === "Backspace" && query === "" && tokens.length > 0) {
      event.preventDefault();
      remove(tokens[tokens.length - 1]!);
    }
  };

  return (
    <div class="npe-query-terms">
      <label class="npe-query-terms__label" for={id}>
        {label}
      </label>
      <div
        class="npe-query-terms__box"
        onFocusOut={(event) => {
          if (!event.currentTarget.contains(event.relatedTarget as Node | null)) close();
        }}
      >
        <div class="npe-query-terms__entry" onClick={() => input.current?.focus()}>
          {tokens.map((token, index) => (
            <span class="npe-query-terms__token" key={token.key}>
              <span class="npe-query-terms__name" id={`${id}-token-${index}`}>
                <span class="npe-sb-visually-hidden">
                  {sprintf(__("QueryTermPicker.Of"), token.name, index + 1, tokens.length)}
                </span>
                <span aria-hidden="true">{token.name}</span>
              </span>
              <button
                type="button"
                class="npe-query-terms__remove"
                aria-label={__("QueryTermPicker.RemoveItem")}
                aria-describedby={`${id}-token-${index}`}
                onClick={() => remove(token)}
              >
                <WpIcon name="close-small" size={24} />
              </button>
            </span>
          ))}
          <input
            ref={input}
            id={id}
            type="text"
            class="npe-query-terms__input"
            role="combobox"
            autoComplete="off"
            aria-autocomplete="list"
            aria-expanded={expanded}
            aria-controls={expanded ? listId : undefined}
            aria-activedescendant={expanded && active ? `${listId}-${active.id}` : undefined}
            value={query}
            onFocus={() => setOpen(true)}
            onInput={(event) => {
              if (event.currentTarget.value !== query) searchRequest.current?.abort();
              setQuery(event.currentTarget.value);
              setActiveId(null);
              setOpen(true);
            }}
            onCompositionStart={() => {
              composing.current = true;
            }}
            onCompositionEnd={() => {
              composing.current = false;
            }}
            onKeyDown={onKeyDown}
          />
        </div>
        {expanded && (
          <>
            <ul
              class="npe-query-terms__suggestions"
              id={listId}
              role="listbox"
              aria-label={label}
              aria-busy={!currentResult}
            >
              {candidates.map((term) => (
                <li
                  key={term.id}
                  id={`${listId}-${term.id}`}
                  class="npe-query-terms__option"
                  role="option"
                  aria-selected={active?.id === term.id}
                  onMouseDown={(event) => event.preventDefault()}
                  onMouseMove={() => setActiveId(term.id)}
                  onClick={() => add(term)}
                >
                  <TermName name={term.name} query={query.trim()} />
                </li>
              ))}
            </ul>
            {candidates.length === 0 && (
              <div class="npe-query-terms__status" role="status">
                {!currentResult
                  ? __("Linkoptions.Loading")
                  : currentResult.failed
                    ? __("QueryTermPicker.UnableToLoadItems")
                    : __("QueryTermPicker.NoItemsFound")}
              </div>
            )}
          </>
        )}
      </div>
    </div>
  );
}

/** 候选名称保留完整可访问名称，仅把命中的文字加粗。 */
function TermName({ name, query }: { readonly name: string; readonly query: string }) {
  const at = query ? name.toLocaleLowerCase().indexOf(query.toLocaleLowerCase()) : -1;
  return at < 0 ? (
    name
  ) : (
    <span aria-label={name}>
      {name.slice(0, at)}
      <strong>{name.slice(at, at + query.length)}</strong>
      {name.slice(at + query.length)}
    </span>
  );
}
