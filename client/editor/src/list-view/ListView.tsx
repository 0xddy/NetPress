/**
 * 列表视图（E4）：整篇的区块树。点一行选中画布里的区块，拖一行移动它；
 * 键盘 ↑↓ 走、←→ 折叠展开、回车选中、空格拿起放下、Esc 关。
 * 面板在画布左侧，定位由外面的容器负责；超过 300 行时多一个筛选框，并且只渲染可见的那些行。
 */
import { Fragment } from "preact";
import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import type { Command } from "prosemirror-state";
import { duplicateBlocks, moveBlocks, removeBlocks, selectBlockAt } from "../canvas/blocks";
import { Icon } from "../ui/icon";
import { DropMenu, SEPARATOR, type MenuItem } from "../ui/menu";
import { scrollBehavior } from "../ui/motion";
import { useEditorState, type EditorStore } from "../ui/store";
import { countWords } from "../ui/words";
import { buildTree, currentRowIndex, filterRows, type TreeRow } from "./tree";
import "./list-view.css";

/** 行高（窗口化按它算）。 */
const ROW = 34;
/** 树区高度。 */
const VIEWPORT = 520;
/** 超过这么多行才筛选与窗口化。 */
const LONG = 300;
/** 上下各多渲染几行。 */
const OVERSCAN = 10;

let seq = 0;

export interface ListViewProps {
  readonly store: EditorStore;
  readonly onClose: () => void;
  /** 说一句给读屏软件（选中、移动、删除之后）。 */
  readonly announce?: ((text: string) => void) | undefined;
}

/** 行上显示的名字（播报用）。 */
function nameOf(row: TreeRow): string {
  return row.kind !== "" ? row.kind : row.snippet !== "" ? row.snippet : "区块";
}

function stopFocusSteal(event: MouseEvent): void {
  event.preventDefault();
}

/** 列表视图面板。 */
export function ListView(props: ListViewProps) {
  const { store } = props;
  const view = store.canvas.view;
  const state = useEditorState(store);
  const uid = useMemo(() => `npe-lv-${++seq}`, []);
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(() => new Set<string>());
  const [query, setQuery] = useState("");
  const [cursor, setCursor] = useState<number | null>(null);
  const [grabbed, setGrabbed] = useState(false);
  const [scrollTop, setScrollTop] = useState(0);
  const [dragFrom, setDragFrom] = useState<number | null>(null);
  const [drop, setDrop] = useState<{ readonly index: number; readonly after: boolean } | null>(
    null,
  );
  const treeRef = useRef<HTMLDivElement>(null);

  const rows = useMemo(
    () => buildTree(store.canvas.codec, state.doc, collapsed),
    [store.canvas.codec, state.doc, collapsed],
  );
  const long = rows.length > LONG;
  const shown = long ? filterRows(rows, query) : rows;
  const selected = currentRowIndex(shown, state);
  const current = Math.min(cursor ?? selected, shown.length - 1);

  // 画布里换了选区：当前行跟着选区走
  useEffect(() => setCursor(null), [state.selection]);

  // 当前行滚进视野（jsdom 里没有 scrollIntoView）；开了「减少动态效果」就不平滑
  useEffect(() => {
    if (current < 0) return;
    const row = treeRef.current?.querySelector<HTMLElement>(`[data-row="${current}"]`);
    row?.scrollIntoView?.({ block: "nearest", behavior: scrollBehavior() });
  }, [current]);

  const run = (command: Command): boolean => command(view.state, view.dispatch);

  /** 选中某一行对应的画布区块。 */
  const pick = (index: number, focus: boolean): void => {
    const row = shown[index];
    if (!row) return;
    setCursor(index);
    if (run(selectBlockAt(row.pos))) props.announce?.(`已选中 ${nameOf(row)}`);
    if (focus) view.focus();
  };

  /** 先把那一行选成当前区块，再执行区块命令。 */
  const act = (row: TreeRow, command: Command, said: string): void => {
    run(selectBlockAt(row.pos));
    if (run(command)) {
      setCursor(null);
      props.announce?.(said);
    }
  };

  const setOpen = (row: TreeRow, open: boolean): void => {
    const id = row.id;
    if (!id || !row.expandable) return;
    setCollapsed((prev) => {
      const next = new Set(prev);
      if (open) next.delete(id);
      else next.add(id);
      return next;
    });
  };

  const anyExpanded = rows.some((row) => row.expandable && row.expanded);

  const toggleAll = (): void => {
    if (!anyExpanded) {
      setCollapsed(new Set<string>());
      return;
    }
    const ids = new Set<string>();
    for (const row of buildTree(store.canvas.codec, state.doc, new Set<string>()))
      if (row.expandable && row.id) ids.add(row.id);
    setCollapsed(ids);
  };

  /** 拿起之后 ↑↓ 移动这一行对应的区块。 */
  const nudge = (dir: -1 | 1): void => {
    const row = shown[current];
    if (!row) return;
    run(selectBlockAt(row.pos));
    if (run(moveBlocks(dir))) {
      setCursor(null);
      props.announce?.(dir < 0 ? "已上移" : "已下移");
    }
  };

  const grab = (): void => {
    const row = shown[current];
    if (!row) return;
    if (grabbed) {
      setGrabbed(false);
      props.announce?.("已放下");
      return;
    }
    run(selectBlockAt(row.pos));
    setGrabbed(true);
    props.announce?.(`拿起 ${nameOf(row)}`);
  };

  /** 把一行移到另一行前 / 后（只在同一层里）。 */
  const moveTo = (fromIndex: number, toIndex: number, after: boolean): void => {
    const source = shown[fromIndex];
    const target = shown[toIndex];
    if (!source || !target || source === target) return;
    const doc = view.state.doc;
    const $source = doc.resolve(source.pos);
    const $target = doc.resolve(target.pos);
    if ($source.depth !== $target.depth || $source.start() !== $target.start()) {
      props.announce?.("只能在同一层里移动");
      return;
    }
    const size = source.node.nodeSize;
    const at = after ? target.pos + target.node.nodeSize : target.pos;
    if (at === source.pos || at === source.pos + size) return;
    const tr = view.state.tr;
    tr.delete(source.pos, source.pos + size);
    const insert = tr.mapping.map(at);
    tr.insert(insert, doc.slice(source.pos, source.pos + size).content);
    view.dispatch(tr.scrollIntoView());
    run(selectBlockAt(insert));
    setCursor(null);
    props.announce?.(`已移动 ${nameOf(source)}`);
  };

  const onKeyDown = (event: KeyboardEvent): void => {
    const row = current >= 0 ? shown[current] : undefined;
    const go = (index: number): void => setCursor(Math.max(0, Math.min(index, shown.length - 1)));
    switch (event.key) {
      case "ArrowDown":
        if (grabbed) nudge(1);
        else go(current + 1);
        break;
      case "ArrowUp":
        if (grabbed) nudge(-1);
        else go(current <= 0 ? 0 : current - 1);
        break;
      case "ArrowRight":
        if (row?.expandable) setOpen(row, true);
        break;
      case "ArrowLeft":
        if (row?.expandable && row.expanded) setOpen(row, false);
        else if (row)
          for (let i = current - 1; i >= 0; i--)
            if (shown[i]!.depth < row.depth) {
              go(i);
              break;
            }
        break;
      case "Enter":
        if (grabbed) {
          setGrabbed(false);
          props.announce?.("已放下");
        } else pick(current, true);
        break;
      case " ":
        grab();
        break;
      case "Escape":
        props.onClose();
        break;
      default:
        return;
    }
    event.preventDefault();
  };

  // 窗口化：按 scrollTop 算可见区间，上下各多渲染 OVERSCAN 行，前后各垫一个撑高的占位
  let first = 0;
  let last = shown.length;
  if (shown.length > LONG) {
    first = Math.max(0, Math.floor(scrollTop / ROW) - OVERSCAN);
    last = Math.min(shown.length, first + Math.ceil(VIEWPORT / ROW) + OVERSCAN * 2);
    if (current >= 0) {
      first = Math.min(first, current);
      last = Math.max(last, current + 1);
    }
  }
  const pad = (height: number) => (
    <div class="npe-lv__pad" style={`height: ${height}px`} aria-hidden="true" />
  );

  const menuItems = (row: TreeRow): readonly MenuItem[] => [
    { label: "上移", icon: "chevron-up", onSelect: () => act(row, moveBlocks(-1), "已上移") },
    { label: "下移", icon: "chevron-down", onSelect: () => act(row, moveBlocks(1), "已下移") },
    { label: "重复一份", icon: "plus", onSelect: () => act(row, duplicateBlocks, "已重复一份") },
    SEPARATOR,
    {
      label: "删除",
      icon: "trash",
      danger: true,
      onSelect: () => act(row, removeBlocks, "已删除"),
    },
  ];

  const line = (row: TreeRow) => (
    <div class="npe-lv__line" style={`--d: ${row.depth}`} aria-hidden="true" />
  );

  const renderRow = (row: TreeRow, index: number) => {
    const dragging = dragFrom === index || (grabbed && index === current);
    return (
      <div
        class={`npe-lv__row${index === current ? " is-current" : ""}${dragging ? " is-drag" : ""}`}
        role="treeitem"
        key={row.id ?? `${row.pos}`}
        data-row={index}
        id={`${uid}-r${index}`}
        aria-level={row.depth + 1}
        aria-selected={index === current}
        aria-expanded={row.expandable ? row.expanded : undefined}
        style={`--d: ${row.depth}`}
        onMouseDown={stopFocusSteal}
        onClick={() => pick(index, true)}
        onDragOver={(event) => {
          if (dragFrom === null) return;
          event.preventDefault();
          const box = event.currentTarget.getBoundingClientRect();
          setDrop({ index, after: event.clientY > box.top + box.height / 2 });
        }}
        onDrop={(event) => {
          if (dragFrom === null) return;
          event.preventDefault();
          moveTo(dragFrom, index, drop?.index === index ? drop.after : false);
          setDragFrom(null);
          setDrop(null);
        }}
      >
        {row.expandable ? (
          <button
            type="button"
            class="npe-lv__chev"
            tabIndex={-1}
            aria-label={row.expanded ? "折叠" : "展开"}
            onMouseDown={stopFocusSteal}
            onClick={(event) => {
              event.stopPropagation();
              setOpen(row, !row.expanded);
            }}
          >
            <Icon name={row.expanded ? "chevron-down" : "chevron-right"} size={14} />
          </button>
        ) : (
          <span class="npe-lv__chev npe-lv__chev--leaf" />
        )}
        <Icon name={row.icon} />
        <span class="npe-lv__text">
          {row.kind !== "" && <span class="npe-lv__kind">{row.kind}</span>}
          {row.snippet !== "" && <span>{row.snippet}</span>}
        </span>
        {row.plugin && <span class="np-badge np-badge--outline">插件</span>}
        {row.unknown && <span class="np-badge np-badge--warning">原样保留</span>}
        <button
          type="button"
          class="np-grip np-grip--sm"
          aria-label="拖动"
          draggable={true}
          tabIndex={-1}
          onClick={(event) => event.stopPropagation()}
          onDragStart={(event) => {
            setDragFrom(index);
            event.dataTransfer?.setData("text/plain", nameOf(row));
            if (event.dataTransfer) event.dataTransfer.effectAllowed = "move";
          }}
          onDragEnd={() => {
            setDragFrom(null);
            setDrop(null);
          }}
        >
          <Icon name="grip" size={14} />
        </button>
        <span class="npe-lv__act" onClick={(event) => event.stopPropagation()}>
          <DropMenu
            label="更多"
            icon="more-v"
            align="end"
            items={menuItems(row)}
            onClose={() => treeRef.current?.focus()}
          />
        </span>
      </div>
    );
  };

  const words = countWords(state.doc.textContent);
  const filtered = long && query.trim() !== "";

  return (
    <div class="np-popover npe-lv" role="dialog" aria-label="列表视图">
      <div class="np-popover__head npe-lv__head">
        <span class="npe-lv__title">列表视图</span>
        <span class="np-spacer" />
        <button
          type="button"
          class="np-icon-btn np-icon-btn--sm"
          aria-label={anyExpanded ? "全部折叠" : "全部展开"}
          title={anyExpanded ? "全部折叠" : "全部展开"}
          onMouseDown={stopFocusSteal}
          onClick={toggleAll}
        >
          <Icon name={anyExpanded ? "chevron-up" : "chevron-down"} />
        </button>
        <button
          type="button"
          class="np-icon-btn np-icon-btn--sm"
          aria-label="关闭"
          title="关闭"
          onMouseDown={stopFocusSteal}
          onClick={props.onClose}
        >
          <Icon name="close" />
        </button>
      </div>
      {long && (
        <div class="npe-lv__filter">
          <div class="np-input-wrap np-input-wrap--icon">
            <span class="np-input-wrap__icon">
              <Icon name="search" />
            </span>
            <input
              class="np-input np-input--sm"
              type="search"
              value={query}
              aria-label="筛选区块"
              placeholder="筛选区块"
              onInput={(event) => {
                setQuery(event.currentTarget.value);
                setCursor(null);
                setScrollTop(0);
              }}
            />
          </div>
        </div>
      )}
      <p class="np-sr" id={`${uid}-hint`}>
        ↑ ↓ 走，← → 折叠展开，回车选中，空格拿起放下
      </p>
      <div
        class="npe-lv__tree"
        role="tree"
        aria-label="区块"
        aria-describedby={`${uid}-hint`}
        aria-activedescendant={current >= 0 ? `${uid}-r${current}` : undefined}
        tabIndex={0}
        ref={treeRef}
        onKeyDown={onKeyDown}
        onScroll={(event) => setScrollTop(event.currentTarget.scrollTop)}
        onDragLeave={() => setDrop(null)}
      >
        {first > 0 && pad(first * ROW)}
        {shown.slice(first, last).map((row, i) => {
          const index = first + i;
          const before = drop?.index === index && !drop.after;
          const after = drop?.index === index && drop.after;
          return (
            <Fragment key={row.id ?? `${row.pos}`}>
              {before && line(row)}
              {renderRow(row, index)}
              {after && line(row)}
            </Fragment>
          );
        })}
        {last < shown.length && pad((shown.length - last) * ROW)}
      </div>
      <div class="npe-lv__foot">
        <span>
          {filtered ? `${shown.length} / ${rows.length} 个区块` : `${rows.length} 个区块`}
        </span>
        {!filtered && <span>{words.toLocaleString("zh-CN")} 字</span>}
      </div>
    </div>
  );
}
