/**
 * 区块工具栏（E3）：浮在当前区块左上方——类型（点开变换 / 包进）、上移下移、对齐 / 宽度、更多。
 * 多选时换成多选条（E1）：数量、上移下移、包进分组、删除。
 */
import type { Command } from "prosemirror-state";
import { useLayoutEffect, useState } from "preact/hooks";
import {
  blockRange,
  blockSpan,
  blockTarget,
  definitionOf,
  duplicateBlocks,
  insertParagraph,
  moveBlocks,
  removeBlocks,
  setBlockAttr,
  transformBlock,
  transformOptions,
  wrapBlocks,
  type BlockTarget,
} from "../canvas/blocks";
import type { AttributeSchema } from "../schema/definitions";
import { Icon } from "../ui/icon";
import { DropMenu, SEPARATOR, menuLabel, type MenuItem } from "../ui/menu";
import { px, relativeRect } from "../ui/position";
import { useEditorState, type EditorStore } from "../ui/store";
import { copyBlocks, copyBlocksHtml } from "./clipboard";
import "./block-toolbar.css";

const ALIGN_LABELS: Readonly<Record<string, string>> = {
  none: "不对齐",
  left: "居左",
  center: "居中",
  right: "居右",
};

const WIDTH_LABELS: Readonly<Record<string, string>> = {
  none: "正文宽",
  wide: "宽",
  full: "通栏",
};

export interface BlockToolbarProps {
  readonly store: EditorStore;
  /** 定位用的容器（position: relative）。 */
  readonly container: HTMLElement | null;
  readonly announce: (text: string) => void;
}

interface Placement {
  readonly top: number;
  readonly left: number;
  readonly right: number;
}

function Sep() {
  return <span class="npe-bt__sep" />;
}

function IconButton(props: {
  readonly label: string;
  readonly icon: string;
  readonly disabled?: boolean;
  readonly onClick: () => void;
}) {
  return (
    <button
      type="button"
      class="np-icon-btn np-icon-btn--sm"
      aria-label={props.label}
      title={props.label}
      disabled={props.disabled}
      onMouseDown={(event) => event.preventDefault()}
      onClick={props.onClick}
    >
      <Icon name={props.icon} />
    </button>
  );
}

/** 区块工具栏。 */
export function BlockToolbar({ store, container, announce }: BlockToolbarProps) {
  const state = useEditorState(store);
  const { view, codec } = store.canvas;
  const range = blockRange(state);
  const target = range ? null : blockTarget(state);
  const anchorPos = range ? range.from : target?.pos;
  const [placement, setPlacement] = useState<Placement | null>(null);

  useLayoutEffect(() => {
    if (anchorPos === undefined || !container) {
      setPlacement(null);
      return;
    }
    const dom = view.nodeDOM(anchorPos);
    if (!(dom instanceof HTMLElement)) {
      setPlacement(null);
      return;
    }
    const rect = relativeRect(dom, container);
    // 第一块上面没地方（会盖住工具条）：放到区块（多选时是最后一块）下面
    const above = rect.top - 40;
    let below = rect.top + rect.height + 6;
    const multi = blockRange(state);
    if (multi) {
      const last = view.nodeDOM(multi.to - state.doc.child(multi.index + multi.count - 1).nodeSize);
      if (last instanceof HTMLElement) {
        const lastRect = relativeRect(last, container);
        below = lastRect.top + lastRect.height + 6;
      }
    }
    const next = {
      top: above < 0 ? below : above,
      left: rect.left - 2,
      right: container.clientWidth - (rect.left + rect.width) - 2,
    };
    setPlacement((current) =>
      current &&
      current.top === next.top &&
      current.left === next.left &&
      current.right === next.right
        ? current
        : next,
    );
  }, [state, anchorPos, container, view]);

  if (!placement) return null;

  const run = (command: Command, said?: string) => {
    if (!command(view.state, view.dispatch)) return;
    view.focus();
    if (said) announce(said);
  };
  const can = (command: Command) => command(view.state);
  const copy = async () => {
    const span = blockSpan(view.state);
    if (!span) return;
    announce((await copyBlocks(view, span)) ? "已复制" : "复制不了，请用 Ctrl C");
    view.focus();
  };
  const copyHtml = async () => {
    const span = blockSpan(view.state);
    if (!span) return;
    announce((await copyBlocksHtml(store, span)) ? "已复制 HTML" : "复制不了");
    view.focus();
  };

  if (range) {
    const label = `已选 ${range.count} 个区块`;
    return (
      <div
        class="npe-bt npe-bt--multi"
        role="toolbar"
        aria-label={label}
        style={{ top: px(placement.top), right: px(placement.right) }}
      >
        <span class="npe-bt__count">{range.count} 个区块</span>
        <Sep />
        <IconButton
          label="上移"
          icon="chevron-up"
          disabled={!can(moveBlocks(-1))}
          onClick={() => run(moveBlocks(-1), "已上移")}
        />
        <IconButton
          label="下移"
          icon="chevron-down"
          disabled={!can(moveBlocks(1))}
          onClick={() => run(moveBlocks(1), "已下移")}
        />
        <IconButton
          label="包进分组"
          icon="package"
          disabled={!can(wrapBlocks(codec, "core/group"))}
          onClick={() => run(wrapBlocks(codec, "core/group"), "已包进分组")}
        />
        <IconButton
          label="删除"
          icon="trash"
          onClick={() => run(removeBlocks, `已删除 ${range.count} 个区块`)}
        />
      </div>
    );
  }
  if (!target) return null;
  return (
    <SingleToolbar
      store={store}
      target={target}
      placement={placement}
      run={run}
      can={can}
      copy={copy}
      copyHtml={copyHtml}
    />
  );
}

interface SingleProps {
  readonly store: EditorStore;
  readonly target: BlockTarget;
  readonly placement: Placement;
  readonly run: (command: Command, said?: string) => void;
  readonly can: (command: Command) => boolean;
  readonly copy: () => void;
  readonly copyHtml: () => void;
}

function SingleToolbar({ store, target, placement, run, can, copy, copyHtml }: SingleProps) {
  const { view, codec } = store.canvas;
  const definition = definitionOf(codec, target.node.type);
  const title = definition?.title ?? String(target.node.attrs.type ?? "区块");
  const icon = definition?.icon ?? "code";
  const focus = () => view.focus();

  // 变换为 / 包进
  const transforms = definition ? transformOptions(codec, target) : [];
  const typeItems: MenuItem[] = [];
  if (transforms.length > 0) {
    typeItems.push(menuLabel("变换为"));
    for (const option of transforms)
      typeItems.push({
        id: option.name,
        label: option.title,
        icon: option.icon,
        checked: option.name === definition?.name,
        onSelect: () => run(transformBlock(codec, option.name), `已变成${option.title}`),
      });
  }
  const wraps: MenuItem[] = [];
  for (const name of ["core/group", "core/columns"] as const) {
    const wrapper = codec.definitions.get(name);
    if (!wrapper || !can(wrapBlocks(codec, name))) continue;
    wraps.push({
      id: `wrap:${name}`,
      label: wrapper.title,
      icon: wrapper.icon,
      onSelect: () => run(wrapBlocks(codec, name), `已包进${wrapper.title}`),
    });
  }
  if (wraps.length > 0) {
    if (typeItems.length > 0) typeItems.push(SEPARATOR);
    typeItems.push(menuLabel("包进"), ...wraps);
  }

  // 对齐 / 宽度（定义里有 align 属性才有）
  const align: AttributeSchema | undefined = definition?.attributes.align;
  const alignValues = align?.values ?? [];
  const current = String(target.node.attrs.align ?? align?.default ?? "");
  const alignItems: MenuItem[] = alignValues
    .filter((value) => value in ALIGN_LABELS)
    .map((value) => ({
      id: `align:${value}`,
      label: ALIGN_LABELS[value]!,
      checked: current === value,
      onSelect: () => run(setBlockAttr("align", value), `已${ALIGN_LABELS[value]}`),
    }));
  const hasWidth = alignValues.includes("wide") || alignValues.includes("full");
  const widthItems: MenuItem[] = hasWidth
    ? ["none", "wide", "full"]
        .filter((value) => alignValues.includes(value))
        .map((value) => ({
          id: `width:${value}`,
          label: WIDTH_LABELS[value]!,
          checked: current === value,
          onSelect: () => run(setBlockAttr("align", value), `宽度：${WIDTH_LABELS[value]}`),
        }))
    : [];

  const moreItems: MenuItem[] = [
    {
      id: "before",
      label: "在前面插入",
      icon: "chevron-up",
      kbd: "Ctrl Alt T",
      disabled: !can(insertParagraph("before")),
      onSelect: () => run(insertParagraph("before")),
    },
    {
      id: "after",
      label: "在后面插入",
      icon: "chevron-down",
      kbd: "Ctrl Alt Y",
      disabled: !can(insertParagraph("after")),
      onSelect: () => run(insertParagraph("after")),
    },
    SEPARATOR,
    { id: "copy", label: "复制", icon: "copy", kbd: "Ctrl C", onSelect: copy },
    {
      id: "duplicate",
      label: "重复一份",
      icon: "plus",
      kbd: "Ctrl Shift D",
      onSelect: () => run(duplicateBlocks, "已重复一份"),
    },
  ];
  if (store.context)
    moreItems.push({ id: "html", label: "复制 HTML", icon: "code", onSelect: copyHtml });
  moreItems.push(SEPARATOR, {
    id: "remove",
    label: "删除",
    icon: "trash",
    kbd: "Del",
    danger: true,
    onSelect: () => run(removeBlocks, `已删除${title}`),
  });

  return (
    <div
      class="npe-bt"
      role="toolbar"
      aria-label={title}
      style={{ top: px(placement.top), left: px(placement.left) }}
    >
      {typeItems.length > 0 ? (
        <DropMenu
          label={`${title}，${transforms.length > 0 ? "变换为" : "包进"}`}
          items={typeItems}
          buttonClass="np-btn np-btn--ghost np-btn--sm npe-bt__type"
          onClose={focus}
        >
          <Icon name={icon} />
          <Icon name="chevron-down" size={14} />
        </DropMenu>
      ) : (
        <span class="npe-bt__type npe-bt__type--static" title={title}>
          <Icon name={icon} />
        </span>
      )}
      <Sep />
      <IconButton
        label="上移"
        icon="chevron-up"
        disabled={!can(moveBlocks(-1))}
        onClick={() => run(moveBlocks(-1), "已上移")}
      />
      <IconButton
        label="下移"
        icon="chevron-down"
        disabled={!can(moveBlocks(1))}
        onClick={() => run(moveBlocks(1), "已下移")}
      />
      {(alignItems.length > 0 || widthItems.length > 0) && <Sep />}
      {alignItems.length > 0 && (
        <DropMenu label="对齐" icon="layout" items={alignItems} onClose={focus} />
      )}
      {widthItems.length > 0 && (
        <DropMenu
          label="宽度"
          items={widthItems}
          buttonClass="np-btn np-btn--ghost np-btn--sm"
          onClose={focus}
        >
          {WIDTH_LABELS[current] ?? "宽度"}
          <Icon name="chevron-down" size={14} />
        </DropMenu>
      )}
      <DropMenu label="更多" icon="more-v" items={moreItems} align="end" onClose={focus} />
    </div>
  );
}
