/**
 * 插入器的「样板」页签（WordPress 插入器的 Patterns）：第一次打开时取 GET /patterns（一次编辑会话一次），
 * 上面是分类筛选（「全部」+ 有样板的分类），搜索框与「区块」页签共用（按名称、关键词、说明筛）；
 * 每项是名称 + 来源标（「我的样板」「同步」）+ 缩略预览：滚到看得见才发整树渲染，取不到就列出顶层区块的名字。
 * 点一下（或回车）插到插入点，怎么插由插入器定（同步样板插引用块，别的插副本）。
 */
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type {
  PatternCategory,
  PatternInfo,
  PatternList,
  PatternService,
} from "../patterns/service";
import type { Codec } from "../serialize/json";

/** 筛选里列的分类：响应里给的分类按顺序、只留有样板的；样板上有、响应里没给的排在后面按原名显示。 */
export function patternCategories(list: PatternList): PatternCategory[] {
  const used = new Set(list.items.flatMap((item) => item.categories));
  const out = list.categories.filter((category) => used.has(category.name));
  const known = new Set(list.categories.map((category) => category.name));
  for (const name of used) if (!known.has(name)) out.push({ name, label: name, termId: null });
  return out;
}

function normalize(text: string): string {
  return text.trim().toLowerCase();
}

/** 按分类（空 = 全部）与查询词（名称、关键词、说明包含）筛样板。 */
export function searchPatterns(
  items: readonly PatternInfo[],
  query: string,
  category: string,
): PatternInfo[] {
  const q = normalize(query);
  return items.filter((item) => {
    if (category !== "" && !item.categories.includes(category)) return false;
    if (q === "") return true;
    return (
      normalize(item.title).includes(q) ||
      item.keywords.some((k) => normalize(k).includes(q)) ||
      normalize(item.description ?? "").includes(q)
    );
  });
}

/** 预览取不到时的说明：顶层区块的名字。 */
function outline(codec: Codec, pattern: PatternInfo): string {
  const blocks = pattern.content.blocks;
  if (blocks.length === 0) return pattern.synced ? "同步样板" : "空样板";
  const names = blocks.slice(0, 4).map((b) => codec.definitions.get(b.type)?.title ?? b.type);
  return blocks.length > 4 ? `${names.join(" · ")} 等 ${blocks.length} 个区块` : names.join(" · ");
}

function errorText(error: unknown): string {
  return error instanceof Error && error.message !== "" ? error.message : "请求失败";
}

export interface PatternsPanelProps {
  readonly service: PatternService;
  readonly codec: Codec;
  readonly query: string;
  readonly onInsert: (pattern: PatternInfo) => void;
}

/** 「样板」页签的内容。 */
export function PatternsPanel({ service, codec, query, onInsert }: PatternsPanelProps) {
  const [list, setList] = useState<PatternList | null>(() => service.loaded());
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [category, setCategory] = useState("");

  // layout effect：页签一打开就发请求（useEffect 在 jsdom 里要等 rAF）
  useLayoutEffect(() => {
    if (list || !service.available) return;
    let alive = true;
    setError(null);
    service.list().then(
      (next) => {
        if (alive) setList(next);
      },
      (failure: unknown) => {
        if (alive) setError(errorText(failure));
      },
    );
    return () => {
      alive = false;
    };
  }, [service, attempt]);

  if (!service.available)
    return (
      <div class="np-empty np-empty--compact">
        <div class="np-empty__title">还没有样板</div>
        <div class="np-empty__text">连上站点之后，主题、插件和你自己创建的样板会列在这里。</div>
      </div>
    );
  if (error !== null)
    return (
      <div class="np-empty np-empty--compact" role="alert">
        <div class="np-empty__title">取不到样板</div>
        <div class="np-empty__text">{error}</div>
        <button type="button" class="np-btn np-btn--sm" onClick={() => setAttempt((n) => n + 1)}>
          重试
        </button>
      </div>
    );
  if (!list)
    return (
      <div class="np-empty np-empty--compact" role="status">
        <div class="np-empty__title">正在取样板…</div>
      </div>
    );
  if (list.items.length === 0)
    return (
      <div class="np-empty np-empty--compact">
        <div class="np-empty__title">还没有样板</div>
        <div class="np-empty__text">选中区块，在工具栏的「更多」里点「创建样板」。</div>
      </div>
    );

  const categories = patternCategories(list);
  const current = categories.some((c) => c.name === category) ? category : "";
  const shown = searchPatterns(list.items, query, current);
  const trimmed = query.trim();
  return (
    <div class="npe-pats">
      {categories.length > 0 && (
        <select
          class="np-select np-select--sm npe-pats__cat"
          aria-label="样板分类"
          value={current}
          onChange={(event) => setCategory((event.target as HTMLSelectElement).value)}
        >
          <option value="">全部</option>
          {categories.map((c) => (
            <option key={c.name} value={c.name}>
              {c.label}
            </option>
          ))}
        </select>
      )}
      {shown.length === 0 ? (
        <div class="np-empty np-empty--compact">
          <div class="np-empty__title">
            {trimmed !== "" ? `没有叫「${trimmed}」的样板` : "这个分类里还没有样板"}
          </div>
        </div>
      ) : (
        <div class="npe-pats__list">
          {shown.map((pattern) => (
            <PatternItem
              key={pattern.name}
              pattern={pattern}
              service={service}
              fallback={outline(codec, pattern)}
              onInsert={onInsert}
            />
          ))}
        </div>
      )}
    </div>
  );
}

interface PatternItemProps {
  readonly pattern: PatternInfo;
  readonly service: PatternService;
  readonly fallback: string;
  readonly onInsert: (pattern: PatternInfo) => void;
}

/** 一个样板：缩略预览 + 名称 + 来源标。 */
function PatternItem({ pattern, service, fallback, onInsert }: PatternItemProps) {
  const button = useRef<HTMLButtonElement>(null);
  const [html, setHtml] = useState<string | null>(null);

  // 看得见了才渲染（没有 IntersectionObserver 的环境不发，直接用区块名）
  useLayoutEffect(() => {
    const element = button.current;
    if (!element || typeof IntersectionObserver === "undefined") return;
    let alive = true;
    const observer = new IntersectionObserver(
      (entries) => {
        if (!entries.some((entry) => entry.isIntersecting)) return;
        observer.disconnect();
        service.preview(pattern.content).then(
          (rendered) => {
            if (alive) setHtml(rendered);
          },
          () => {
            // 预览出错就一直用区块名
          },
        );
      },
      { rootMargin: "120px 0px" },
    );
    observer.observe(element);
    return () => {
      alive = false;
      observer.disconnect();
    };
  }, [service, pattern]);

  const rendered = html !== null && html.trim() !== "";
  return (
    <button
      ref={button}
      type="button"
      class="npe-pattern"
      title={pattern.description ?? undefined}
      onClick={() => onInsert(pattern)}
    >
      {/* 服务端清洗并渲染过的 HTML；只看不点（inert：里面的链接也不进 Tab 顺序） */}
      <span class="npe-pattern__preview" aria-hidden="true" inert>
        {rendered ? (
          <span class="npe-pattern__frame" dangerouslySetInnerHTML={{ __html: html }} />
        ) : (
          <span class="npe-pattern__outline">{fallback}</span>
        )}
      </span>
      <span class="npe-pattern__meta">
        <span class="npe-pattern__title">{pattern.title}</span>
        {pattern.source === "user" && <span class="np-badge np-badge--outline">我的样板</span>}
        {pattern.synced && <span class="np-badge np-badge--outline">同步</span>}
      </span>
    </button>
  );
}
