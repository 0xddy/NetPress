/**
 * 修订对比页，照 WordPress revision.php（revisions.js）：
 * - 上面一条滑块：每个修订一个刻度（宽 = 个数 × 50px，最宽 70%），把手指着「到」那一版；拖、点轨道、方向键 / Home / End / PageUp / PageDown 换版本；
 *   悬停滑块时（hoverIntent：停 100ms 才算）指着的刻度上方淡入（100ms）一张作者卡片，移开 800ms 后淡出（300ms）；拖动时卡片跟着把手。
 * - 「上一个 / 下一个」按钮（到头变灰）；「比较任意两个版本」（3 个以上才有）：两个把手（从 / 到），之间不能相交。
 * - 下面一行（两版模式两行）作者卡片：「由 X 作出的版本 / 当前修订版本由 X 作出 / X 的自动保存」、「N 分 前」、日期；「恢复此版本」（当前版本时灰掉）。
 * - 对比：标题（没变也两边各显示一次）、内容、摘要（没变的不显示），「已删除 | 已添加」两栏，删掉的字红底、加上的字绿底；正文按需取，取的时候整块半透明转圈。
 * - 地址栏跟着换成 ?revision=ID 或 ?from=ID&to=ID（replaceState，250ms 防抖）；往下滚过控件时控件钉在顶上。
 * 正文按需取（GET …/revisions/{id} 与 GET …/content/{type}/{id}），对比在前端算（lines.ts / diff.ts）；恢复走 POST …/revisions/{id}/restore 后回编辑页。
 */
import { __, sprintf, apiFetch, ApiError, Icon, type BlockTree } from "@netpress/editor-sdk";
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "preact/hooks";
import type { MountContext } from "../context";
import { indexDefinitions, type BlockDefinition } from "../schema/definitions";
import type { TextSegment } from "./diff";
import { blockLines, diffLines, hasChanges, textLines, type DiffLine } from "./lines";

/** 页面给的一条修订（ContentRevisions.razor 的 ContentRevisionsItem）。 */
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
  /** 当前版本那次保存留下的快照（内容与当前相同）。 */
  readonly isCurrent?: boolean | undefined;
  /** 「45 分 前」。 */
  readonly ago?: string | undefined;
  /** 「2026年10月25日 @ 17:20」。 */
  readonly dateShort?: string | undefined;
  /** 恢复提示里的日期（「2026年10月25日 17:20:36」）。 */
  readonly revisionDate?: string | undefined;
}

/** 当前版本（页面给）。 */
export interface CurrentInfo {
  readonly title: string;
  readonly author: string;
  readonly at: string;
  readonly atFull: string;
  readonly version: number;
  readonly userId: number | null;
  readonly ago?: string | undefined;
  readonly dateShort?: string | undefined;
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
  readonly createdAt?: string;
}

/** 主题画布复用对比交互，并用其自身的版本标识读写。 */
export interface RevisionSource {
  readonly read: (revisionId: number | null) => Promise<unknown>;
  readonly restore: (revisionId: number) => Promise<unknown>;
}

export interface RevisionsAppProps {
  readonly context: MountContext;
  readonly contentType: string;
  readonly contentId: number;
  readonly editUrl: string;
  readonly payload: RevisionsPayload;
  readonly definitions: readonly BlockDefinition[];
  readonly revisionSource?: RevisionSource | undefined;
  /** 地址栏的查询串（?revision= / ?from=&to= / ?compare=mine）。 */
  readonly search?: string | undefined;
  /** `?compare=mine`：先选我的自动保存（冲突对话框过来的）。 */
  readonly compare?: string | null | undefined;
  readonly fetcher?: typeof fetch | undefined;
  /** 恢复成功后去哪（测试里换掉 location.assign）。 */
  readonly navigate?: ((url: string) => void) | undefined;
  /** 读屏播报。 */
  readonly announce?: ((text: string) => void) | undefined;
  /** 换地址栏（测试里换掉 history.replaceState）。 */
  readonly replaceUrl?: ((query: string) => void) | undefined;
  /** 恢复后回编辑页时弹的那句（{date} 换成修订日期；WordPress revision.php 的 $messages[5]）。 */
  readonly restoredMessage?: string | undefined;
}

const EMPTY_TREE: BlockTree = { v: 1, blocks: [] };
const EMPTY_BODY: VersionBody = { title: "", excerpt: "", body: EMPTY_TREE };

function asBody(raw: unknown): VersionBody {
  const r = (raw ?? {}) as { title?: unknown; excerpt?: unknown; body?: unknown; createdAt?: unknown };
  const body = r.body as BlockTree | null | undefined;
  return {
    title: typeof r.title === "string" ? r.title : "",
    excerpt: typeof r.excerpt === "string" ? r.excerpt : "",
    body: body && Array.isArray(body.blocks) ? body : EMPTY_TREE,
    ...(typeof r.createdAt === "string" && { createdAt: r.createdAt }),
  };
}

/** 滑块上的一个刻度。 */
export interface Position {
  /** 取正文用的键：修订 ID，或「current」（没有和当前内容一样的修订时补的那一格）。 */
  readonly key: string;
  readonly revisionId: number | null;
  readonly author: string;
  readonly ago: string;
  readonly dateShort: string;
  readonly current: boolean;
  readonly autosave: boolean;
}

/**
 * 刻度：修订按时间从旧到新（含自动保存）；最新那条与当前内容相同的正式修订就是「当前修订版本」，
 * 没有这样的修订时在最后补一格「当前修订版本」（直接取内容）。
 */
export function buildPositions(payload: RevisionsPayload): Position[] {
  const sorted = [...payload.revisions].sort((a, b) =>
    a.createdAt < b.createdAt ? -1 : a.createdAt > b.createdAt ? 1 : a.id - b.id,
  );
  let currentId: number | null = null;
  for (const item of sorted) {
    if (item.isCurrent === true && item.kind !== "autosave") currentId = item.id;
  }

  const list: Position[] = sorted.map((item) => ({
    key: String(item.id),
    revisionId: item.id,
    author: item.author,
    ago: item.ago ?? item.at,
    dateShort: item.dateShort ?? item.atFull,
    current: item.id === currentId,
    autosave: item.kind === "autosave",
  }));
  if (currentId === null) {
    list.push({
      key: "current",
      revisionId: null,
      author: payload.current.author,
      ago: payload.current.ago ?? payload.current.at,
      dateShort: payload.current.dateShort ?? payload.current.atFull,
      current: true,
      autosave: false,
    });
  }

  return list;
}

/** 选中的状态：to 是「到」的刻度，from 是「从」的刻度（单版模式下是 to − 1，第一个时为 −1：和空的比）。 */
export interface Selection {
  readonly compareTwo: boolean;
  readonly from: number;
  readonly to: number;
}

/** 打开页面时选哪个：?from=&to= → 两版模式；?revision= → 那一版；?compare=mine → 我的自动保存；都没有 → 最后一个（当前修订版本）。 */
export function initialSelection(
  positions: readonly Position[],
  payload: RevisionsPayload,
  search: string,
  compare?: string | null,
): Selection {
  const params = new URLSearchParams(search);
  const indexOf = (id: string | null): number =>
    id === null
      ? -1
      : positions.findIndex((p) => p.revisionId !== null && String(p.revisionId) === id);
  const last = positions.length - 1;
  const from = indexOf(params.get("from"));
  const to = indexOf(params.get("to"));
  if (from >= 0 && to > from) return { compareTwo: true, from, to };
  const one = indexOf(params.get("revision"));
  if (one >= 0) return { compareTwo: false, from: one - 1, to: one };
  if (compare === "mine") {
    const mine = positions.findIndex(
      (p) =>
        p.autosave &&
        payload.revisions.some(
          (r) => r.id === p.revisionId && r.authorId === payload.current.userId,
        ),
    );
    if (mine >= 0) return { compareTwo: false, from: mine - 1, to: mine };
  }

  return { compareTwo: false, from: last - 1, to: last };
}

function unavailableSelection(positions: readonly Position[], search: string): boolean {
  const params = new URLSearchParams(search);
  const indexOf = (id: string | null) => positions.findIndex(position =>
    position.revisionId !== null && String(position.revisionId) === id);
  if (params.has("revision") && indexOf(params.get("revision")) < 0) return true;
  if (!params.has("from") && !params.has("to")) return false;
  const from = indexOf(params.get("from"));
  return from < 0 || indexOf(params.get("to")) <= from;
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
          segment.text
        ),
      )}
    </>
  );
}

/** 一个字段的两栏对比表（WordPress 的 table.diff.is-split-view）。 */
function DiffTable({ rows }: { readonly rows: readonly DiffLine[] }) {
  return (
    <table class="npe-revs__table is-split-view">
      <thead>
        <tr class="npe-revs__sub-title">
          <th>{__("RevisionsApp.Deleted")}</th>
          <th>{__("RevisionsApp.Added")}</th>
        </tr>
      </thead>
      <tbody>
        {rows.map((row, index) => (
          <tr key={index}>
            {row.left === null ? (
              <td>&nbsp;</td>
            ) : row.kind === "context" ? (
              <td class="npe-revs__context">
                <span class="np-sr">{__("RevisionsApp.Unchanged")}</span>
                <Segments segments={row.left} />
              </td>
            ) : (
              <td class="npe-revs__deleted">
                <span class="npe-revs__sign" aria-hidden="true">
                  <Icon name="minus" size={14} />
                </span>
                <span class="np-sr">{__("Revisions.DeletedLabel")}</span>
                <Segments segments={row.left} />
              </td>
            )}
            {row.right === null ? (
              <td>&nbsp;</td>
            ) : row.kind === "context" ? (
              <td class="npe-revs__context">
                <span class="np-sr">{__("RevisionsApp.Unchanged")}</span>
                <Segments segments={row.right} />
              </td>
            ) : (
              <td class="npe-revs__added">
                <span class="npe-revs__sign" aria-hidden="true">
                  <Icon name="plus" size={14} />
                </span>
                <span class="np-sr">{__("Revisions.AddedLabel")}</span>
                <Segments segments={row.right} />
              </td>
            )}
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/** 作者卡片（WordPress 的 tmpl-revisions-meta）。 */
function AuthorCard({
  position,
  labelId,
}: {
  readonly position: Position;
  readonly labelId?: string | undefined;
}) {
  // 用占位符保留作者节点，让译文可以调整语序。
  const byline = position.autosave
    ? __("RevisionsApp.AutosaveBy")
    : position.current
      ? __("RevisionsApp.CurrentRevisionBy")
      : __("RevisionsApp.RevisionBy");
  const [beforeAuthor, afterAuthor] = sprintf(byline, "\u0000").split("\u0000");
  return (
    <div class={position.autosave ? "npe-revs__card is-autosave" : "npe-revs__card"}>
      <span class="npe-revs__avatar" aria-hidden="true">
        <Icon name="account" size={24} />
      </span>
      <div class="npe-revs__author-info" id={labelId}>
        <span class="npe-revs__byline">
          {beforeAuthor}
          <span class="npe-revs__author-name">{position.author}</span>
          {afterAuthor}
        </span>
        <span class="npe-revs__ago">{position.ago}</span>{" "}
        <span class="npe-revs__date">({position.dateShort})</span>
      </div>
    </div>
  );
}

/** jQuery UI 滑块的 PageUp / PageDown：一次走 (max − min) / 5。 */
function pageStep(count: number): number {
  return Math.max(1, Math.round((count - 1) / 5));
}

/** 对比页。 */
export function RevisionsApp(props: RevisionsAppProps) {
  const { payload, context, contentType, contentId, fetcher, revisionSource } = props;
  const definitions = useMemo(() => indexDefinitions(props.definitions), [props.definitions]);
  const positions = useMemo(() => buildPositions(payload), [payload]);
  const count = positions.length;
  const max = count - 1;
  const [selection, setSelection] = useState<Selection>(() =>
    initialSelection(positions, payload, props.search ?? "", props.compare),
  );
  const [bodies, setBodies] = useState<ReadonlyMap<string, VersionBody>>(new Map());
  const [error, setError] = useState(false);
  const [unavailable, setUnavailable] = useState(() => !revisionSource && unavailableSelection(positions, props.search ?? ""));
  const [restoreConflict, setRestoreConflict] = useState(false);
  const [restoring, setRestoring] = useState(false);
  const [hovered, setHovered] = useState<number | null>(null);
  const [hovering, setHovering] = useState(false);
  const [scrubbing, setScrubbing] = useState<{ handle: "from" | "to"; x: number } | null>(null);
  const [pinned, setPinned] = useState(false);
  const drag = useRef<{ handle: "from" | "to"; pointerId: number } | null>(null);
  const sliderRef = useRef<HTMLDivElement>(null);
  const controlsRef = useRef<HTMLDivElement>(null);
  const frameRef = useRef<HTMLDivElement>(null);
  const tooltipRef = useRef<HTMLDivElement>(null);
  const hoverTimer = useRef<number | undefined>(undefined);

  const { compareTwo, from, to } = selection;
  const toPos = positions[to]!;
  const fromPos = from >= 0 ? positions[from] : undefined;

  // 取「从」与「到」两版的正文（各取一次）
  useLayoutEffect(() => {
    if (unavailable) return;
    const base = `${context.apiBase}/content/${contentType}/${contentId}`;
    const want = [fromPos, toPos].filter(
      (p): p is Position => p !== undefined && !bodies.has(p.key),
    );
    if (want.length === 0) return;
    let cancelled = false;
    setError(false);
    void Promise.all(
      want.map(
        async (p) =>
          [
            p.key,
            asBody(
              revisionSource
                ? await revisionSource.read(p.revisionId)
                : await apiFetch(
                    context,
                    p.revisionId === null ? base : `${base}/revisions/${p.revisionId}`,
                    { fetcher },
                  ),
            ),
          ] as const,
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
      .catch(() => {
        if (!cancelled) setError(true);
      });
    return () => {
      cancelled = true;
    };
  }, [bodies, fromPos, toPos, context, contentType, contentId, fetcher, revisionSource, unavailable]);

  const toBody = bodies.get(toPos.key);
  const fromBody = fromPos === undefined ? EMPTY_BODY : bodies.get(fromPos.key);
  const loading = !unavailable && (toBody === undefined || fromBody === undefined);
  const fields = useMemo(() => {
    if (toBody === undefined || fromBody === undefined) return null;
    const title = diffLines(textLines(fromBody.title), textLines(toBody.title));
    const content = diffLines(
      blockLines(fromBody.body, definitions),
      blockLines(toBody.body, definitions),
    );
    const excerpt = diffLines(textLines(fromBody.excerpt), textLines(toBody.excerpt));
    return {
      title,
      titleChanged: hasChanges(title),
      content: hasChanges(content) ? content : null,
      excerpt: hasChanges(excerpt) ? excerpt : null,
      plainTitle: toBody.title,
    };
  }, [fromBody, toBody, definitions]);

  // 地址栏：?revision=ID 或 ?from=ID&to=ID（Router.updateUrl，250ms 防抖）
  const replaceUrl = props.replaceUrl;
  const query = compareTwo && fromPos?.revisionId != null && toPos.revisionId !== null
    ? `?from=${fromPos.revisionId}&to=${toPos.revisionId}`
    : toPos.revisionId !== null ? `?revision=${toPos.revisionId}` : "";
  const writeSelectionUrl = useCallback(() => {
    if (replaceUrl) replaceUrl(query);
    else history.replaceState(history.state, "", location.pathname + query);
  }, [query, replaceUrl]);
  useEffect(() => {
    if (unavailable) return;
    const timer = window.setTimeout(writeSelectionUrl, 250);
    return () => window.clearTimeout(timer);
  }, [unavailable, writeSelectionUrl]);

  // 控件往下滚过就钉在顶上（Controls.ready 的 pinned）
  useEffect(() => {
    const onScroll = () => {
      const frame = frameRef.current;
      if (frame === null) return;
      const top = frame.getBoundingClientRect().top;
      setPinned(top < 0);
    };
    window.addEventListener("scroll", onScroll, { passive: true });
    return () => window.removeEventListener("scroll", onScroll);
  }, []);

  const announce = props.announce;
  useEffect(() => {
    if (fields)
      announce?.(
        compareTwo
          ? __("RevisionsApp.ComparisonOfTheTwoRevisionsLoaded")
          : __("RevisionsApp.ComparisonLoaded"),
      );
  }, [fields, compareTwo, announce]);

  const go = useCallback(
    (next: Selection) => {
      setUnavailable(false);
      setSelection(next);
    },
    [setSelection],
  );

  const goTo = (index: number) => {
    const clamped = Math.max(0, Math.min(max, index));
    go({ compareTwo: false, from: clamped - 1, to: clamped });
  };

  // 两版模式下把手不能相交、不能重合（slide 里 values[0] === values[1] 时 return false）
  const moveHandle = (handle: "from" | "to", index: number) => {
    const clamped = Math.max(0, Math.min(max, index));
    if (!compareTwo) {
      goTo(clamped);
      return;
    }

    if (handle === "from") {
      if (clamped < to) go({ compareTwo: true, from: clamped, to });
    } else if (clamped > from) {
      go({ compareTwo: true, from, to: clamped });
    }
  };

  const toggleCompare = (on: boolean) => {
    if (on) {
      const nextTo = to === 0 ? Math.min(1, max) : to;
      go({ compareTwo: true, from: Math.max(0, nextTo - 1), to: nextTo });
    } else {
      go({ compareTwo: false, from: to - 1, to });
    }
  };

  // ───── 滑块：指针 ─────

  const indexAt = (clientX: number): number => {
    const slider = sliderRef.current;
    if (slider === null || max <= 0) return 0;
    const rect = slider.getBoundingClientRect();
    const zone = rect.width / max;
    return Math.max(0, Math.min(max, Math.floor((clientX - rect.left + zone / 2) / zone)));
  };

  const onSliderMove = (event: MouseEvent) => setHovered(indexAt(event.clientX));

  const onSliderEnter = () => {
    window.clearTimeout(hoverTimer.current);
    hoverTimer.current = window.setTimeout(() => setHovering(true), 100);
  };

  const onSliderLeave = () => {
    window.clearTimeout(hoverTimer.current);
    hoverTimer.current = window.setTimeout(() => setHovering(false), 800);
  };

  const placeDrag = (handle: "from" | "to", clientX: number) => {
    const rect = sliderRef.current?.getBoundingClientRect();
    if (!rect || max <= 0) return;
    const step = rect.width / max;
    const left = compareTwo && handle === "to" ? (from + 1) * step : 0;
    const right = compareTwo && handle === "from" ? (to - 1) * step : rect.width;
    const x = Math.max(left, Math.min(right, clientX - rect.left));
    setScrubbing({ handle, x });
    const index = indexAt(rect.left + x);
    setHovered(index);
    moveHandle(handle, index);
  };

  const startDrag = (event: PointerEvent, handle: "from" | "to") => {
    const slider = sliderRef.current;
    if (event.button !== 0 || drag.current !== null || slider === null) return;
    if (event.pointerType === "mouse") event.preventDefault();
    drag.current = { handle, pointerId: event.pointerId };
    slider.setPointerCapture(event.pointerId);
    slider.querySelector<HTMLElement>(handle === "from" ? ".npe-revs__handle.is-from" : ".npe-revs__handle:not(.is-from)")?.focus({ preventScroll: true });
    placeDrag(handle, event.clientX);
  };

  const moveDrag = (event: PointerEvent) => {
    const active = drag.current;
    if (active?.pointerId === event.pointerId) placeDrag(active.handle, event.clientX);
  };

  const stopDrag = (event: PointerEvent) => {
    if (drag.current?.pointerId !== event.pointerId) return;
    drag.current = null;
    const slider = sliderRef.current;
    if (slider?.hasPointerCapture(event.pointerId)) slider.releasePointerCapture(event.pointerId);
    setScrubbing(null); // 松手回到刻度上。
  };

  // 点轨道：离得近的那个把手跳过去并开始拖（jQuery UI 的 _mouseCapture）
  const onTrackDown = (event: PointerEvent) => {
    if ((event.target as Element | null)?.closest?.(".npe-revs__handle")) return;
    const index = indexAt(event.clientX);
    const handle = compareTwo && Math.abs(index - from) < Math.abs(index - to) ? "from" : "to";
    startDrag(event, handle);
  };

  // ───── 滑块：键盘 ─────

  const onHandleKey = (event: KeyboardEvent, handle: "from" | "to") => {
    const value = handle === "from" ? from : to;
    let next: number | null = null;
    switch (event.key) {
      case "ArrowLeft":
      case "ArrowDown":
        next = value - 1;
        break;
      case "ArrowRight":
      case "ArrowUp":
        next = value + 1;
        break;
      case "Home":
        next = 0;
        break;
      case "End":
        next = max;
        break;
      case "PageUp":
        next = value + pageStep(count);
        break;
      case "PageDown":
        next = value - pageStep(count);
        break;
      default:
        return;
    }

    event.preventDefault();
    moveHandle(handle, next);
  };

  // ───── 悬停提示：淡入 100ms、淡出 300ms（Tooltip.toggleVisibility） ─────

  const tooltipIndex = scrubbing !== null ? (scrubbing.handle === "from" ? from : to) : hovered;
  const tooltipVisible = !pinned && (scrubbing !== null || (hovering && hovered !== null));
  useLayoutEffect(() => {
    const tip = tooltipRef.current;
    if (tip === null) return;
    const opacity = Number(getComputedStyle(tip).opacity) || 0;
    const reduce =
      typeof window.matchMedia === "function" &&
      window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    for (const animation of tip.getAnimations?.() ?? []) animation.cancel();
    if (tooltipVisible) {
      tip.hidden = false;
      tip.style.opacity = "1";
      const duration = 100 - opacity * 100;
      if (!reduce && duration > 0 && typeof tip.animate === "function")
        tip.animate([{ opacity }, { opacity: 1 }], {
          duration,
          easing:
            "linear(0, 0.0062, 0.0245, 0.0545, 0.0955, 0.1464, 0.2061, 0.273, 0.3455, 0.4218, 0.5, 0.5782, 0.6545, 0.727, 0.7939, 0.8536, 0.9045, 0.9455, 0.9755, 0.9938, 1)",
        });
    } else if (!tip.hidden) {
      const duration = opacity * 300;
      tip.style.opacity = "0";
      if (!reduce && duration > 0 && typeof tip.animate === "function") {
        const animation = tip.animate([{ opacity }, { opacity: 0 }], {
          duration,
          easing:
            "linear(0, 0.0062, 0.0245, 0.0545, 0.0955, 0.1464, 0.2061, 0.273, 0.3455, 0.4218, 0.5, 0.5782, 0.6545, 0.727, 0.7939, 0.8536, 0.9045, 0.9455, 0.9755, 0.9938, 1)",
        });
        void animation.finished.then(
          () => {
            tip.hidden = true;
          },
          () => {},
        );
      } else {
        tip.hidden = true;
      }
    }
  }, [tooltipVisible]);

  // ───── 恢复 ─────

  const restoreDisabled = toPos.current || toPos.revisionId === null || restoring || loading || error || unavailable || restoreConflict;
  const restore = async () => {
    if (restoreDisabled || toPos.revisionId === null) return;
    setRestoring(true);
    try {
      if (revisionSource) await revisionSource.restore(toPos.revisionId);
      else {
        const base = `${context.apiBase}/content/${contentType}/${contentId}/revisions/${toPos.revisionId}/restore`;
        const query = toPos.autosave && toBody?.createdAt ? `?${new URLSearchParams({ revisionAt: toBody.createdAt })}` : "";
        await apiFetch(
          context,
          base + query,
          { method: "POST", body: {}, ifMatch: `W/"${payload.current.version}"`, fetcher },
        );
      }
      announce?.(__("RevisionsApp.Restored"));
      // 编辑页打开时弹一句（同静态页表单的闪存 cookie，toast.ts 读完就删）
      const item = payload.revisions.find((r) => r.id === toPos.revisionId);
      const message = (props.restoredMessage ?? __("RevisionsApp.RestoredToThatVersion")).replace(
        "{date}",
        item?.revisionDate ?? item?.dateShort ?? "",
      );
      document.cookie = `np_flash=${encodeURIComponent(JSON.stringify({ tone: "success", text: message }))}; path=/; max-age=300; samesite=lax`;
      (props.navigate ?? ((url) => window.location.assign(url)))(props.editUrl);
    } catch (failure) {
      if (failure instanceof ApiError && (failure.status === 409 || failure.status === 412))
        setRestoreConflict(true);
      else setError(true);
      setRestoring(false);
    }
  };

  // ───── 画 ─────

  const width = `${count * 50}px`;
  const percent = (index: number) => (max <= 0 ? 0 : (index / max) * 100);
  const handleLeft = (handle: "from" | "to") =>
    scrubbing !== null && scrubbing.handle === handle
      ? `${scrubbing.x}px`
      : `${percent(handle === "from" ? from : to)}%`;
  const tipPosition =
    tooltipIndex === null || tooltipIndex === undefined ? null : positions[tooltipIndex];
  const flipped =
    tooltipIndex !== null && tooltipIndex !== undefined && (tooltipIndex + 1) / count > 0.5;
  const tipStyle = (() => {
    const slider = sliderRef.current;
    const controls = controlsRef.current;
    if (slider === null || controls === null || tooltipIndex === null || tooltipIndex === undefined)
      return {};
    const s = slider.getBoundingClientRect();
    const c = controls.getBoundingClientRect();
    const x =
      scrubbing !== null ? s.left + scrubbing.x : s.left + (percent(tooltipIndex) / 100) * s.width;
    return flipped
      ? { right: `${Math.round(c.right - x)}px`, left: "auto" }
      : { left: `${Math.round(x - c.left)}px`, right: "auto" };
  })();

  return (
    <div
      class={`npe-revs${compareTwo ? " is-comparing" : ""}${loading ? " is-loading" : ""}${pinned ? " is-pinned" : ""}${error ? " has-error" : ""}`}
    >
      <div
        class="npe-revs__control-frame"
        ref={frameRef}
        style={pinned ? { height: `${controlsRef.current?.offsetHeight ?? 0}px` } : undefined}
      >
        <div class="npe-revs__controls" ref={controlsRef}>
          {count >= 3 && (
            <div class="npe-revs__toggle">
              <label class="np-check">
                <input
                  type="checkbox"
                  checked={compareTwo}
                  onChange={(event) => toggleCompare(event.currentTarget.checked)}
                />
                {__("RevisionsApp.CompareAnyTwoRevisions")}
              </label>
            </div>
          )}
          {!compareTwo && (
            <div class="npe-revs__buttons">
              <div class="npe-revs__prev">
                <button
                  type="button"
                  class="np-btn np-btn--sm"
                  disabled={to <= 0}
                  onClick={() => goTo(to - 1)}
                >
                  {__("RevisionsApp.Previous")}
                </button>
              </div>
              <div class="npe-revs__next">
                <button
                  type="button"
                  class="np-btn np-btn--sm"
                  disabled={to >= max}
                  onClick={() => goTo(to + 1)}
                >
                  {__("RevisionsApp.Next")}
                </button>
              </div>
            </div>
          )}
          <div
            class={`npe-revs__tooltip${flipped ? " is-flipped" : ""}`}
            ref={tooltipRef}
            hidden
            style={tipStyle}
            aria-hidden="true"
          >
            {tipPosition && <AuthorCard position={tipPosition} />}
            <div class="npe-revs__tooltip-arrow">
              <span />
            </div>
          </div>
          <div class="npe-revs__ticks" style={{ width }}>
            {positions.slice(0, -1).map((p, index) => (
              <div key={p.key} style={{ left: `${percent(index)}%` }} />
            ))}
          </div>
          <div class="np-sr">
            <h2>{__("RevisionsApp.SelectARevision")}</h2>
            <p id="npe-revs-help" hidden>
              {__("RevisionsApp.UseTheLeftAndRightArrowKeysToChangeRevisions")}
            </p>
          </div>
          <div
            class="npe-revs__slider"
            ref={sliderRef}
            style={{ width }}
            onPointerDown={onTrackDown}
            onPointerMove={moveDrag}
            onPointerUp={stopDrag}
            onPointerCancel={stopDrag}
            onLostPointerCapture={stopDrag}
            onMouseMove={onSliderMove}
            onMouseEnter={onSliderEnter}
            onMouseLeave={onSliderLeave}
          >
            {compareTwo && (
              <span
                class="npe-revs__handle is-from"
                tabIndex={0}
                role="button"
                aria-labelledby="npe-revs-from npe-revs-from-author"
                aria-describedby="npe-revs-help"
                style={{ left: handleLeft("from") }}
                onPointerDown={(event) => startDrag(event, "from")}
                onKeyDown={(event) => onHandleKey(event, "from")}
              />
            )}
            <span
              class={compareTwo ? "npe-revs__handle is-to" : "npe-revs__handle"}
              tabIndex={0}
              role="button"
              aria-labelledby="npe-revs-to npe-revs-to-author"
              aria-describedby="npe-revs-help"
              style={{ left: handleLeft("to") }}
              onPointerDown={(event) => startDrag(event, "to")}
              onKeyDown={(event) => onHandleKey(event, "to")}
            />
          </div>
          <div class="npe-revs__meta">
            {compareTwo && fromPos && (
              <div class="npe-revs__diff-meta npe-revs__diff-meta--from">
                <div class="npe-revs__diff-title">
                  <strong id="npe-revs-from">{__("RevisionsApp.From")}</strong>
                  <AuthorCard position={fromPos} labelId="npe-revs-from-author" />
                </div>
              </div>
            )}
            <div class="npe-revs__diff-meta npe-revs__diff-meta--to">
              <div class="npe-revs__diff-title">
                <strong id="npe-revs-to">{__("RevisionsApp.To")}</strong>
                <AuthorCard position={toPos} labelId="npe-revs-to-author" />
                <button
                  type="button"
                  class="np-btn np-btn--primary np-btn--sm npe-revs__restore"
                  disabled={restoreDisabled}
                  onClick={() => void restore()}
                >
                  {toPos.autosave
                    ? __("RevisionsApp.RestoreThisAutosave")
                    : __("RevisionsApp.RestoreThisRevision")}
                </button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div class="npe-revs__diff-frame">
        <div class="npe-revs__diff">
          <div class="npe-revs__loading" aria-hidden="true">
            <span class="np-spinner" />
          </div>
          {error && (
            <div class="npe-revs__error" role="alert">
              {__("RevisionsApp.AnErrorOccurredWhileLoadingTheComparisonPleaseReloadThe")}
            </div>
          )}
          {unavailable && <div class="npe-revs__error" role="alert">
            <p>{__("VisualRevision.Missing")}</p>
            <button type="button" class="np-btn" onClick={() => {
              const current = positions.findIndex((position) => position.current);
              go({ compareTwo: false, from: current - 1, to: current });
            }}>
              {__("RevisionsApp.ViewAvailableRevisions")}
            </button>
          </div>}
          {restoreConflict && <div class="npe-revs__error" role="alert">
            <p>{__("VisualRevision.RefreshBeforeRestore")}</p>
            <button type="button" class="np-btn" onClick={() => {
              writeSelectionUrl();
              window.location.reload();
            }}>{__("RevisionsApp.ReloadComparison")}</button>
          </div>}
          <div class="npe-revs__fields" aria-busy={loading ? "true" : "false"}>
            {fields && (
              <>
                <h2>{__("Decorations.Title")}</h2>
                {fields.titleChanged ? (
                  <DiffTable rows={fields.title} />
                ) : (
                  <table class="npe-revs__table">
                    <tbody>
                      <tr>
                        <td>{fields.plainTitle}</td>
                        <td class="npe-revs__middle" />
                        <td>{fields.plainTitle}</td>
                      </tr>
                    </tbody>
                  </table>
                )}
                {fields.content && (
                  <>
                    <h2>{__("CommandPalette.Content")}</h2>
                    <DiffTable rows={fields.content} />
                  </>
                )}
                {fields.excerpt && (
                  <>
                    <h2>{__("PostSummary.Excerpt")}</h2>
                    <DiffTable rows={fields.excerpt} />
                  </>
                )}
              </>
            )}
          </div>
        </div>
      </div>
    </div>
  );
}
