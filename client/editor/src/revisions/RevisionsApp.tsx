/**
 * 修订对比页（P06 / E8）：左边修订记录（含自动保存可开关），右边「选中的那一版 → 当前版本」的区块级对比；
 * 只看差异 / 全部展开；「恢复此版本」走 POST …/revisions/{id}/restore 后回编辑页。
 * 正文按需取（GET …/revisions/{id} 与 GET …/content/{type}/{id}），对比在前端算（revisions/diff.ts）。
 */
import { apiFetch, Icon, type BlockTree } from "@netpress/editor-sdk";
import { useLayoutEffect, useMemo, useState } from "preact/hooks";
import type { MountContext } from "../context";
import { indexDefinitions, type BlockDefinition } from "../schema/definitions";
import { diffText, diffTrees, type BlockRow, type TextSegment, type TreeDiff } from "./diff";

/** 页面给的一条修订（ContentRevisions.razor 的 RevisionPayload）。 */
export interface RevisionItem {
  readonly id: number;
  readonly kind: "manual" | "publish" | "autosave" | string;
  readonly kindLabel: string;
  readonly author: string;
  readonly authorId: number | null;
  readonly createdAt: string;
  readonly at: string;
  readonly atFull: string;
  readonly title: string;
  /** 当前版本那次保存留下的快照（内容与当前相同）：列表里标出来，缺省不选它。 */
  readonly isCurrent?: boolean | undefined;
}

/** 当前版本（页面给）。 */
export interface CurrentInfo {
  readonly title: string;
  readonly author: string;
  readonly at: string;
  readonly atFull: string;
  readonly version: number;
  readonly userId: number | null;
}

export interface RevisionsPayload {
  readonly current: CurrentInfo;
  readonly revisions: readonly RevisionItem[];
}

/** 一个版本的正文（修订或当前内容）。 */
export interface VersionBody {
  readonly title: string;
  readonly excerpt: string;
  readonly body: BlockTree;
}

export interface RevisionsAppProps {
  readonly context: MountContext;
  readonly contentType: string;
  readonly contentId: number;
  readonly editUrl: string;
  readonly payload: RevisionsPayload;
  readonly definitions: readonly BlockDefinition[];
  /** `?compare=mine`：先选我的自动保存（冲突对话框过来的）。 */
  readonly compare?: string | null | undefined;
  readonly fetcher?: typeof fetch | undefined;
  /** 恢复成功后去哪（测试里换掉 location.assign）。 */
  readonly navigate?: ((url: string) => void) | undefined;
  /** 读屏播报（右栏是异步载入的，看不见的人要知道比出来了）。 */
  readonly announce?: ((text: string) => void) | undefined;
}

const EMPTY_TREE: BlockTree = { v: 1, blocks: [] };

function asBody(raw: unknown): VersionBody {
  const r = (raw ?? {}) as { title?: unknown; excerpt?: unknown; body?: unknown };
  const body = r.body as BlockTree | null | undefined;
  return {
    title: typeof r.title === "string" ? r.title : "",
    excerpt: typeof r.excerpt === "string" ? r.excerpt : "",
    body: body && Array.isArray(body.blocks) ? body : EMPTY_TREE,
  };
}

/**
 * 缺省选中：对话框过来的选我的自动保存；否则第一条不等于当前版本的正式修订（最新那条往往就是当前版本的快照，
 * 和自己比没意思）；再不然第一条。
 */
export function defaultSelection(
  payload: RevisionsPayload,
  compare: string | null | undefined,
): number | null {
  const { revisions, current } = payload;
  if (compare === "mine") {
    const mine = revisions.find((r) => r.kind === "autosave" && r.authorId === current.userId);
    if (mine) return mine.id;
  }
  const manual = revisions.find((r) => r.kind !== "autosave" && !r.isCurrent);
  return manual?.id ?? revisions[0]?.id ?? null;
}

function Segments({ segments }: { readonly segments: readonly TextSegment[] }) {
  return (
    <>
      {segments.map((segment, index) =>
        segment.kind === "ins" ? (
          <ins key={index}>{segment.text}</ins>
        ) : segment.kind === "del" ? (
          <del key={index}>{segment.text}</del>
        ) : (
          <span key={index}>{segment.text}</span>
        ),
      )}
    </>
  );
}

const KIND_LABEL: Readonly<Record<BlockRow["kind"], string>> = {
  same: "无变化",
  changed: "改动",
  added: "新增",
  removed: "删除",
  moved: "移动",
};

const KIND_CLASS: Readonly<Record<BlockRow["kind"], string>> = {
  same: "npe-cmp__row--same",
  changed: "npe-cmp__row--chg",
  added: "npe-cmp__row--add",
  removed: "npe-cmp__row--del",
  moved: "npe-cmp__row--move",
};

function valueText(value: unknown): string {
  if (value === null || value === undefined || value === "") return "（无）";
  if (typeof value === "boolean") return value ? "开" : "关";
  if (typeof value === "string" || typeof value === "number") return String(value);
  return JSON.stringify(value);
}

function BlockRowView({ row }: { readonly row: BlockRow }) {
  return (
    <div class={`npe-cmp__row ${KIND_CLASS[row.kind]}`} data-kind={row.kind} data-block={row.type}>
      <div class="npe-cmp__kind">
        <strong>{row.title}</strong>
        <span class="np-badge">{KIND_LABEL[row.kind]}</span>
        {row.moved && (
          <span>
            从第 {row.moved.from} 个区块移到第 {row.moved.to} 个
          </span>
        )}
      </div>
      <div class="npe-cmp__body npe-cmp__child" style={{ "--npe-depth": String(row.depth) }}>
        {row.text ? <Segments segments={row.text} /> : <span>{row.summary}</span>}
        {row.attrs.length > 0 && (
          <dl class="npe-cmp__attrs">
            {row.attrs.map((attr) => (
              <>
                <dt key={`${attr.name}-t`}>{attr.label}</dt>
                <dd key={`${attr.name}-d`}>
                  {attr.text ? (
                    <Segments segments={attr.text} />
                  ) : (
                    <>
                      <span>{valueText(attr.before)}</span>
                      <span class="npe-cmp__arrow">→</span>
                      <span>{valueText(attr.after)}</span>
                    </>
                  )}
                </dd>
              </>
            ))}
          </dl>
        )}
      </div>
    </div>
  );
}

/** 连续的「无变化」行合并成一行（E8「第 3–5 个区块 段落、列表、引用无变化 展开」）。 */
type Group =
  | { readonly kind: "row"; readonly row: BlockRow }
  | { readonly kind: "run"; readonly key: string; readonly rows: readonly BlockRow[] };

export function groupRows(rows: readonly BlockRow[]): Group[] {
  const groups: Group[] = [];
  let run: BlockRow[] = [];
  const flush = () => {
    if (run.length >= 2)
      groups.push({ kind: "run", key: run.map((r) => r.id).join(","), rows: run });
    else for (const row of run) groups.push({ kind: "row", row });
    run = [];
  };
  for (const row of rows) {
    if (row.kind === "same" && row.depth === 0) {
      run.push(row);
      continue;
    }
    flush();
    groups.push({ kind: "row", row });
  }
  flush();
  return groups;
}

function runLabel(rows: readonly BlockRow[]): string {
  const first = rows[0]!;
  const last = rows[rows.length - 1]!;
  const a = first.indexAfter ?? first.indexBefore ?? 0;
  const b = last.indexAfter ?? last.indexBefore ?? 0;
  const titles = [...new Set(rows.map((r) => r.title))].slice(0, 3).join("、");
  return `第 ${a}–${b} 个区块 ${titles}无变化`;
}

/** 正文那一行的概要（也用来播报）。 */
export function bodySummary(diff: TreeDiff): string {
  if (diff.changed + diff.added + diff.removed + diff.moved === 0) return "正文没有改动";
  return [
    diff.changed > 0 ? `${diff.changed} 处改动` : null,
    diff.added > 0 ? `${diff.added} 处新增` : null,
    diff.removed > 0 ? `${diff.removed} 处删除` : null,
    diff.moved > 0 ? `${diff.moved} 处移动` : null,
  ]
    .filter((text): text is string => text !== null)
    .join("，");
}

function TextRow(props: {
  readonly label: string;
  readonly before: string;
  readonly after: string;
}) {
  const same = props.before === props.after;
  const segments = useMemo(
    () => (same ? [] : diffText(props.before, props.after)),
    [same, props.before, props.after],
  );
  return (
    <div
      class={`npe-cmp__row ${same ? "npe-cmp__row--same" : "npe-cmp__row--chg"}`}
      data-field={props.label}
    >
      <div class="npe-cmp__kind">
        <strong>{props.label}</strong>
        {!same && <span class="np-badge">改动</span>}
      </div>
      <div class="npe-cmp__body">
        {same ? (
          <>
            <span>{props.after || "（空）"}</span>
            <span>（相同）</span>
          </>
        ) : (
          <Segments segments={segments} />
        )}
      </div>
    </div>
  );
}

/** 对比页。 */
export function RevisionsApp(props: RevisionsAppProps) {
  const { payload, context, contentType, contentId } = props;
  const definitions = useMemo(() => indexDefinitions(props.definitions), [props.definitions]);
  const [showAutosaves, setShowAutosaves] = useState(true);
  const [selected, setSelected] = useState<number | null>(() =>
    defaultSelection(payload, props.compare),
  );
  const [onlyDiff, setOnlyDiff] = useState(false);
  const [expandAll, setExpandAll] = useState(false);
  const [expanded, setExpanded] = useState<ReadonlySet<string>>(new Set());
  const [bodies, setBodies] = useState<ReadonlyMap<string, VersionBody>>(new Map());
  const [error, setError] = useState<string | null>(null);
  const [restoring, setRestoring] = useState(false);
  const fetcher = props.fetcher;

  const visible = useMemo(
    () => payload.revisions.filter((r) => showAutosaves || r.kind !== "autosave"),
    [payload.revisions, showAutosaves],
  );
  const selectedItem = payload.revisions.find((r) => r.id === selected) ?? null;

  // 取当前版本与选中那一版的正文（各取一次）；useLayoutEffect：jsdom 里 useEffect 要等 rAF，首屏取数别等
  useLayoutEffect(() => {
    const base = `${context.apiBase}/content/${contentType}/${contentId}`;
    const want: { key: string; url: string }[] = [];
    if (!bodies.has("current")) want.push({ key: "current", url: base });
    if (selected !== null && !bodies.has(String(selected)))
      want.push({ key: String(selected), url: `${base}/revisions/${selected}` });
    if (want.length === 0) return;
    let cancelled = false;
    setError(null);
    void Promise.all(
      want.map(
        async ({ key, url }) => [key, asBody(await apiFetch(context, url, { fetcher }))] as const,
      ),
    )
      .then((pairs) => {
        if (cancelled) return;
        setBodies((prev) => {
          const next = new Map(prev);
          for (const [key, body] of pairs) next.set(key, body);
          return next;
        });
      })
      .catch((e: unknown) => {
        if (!cancelled) setError(e instanceof Error ? e.message : "载入失败");
      });
    return () => {
      cancelled = true;
    };
  }, [bodies, selected, context, contentType, contentId, fetcher]);

  const current = bodies.get("current");
  const before = selected !== null ? bodies.get(String(selected)) : undefined;
  const diff: TreeDiff | null = useMemo(
    () => (current && before ? diffTrees(before.body, current.body, definitions) : null),
    [current, before, definitions],
  );

  // 右栏比出来了说一句（「正在载入…」的时候读屏那边是静的）
  const announce = props.announce;
  useLayoutEffect(() => {
    if (diff) announce?.(`已载入对比：${bodySummary(diff)}`);
  }, [diff, announce]);

  const restore = async () => {
    if (!selectedItem) return;
    if (!window.confirm("恢复到这个版本？现在的内容会先存成一条修订。")) return;
    setRestoring(true);
    try {
      await apiFetch(
        context,
        `${context.apiBase}/content/${contentType}/${contentId}/revisions/${selectedItem.id}/restore`,
        {
          method: "POST",
          body: {},
          fetcher,
        },
      );
      announce?.("已恢复");
      (props.navigate ?? ((url) => window.location.assign(url)))(props.editUrl);
    } catch (e) {
      setError(e instanceof Error ? e.message : "恢复失败");
      setRestoring(false);
    }
  };

  const groups = diff ? groupRows(diff.rows) : [];

  return (
    <div class="npe-rev">
      <aside class="npe-rev__list" aria-label="修订记录">
        <div class="npe-rev__head">
          <span>修订记录</span>
          <label class="np-check">
            <input
              type="checkbox"
              checked={showAutosaves}
              onChange={(event) => setShowAutosaves(event.currentTarget.checked)}
            />
            <span class="np-check__text">含自动保存</span>
          </label>
        </div>
        {/* 当前版本那行不可选，所以在列表框外面：role=listbox 里只放 role=option */}
        <div class="npe-rev__items">
          <div class="npe-rev__item npe-rev__item--current" aria-current="true">
            <span class="npe-rev__line">
              <span class="np-badge">当前版本</span>
              <span>{payload.current.author}</span>
              <span class="npe-rev__meta" title={payload.current.atFull}>
                {payload.current.at}
              </span>
            </span>
            <span class="npe-rev__title">{payload.current.title || "（无标题）"}</span>
          </div>
          {visible.length > 0 && (
            <div class="npe-rev__opts" role="listbox" aria-label="选一版与当前版本对比">
              {visible.map((item) => (
                <button
                  key={item.id}
                  type="button"
                  class="npe-rev__item"
                  role="option"
                  aria-selected={item.id === selected}
                  onClick={() => setSelected(item.id)}
                >
                  <span class="npe-rev__line">
                    <span>{item.kindLabel}</span>
                    {item.isCurrent && <span class="npe-rev__same">同当前</span>}
                    <span>{item.author}</span>
                    <span class="npe-rev__meta" title={item.atFull}>
                      {item.at}
                    </span>
                  </span>
                  <span class="npe-rev__title">{item.title || "（无标题）"}</span>
                </button>
              ))}
            </div>
          )}
        </div>
        {visible.length === 0 && <p class="npe-rev__note">还没有修订。</p>}
      </aside>

      <section class="npe-rev__cmp" aria-label="对比">
        {selectedItem ? (
          <>
            <div class="npe-rev__bar">
              <h2>
                对比 {selectedItem.kindLabel}（{selectedItem.author} {selectedItem.at}）→ 当前版本
              </h2>
              <span class="npe-rev__spacer" />
              <button
                type="button"
                class="np-btn np-btn--sm"
                aria-pressed={onlyDiff}
                onClick={() => setOnlyDiff((v) => !v)}
              >
                只看差异
              </button>
              <button type="button" class="np-btn np-btn--sm" onClick={() => setExpandAll(true)}>
                全部展开
              </button>
              <button
                type="button"
                class="np-btn np-btn--sm np-btn--primary"
                disabled={restoring || !before}
                onClick={() => void restore()}
              >
                恢复此版本
              </button>
            </div>
            {error && (
              <div class="npe-notice npe-notice--error" role="alert">
                <span class="npe-notice__icon">
                  <Icon name="warning" size={16} />
                </span>
                <span class="npe-notice__text">{error}</span>
              </div>
            )}
            {!diff || !current || !before ? (
              <div class="npe-rev__loading" role="status">
                正在载入…
              </div>
            ) : (
              <div class="npe-cmp">
                <TextRow label="标题" before={before.title} after={current.title} />
                <TextRow label="摘要" before={before.excerpt} after={current.excerpt} />
                <div class="npe-cmp__row npe-cmp__row--run" data-summary>
                  <div class="npe-cmp__kind">
                    <strong>正文</strong>
                  </div>
                  <div class="npe-cmp__body">{bodySummary(diff)}</div>
                </div>
                {groups.map((group) => {
                  if (group.kind === "row") {
                    if (onlyDiff && group.row.kind === "same") return null;
                    return (
                      <BlockRowView key={`${group.row.id}-${group.row.kind}`} row={group.row} />
                    );
                  }
                  if (onlyDiff) return null;
                  const open = expandAll || expanded.has(group.key);
                  if (open) return group.rows.map((row) => <BlockRowView key={row.id} row={row} />);
                  return (
                    <div key={group.key} class="npe-cmp__row npe-cmp__row--run" data-run>
                      <div class="npe-cmp__kind">
                        <strong>{runLabel(group.rows)}</strong>
                      </div>
                      <div class="npe-cmp__body">
                        <span>{group.rows.length} 个区块无变化</span>
                        <button
                          type="button"
                          class="np-btn np-btn--sm np-btn--link"
                          onClick={() => setExpanded((prev) => new Set(prev).add(group.key))}
                        >
                          展开
                        </button>
                      </div>
                    </div>
                  );
                })}
              </div>
            )}
            <p class="npe-rev__note">恢复会存成一条新修订，当前版本仍可换回。</p>
          </>
        ) : (
          <div class="npe-rev__empty">左边选一版，和当前版本对比。</div>
        )}
      </section>
    </div>
  );
}
