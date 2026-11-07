/**
 * 分类法面板（照 WordPress 的 HierarchicalTermSelector / FlatTermSelector）：
 * 分层的是一列勾选框加「添加分类」表单；平铺的是标记输入（打字出候选、逗号或回车成一个标记）加「最常用」。
 * 选中的术语记在 `post.terms[分类法]`，改了就 `app.post.edit({ terms })`。
 */
import { useEffect, useId, useMemo, useRef, useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { Button } from "../../components/Button";
import { useUi } from "../../ui";
import { PanelBody } from "../../components/PanelBody";
import { useApp, usePost } from "../../services";
import type { TaxonomyInfo, TermOption } from "../../data";
import { CheckboxControl, SelectControl, TextControl } from "../controls/controls";
import { createTerm, mostUsedTerms, searchTerms, termsByIds, type Term } from "./terms";
import "./post.css";

/** 搜索的防抖（同 WP 的 250ms）。 */
const DELAY = 250;

/** 选中的术语 ID。 */
function selectedOf(
  terms: Readonly<Record<string, readonly number[]>>,
  taxonomy: string,
): readonly number[] {
  return terms[taxonomy] ?? [];
}

/** 全部分类法面板。 */
export function TaxonomyPanels() {
  const app = useApp();
  const { inactivePanels } = useUi(app.ui);
  return (
    <>
      {app.data.taxonomies.filter(taxonomy => !inactivePanels.includes(`taxonomy-panel-${taxonomy.name}`)).map((taxonomy) => (
        <PanelBody key={taxonomy.name} title={taxonomy.label} class={taxonomy.hierarchical ? "npe-post-taxonomy--hierarchical" : undefined}>
          {taxonomy.hierarchical ? (
            <HierarchicalTerms taxonomy={taxonomy} />
          ) : (
            <FlatTerms taxonomy={taxonomy} />
          )}
        </PanelBody>
      ))}
    </>
  );
}

/** 把术语按父子排成一棵树的顺序（带层数）。 */
export function termTree(
  terms: readonly TermOption[],
): readonly { readonly term: TermOption; readonly depth: number }[] {
  const byParent = new Map<number | null, TermOption[]>();
  for (const term of terms) {
    const key = term.parentId ?? null;
    const list = byParent.get(key);
    if (list) list.push(term);
    else byParent.set(key, [term]);
  }
  const known = new Set(terms.map((term) => term.id));
  const rows: { term: TermOption; depth: number }[] = [];
  const walk = (parent: number | null, depth: number) => {
    for (const term of byParent.get(parent) ?? []) {
      rows.push({ term, depth });
      walk(term.id, depth + 1);
    }
  };
  walk(null, 0);
  // 父级不在这一批里的（权限、分页）当顶层接在后面
  for (const term of terms) {
    if (term.parentId !== null && !known.has(term.parentId)) rows.push({ term, depth: 0 });
  }
  return rows;
}

/** 分层分类法：勾选列表 + 新建表单。 */
export function HierarchicalTerms({ taxonomy }: { readonly taxonomy: TaxonomyInfo }) {
  const app = useApp();
  // 订阅：改了选中项要重画
  usePost(app.post);
  const [terms, setTerms] = useState<readonly TermOption[]>(taxonomy.terms ?? []);
  const [filter, setFilter] = useState("");
  const [adding, setAdding] = useState(false);
  const [name, setName] = useState("");
  const [parent, setParent] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const current = selectedOf(app.post.current().terms, taxonomy.name);
  const rows = useMemo(() => termTree(terms), [terms]);
  const shown = filter
    ? rows.filter((row) => row.term.name.toLowerCase().includes(filter.toLowerCase()))
    : rows;

  const toggle = (id: number, checked: boolean) => {
    const next = checked ? [...current, id] : current.filter((value) => value !== id);
    app.post.edit({ terms: { ...app.post.current().terms, [taxonomy.name]: next } });
  };

  const submit = (event: Event) => {
    event.preventDefault();
    const typed = name.trim();
    if (typed.length === 0 || busy) return;
    setBusy(true);
    setError(null);
    void createTerm(app.context, taxonomy.name, typed, parent === "" ? null : Number(parent))
      .then((created) => {
        if (!created) return;
        setTerms([...terms, { id: created.id, name: created.name, parentId: created.parentId }]);
        app.post.edit({
          terms: {
            ...app.post.current().terms,
            [taxonomy.name]: [...selectedOf(app.post.current().terms, taxonomy.name), created.id],
          },
        });
        app.announce(sprintf(__("Taxonomies.Added"), taxonomy.itemLabel, created.name));
        setName("");
        setParent("");
        setAdding(false);
      })
      .catch((reason: unknown) =>
        setError(reason instanceof Error ? reason.message : __("Taxonomies.CouldNotAdd")),
      )
      .finally(() => setBusy(false));
  };

  return (
    <div class="npe-terms">
      {rows.length > 8 && (
        <TextControl
          class="npe-terms__search"
          label={sprintf(__("RefControl.Search"), taxonomy.label)}
          hideLabel
          placeholder={sprintf(__("RefControl.Search"), taxonomy.label)}
          value={filter}
          onChange={setFilter}
        />
      )}
      <div class="npe-terms__list" role="group" aria-label={taxonomy.label}>
        {shown.length === 0 && (
          <p class="npe-sb-help">{sprintf(__("Taxonomies.NoYet"), taxonomy.itemLabel)}</p>
        )}
        {shown.map((row) => (
          <div
            class="npe-terms__item"
            key={row.term.id}
            style={{ paddingLeft: `${row.depth * 16}px` }}
          >
            <CheckboxControl
              label={row.term.name}
              checked={current.includes(row.term.id)}
              onChange={(checked) => toggle(row.term.id, checked)}
            />
          </div>
        ))}
      </div>
      {taxonomy.canCreate && (
        <>
          <div>
            <Button
              variant="link"
              aria-expanded={adding}
              onClick={() => setAdding((open) => !open)}
            >
              {sprintf(__("Taxonomies.Add"), taxonomy.itemLabel)}
            </Button>
          </div>
          {adding && (
            <form class="npe-terms__form" onSubmit={submit}>
              <TextControl
                label={sprintf(__("Taxonomies.NewName"), taxonomy.itemLabel)}
                value={name}
                onChange={setName}
              />
              {terms.length > 0 && (
                <SelectControl
                  label={sprintf(__("Taxonomies.ParentLabel"), taxonomy.itemLabel)}
                  value={parent}
                  options={[
                    { value: "", label: sprintf(__("Taxonomies.Parent"), taxonomy.itemLabel) },
                    ...rows.map((row) => ({
                      value: String(row.term.id),
                      label: `${" ".repeat(row.depth * 3)}${row.term.name}`,
                    })),
                  ]}
                  onChange={setParent}
                />
              )}
              {error && <p class="npe-terms__error">{error}</p>}
              <Button variant="secondary" type="submit" disabled={busy}>
                {sprintf(__("Taxonomies.Add"), taxonomy.itemLabel)}
              </Button>
            </form>
          )}
        </>
      )}
    </div>
  );
}

/** 平铺分类法：标记输入 + 最常用。 */
export function FlatTerms({ taxonomy }: { readonly taxonomy: TaxonomyInfo }) {
  const inputId = useId();
  const app = useApp();
  // 订阅：改了选中项要重画
  usePost(app.post);
  const [names, setNames] = useState<ReadonlyMap<number, string>>(new Map());
  const [query, setQuery] = useState("");
  const [suggestions, setSuggestions] = useState<readonly Term[]>([]);
  const [mostUsed, setMostUsed] = useState<readonly Term[]>([]);
  const input = useRef<HTMLInputElement>(null);
  const current = selectedOf(app.post.current().terms, taxonomy.name);

  // 发布前检查和文章侧栏共用选中项，外部修改后也要解析新的名称。
  useEffect(() => {
    let alive = true;
    if (current.length > 0) {
      void termsByIds(app.context, taxonomy.name, current).then((found) => {
        if (alive)
          setNames(
            (previous) =>
              new Map([...previous, ...found.map((term) => [term.id, term.name] as const)]),
          );
      });
    }
    return () => {
      alive = false;
    };
  }, [app.context, taxonomy.name, current]);

  useEffect(() => {
    let alive = true;
    void mostUsedTerms(app.context, taxonomy.name).then((found) => {
      if (alive) setMostUsed(found);
    });
    return () => {
      alive = false;
    };
  }, [app.context, taxonomy.name]);

  // 打字出候选
  useEffect(() => {
    if (query.trim().length === 0) {
      setSuggestions([]);
      return undefined;
    }
    const controller = new AbortController();
    const timer = window.setTimeout(() => {
      void searchTerms(app.context, taxonomy.name, query.trim(), { signal: controller.signal })
        .then(setSuggestions)
        .catch(() => setSuggestions([]));
    }, DELAY);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [app.context, taxonomy.name, query]);

  const setIds = (ids: readonly number[]) => {
    app.post.edit({ terms: { ...app.post.current().terms, [taxonomy.name]: ids } });
  };

  const add = (term: Term) => {
    setNames(new Map(names).set(term.id, term.name));
    if (!current.includes(term.id)) setIds([...current, term.id]);
    setQuery("");
    setSuggestions([]);
  };

  const remove = (id: number) => {
    setIds(current.filter((value) => value !== id));
    app.announce(sprintf(__("PluginsPanel.Removed"), taxonomy.itemLabel));
  };

  /** 回车 / 逗号：先看候选里有没有同名的，没有就新建。 */
  const commit = () => {
    const typed = query.trim().replace(/,$/, "").trim();
    if (typed.length === 0) return;
    const found = suggestions.find((term) => term.name.toLowerCase() === typed.toLowerCase());
    if (found) {
      add(found);
      return;
    }
    if (!taxonomy.canCreate) return;
    void createTerm(app.context, taxonomy.name, typed)
      .then((created) => {
        if (created) add(created);
      })
      .catch(() => setQuery(typed));
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === "Enter" || event.key === ",") {
      event.preventDefault();
      commit();
      return;
    }
    if (event.key === "Backspace" && query.length === 0 && current.length > 0) {
      event.preventDefault();
      remove(current[current.length - 1]!);
    }
  };

  const listId = `${inputId}-suggestions`;
  return (
    <div class="npe-tokens">
      <label class="npe-sb-label" for={inputId}>
        {sprintf(__("Taxonomies.Add"), taxonomy.itemLabel)}
      </label>
      <div class="npe-tokens__box" onClick={() => input.current?.focus()}>
        {current.map((id) => (
          <span class="npe-tokens__token" key={id}>
            <span class="npe-tokens__name">{names.get(id) ?? `#${id}`}</span>
            <button
              type="button"
              class="npe-tokens__remove"
              aria-label={sprintf(__("Taxonomies.Remove"), names.get(id) ?? id)}
              onClick={() => remove(id)}
            >
              <WpIcon name="close-small" size={20} />
            </button>
          </span>
        ))}
        <input
          id={inputId}
          ref={input}
          class="npe-tokens__input"
          type="text"
          role="combobox"
          aria-expanded={suggestions.length > 0}
          aria-controls={listId}
          value={query}
          onInput={(event) => setQuery(event.currentTarget.value)}
          onKeyDown={onKeyDown}
        />
      </div>
      {suggestions.length > 0 && (
        <ul class="npe-tokens__suggestions" id={listId} role="listbox">
          {suggestions.map((term) => (
            <li key={term.id}>
              <button
                type="button"
                class="npe-tokens__suggestion"
                role="option"
                aria-selected={current.includes(term.id)}
                onClick={() => add(term)}
              >
                {term.name}
              </button>
            </li>
          ))}
        </ul>
      )}
      <p class="npe-sb-help">{__("Taxonomies.SeparateWithCommasOrTheEnterKey")}</p>
      {mostUsed.length > 0 && (
        <div class="npe-tokens__most-used">
          <h3 class="npe-tokens__most-used-title">
            {sprintf(__("Taxonomies.MostUsed"), taxonomy.label)}
          </h3>
          <div class="npe-tokens__most-used-list">
            {mostUsed.map((term) => (
              <Button
                key={term.id}
                variant="link"
                onClick={() => add(term)}
                disabled={current.includes(term.id)}
              >
                {term.name}
              </Button>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}
