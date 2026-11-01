/**
 * 区块工具栏（E3）：浮在当前区块左上方——类型（点开变换 / 包进）、上移下移、对齐 / 宽度、选项。
 * 多选时换成多选条（E1）：数量、上移下移、组合、创建新样板、删除。
 * 「选项」与多选条里的「创建新样板」打开 CreatePatternDialog（有宿主才有）。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Command } from "prosemirror-state";
import { useEffect, useLayoutEffect, useState } from "preact/hooks";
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
  wrapBlocks,
  type BlockTarget,
} from "../canvas/blocks";
import { canChangeBlocks, lockAt } from "../canvas/locks";
import { CreatePatternDialog } from "../patterns/CreatePatternDialog";
import type { AttributeSchema } from "../schema/definitions";
import { Icon } from "../ui/icon";
import { DropMenu, SEPARATOR, valueLabel, type MenuItem } from "../ui/menu";
import { px, relativeRect } from "../ui/position";
import { useEditorState, type EditorStore } from "../ui/store";
import { copyBlocks, copyBlocksHtml } from "./clipboard";
import { BlockLockDialog } from "./BlockLockDialog";
import { LinkPopover } from "./LinkPopover";
import { IconButton, Sep } from "./parts";
import { BlockSegment, type LinkEdit } from "./segments";
import { hasTransforms, typeMenuItems } from "./typeMenu";
import "./block-toolbar.css";

const ALIGN_LABELS: Readonly<Record<string, string>> = {
  get none() {
    return __("不对齐");
  },
  get left() {
    return __("居左");
  },
  get center() {
    return __("居中");
  },
  get right() {
    return __("居右");
  },
};

const WIDTH_LABELS: Readonly<Record<string, string>> = {
  get none() {
    return __("正文宽");
  },
  get wide() {
    return __("宽");
  },
  get full() {
    return __("通栏");
  },
};

export interface BlockToolbarProps {
  readonly store: EditorStore;
  /** 定位用的容器（position: relative）。 */
  readonly container: HTMLElement | null;
  readonly announce: (text: string) => void;
  /**
   * 打开「创建新样板」：外壳给了就交给外壳画对话框（工具栏会随焦点进出卸掉，对话框不能挂在它里面）；
   * 不给就在工具栏自己里面画（单测）。
   */
  readonly onCreatePattern?:
    ((span: { readonly from: number; readonly to: number }) => void) | undefined;
  /** 外壳接管锁定弹窗；未提供时在本地显示，供独立使用与测试。 */
  readonly onLockBlock?: ((id: string) => void) | undefined;
}

interface Placement {
  readonly top: number;
  readonly left: number;
  readonly right: number;
}

/** 区块工具栏。 */
export function BlockToolbar({
  store,
  container,
  announce,
  onCreatePattern,
  onLockBlock,
}: BlockToolbarProps) {
  const state = useEditorState(store);
  const { view, codec } = store.canvas;
  const range = blockRange(state);
  const target = range ? null : blockTarget(state);
  const anchorPos = range ? range.from : target?.pos;
  const [placement, setPlacement] = useState<Placement | null>(null);
  // 「创建样板」对话框：打开时的范围（多选或当前区块）
  const [creating, setCreating] = useState<{ from: number; to: number } | null>(null);
  const [locking, setLocking] = useState<string | null>(null);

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

  const openCreate = store.canvas.patterns.available
    ? () => {
        const span = blockSpan(view.state);
        if (span) (onCreatePattern ?? setCreating)({ from: span.from, to: span.to });
      }
    : undefined;
  const dialog = (
    <>
      {creating && (
        <CreatePatternDialog
          store={store}
          from={creating.from}
          to={creating.to}
          onClose={() => setCreating(null)}
          announce={announce}
        />
      )}
      {locking && (
        <BlockLockDialog store={store} blockId={locking} onClose={() => setLocking(null)} />
      )}
    </>
  );

  const run = (command: Command, said?: string) => {
    if (!command(view.state, view.dispatch)) return;
    view.focus();
    if (said) announce(said);
  };
  const can = (command: Command) => command(view.state);
  const copy = async () => {
    const span = blockSpan(view.state);
    if (!span) return;
    announce((await copyBlocks(view, span)) ? __("已复制") : __("复制不了，请用 Ctrl C"));
    view.focus();
  };
  const copyHtml = async () => {
    const span = blockSpan(view.state);
    if (!span) return;
    announce((await copyBlocksHtml(store, span)) ? __("已复制 HTML") : __("复制不了"));
    view.focus();
  };

  if (range) {
    const label = sprintf(__("已选 {0} 个区块"), range.count);
    const moveLocked = !canChangeBlocks(state.doc, range.from, range.to, "move");
    const removeLocked = !canChangeBlocks(state.doc, range.from, range.to, "remove");
    return (
      <>
        <div
          class="npe-bt npe-bt--multi"
          role="toolbar"
          aria-label={label}
          style={{ top: px(placement.top), right: px(placement.right) }}
        >
          <span class="npe-bt__count">{sprintf(__("{0} 个区块"), range.count)}</span>
          <Sep />
          {!moveLocked && (
            <>
              <IconButton
                label={__("上移")}
                icon="chevron-up"
                disabled={!can(moveBlocks(-1))}
                onClick={() => run(moveBlocks(-1), __("已上移"))}
              />
              <IconButton
                label={__("下移")}
                icon="chevron-down"
                disabled={!can(moveBlocks(1))}
                onClick={() => run(moveBlocks(1), __("已下移"))}
              />
            </>
          )}
          {!removeLocked && (
            <IconButton
              label={__("组合")}
              icon="package"
              disabled={!can(wrapBlocks(codec, "core/group"))}
              onClick={() => run(wrapBlocks(codec, "core/group"), __("已包进分组"))}
            />
          )}
          {openCreate && (
            <IconButton
              label={__("创建新样板")}
              icon="layout"
              haspopup="dialog"
              onClick={openCreate}
            />
          )}
          {!removeLocked && (
            <IconButton
              label={__("删除")}
              icon="trash"
              disabled={!can(removeBlocks)}
              onClick={() => run(removeBlocks, sprintf(__("已删除 {0} 个区块"), range.count))}
            />
          )}
        </div>
        {dialog}
      </>
    );
  }
  if (!target) return null;
  return (
    <>
      <SingleToolbar
        store={store}
        target={target}
        placement={placement}
        run={run}
        can={can}
        copy={copy}
        copyHtml={copyHtml}
        createPattern={openCreate}
        lockBlock={onLockBlock ?? setLocking}
        announce={announce}
      />
      {dialog}
    </>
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
  /** 打开「创建新样板」；没有宿主时不给（「选项」里不列）。 */
  readonly createPattern?: (() => void) | undefined;
  readonly lockBlock: (id: string) => void;
  readonly announce: (text: string) => void;
}

function SingleToolbar({
  store,
  target,
  placement,
  run,
  can,
  copy,
  copyHtml,
  createPattern,
  lockBlock,
  announce,
}: SingleProps) {
  const { view, codec } = store.canvas;
  const definition = definitionOf(codec, target.node.type);
  const title = definition?.title ?? String(target.node.attrs.type ?? __("区块"));
  const icon = definition?.icon ?? "code";
  const lock = lockAt(view.state.doc, target.pos);
  const canLock = definition !== undefined && definition.supports?.lock !== false;
  const openLock = () => lockBlock(String(target.node.attrs.id));
  const focus = () => view.focus();

  // 属性模式的链接浮层（图片的链接、按钮的地址）：换了区块就关
  const [linkEdit, setLinkEdit] = useState<LinkEdit | null>(null);
  const targetId = String(target.node.attrs.id ?? target.pos);
  useEffect(() => setLinkEdit(null), [targetId]);

  // 变换为 / 包进（与检查器头部共用）
  const typeItems = typeMenuItems(codec, target, run, can);
  const transformable = hasTransforms(codec, target);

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
      onSelect: () => run(setBlockAttr("align", value), sprintf(__("已{0}"), ALIGN_LABELS[value])),
    }));
  const hasWidth = alignValues.includes("wide") || alignValues.includes("full");
  const widthItems: MenuItem[] = hasWidth
    ? ["none", "wide", "full"]
        .filter((value) => alignValues.includes(value))
        .map((value) => ({
          id: `width:${value}`,
          label: WIDTH_LABELS[value]!,
          checked: current === value,
          onSelect: () =>
            run(setBlockAttr("align", value), sprintf(__("宽度：{0}"), WIDTH_LABELS[value])),
        }))
    : [];

  const moreItems: MenuItem[] = [
    {
      id: "before",
      label: __("在之前添加"),
      icon: "chevron-up",
      kbd: "Ctrl Alt T",
      disabled: !can(insertParagraph("before")),
      onSelect: () => run(insertParagraph("before")),
    },
    {
      id: "after",
      label: __("在之后添加"),
      icon: "chevron-down",
      kbd: "Ctrl Alt Y",
      disabled: !can(insertParagraph("after")),
      onSelect: () => run(insertParagraph("after")),
    },
    SEPARATOR,
    { id: "copy", label: __("复制"), icon: "copy", kbd: "Ctrl C", onSelect: copy },
    {
      id: "duplicate",
      label: __("创建副本"),
      icon: "plus",
      kbd: "Ctrl Shift D",
      disabled: !can(duplicateBlocks),
      onSelect: () => run(duplicateBlocks, __("已重复一份")),
    },
  ];
  if (store.context)
    moreItems.push({ id: "html", label: __("复制 HTML"), icon: "code", onSelect: copyHtml });
  if (createPattern)
    moreItems.push(SEPARATOR, {
      id: "pattern",
      label: __("创建新样板"),
      icon: "layout",
      onSelect: createPattern,
    });
  if (canLock)
    moreItems.push(SEPARATOR, {
      id: "lock",
      label: lock.move || lock.remove ? __("解锁") : __("锁定"),
      icon: "lock",
      onSelect: openLock,
    });
  if (!lock.remove)
    moreItems.push(SEPARATOR, {
      id: "remove",
      label: __("删除"),
      icon: "trash",
      kbd: "Del",
      danger: true,
      disabled: !can(removeBlocks),
      onSelect: () => run(removeBlocks, sprintf(__("已删除{0}"), title)),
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
          label={sprintf(__("{0}，{1}"), title, transformable ? __("变换为") : __("包进"))}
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
      {lock.move ? (
        canLock && (
          <IconButton label={__("解锁")} icon="lock" haspopup="dialog" onClick={openLock} />
        )
      ) : (
        <>
          <IconButton
            label={__("上移")}
            icon="chevron-up"
            disabled={!can(moveBlocks(-1))}
            onClick={() => run(moveBlocks(-1), __("已上移"))}
          />
          <IconButton
            label={__("下移")}
            icon="chevron-down"
            disabled={!can(moveBlocks(1))}
            onClick={() => run(moveBlocks(1), __("已下移"))}
          />
        </>
      )}
      {(alignItems.length > 0 || widthItems.length > 0) && <Sep />}
      {alignItems.length > 0 && (
        <DropMenu label={__("对齐")} icon="layout" items={alignItems} onClose={focus} />
      )}
      {widthItems.length > 0 && (
        <DropMenu
          label={valueLabel(__("宽度"), WIDTH_LABELS[current])}
          items={widthItems}
          buttonClass="np-btn np-btn--ghost np-btn--sm"
          onClose={focus}
        >
          {WIDTH_LABELS[current] ?? __("宽度")}
          <Icon name="chevron-down" size={14} />
        </DropMenu>
      )}
      {definition && (
        <BlockSegment
          store={store}
          target={target}
          definition={definition}
          run={run}
          can={can}
          announce={announce}
          openLink={setLinkEdit}
        />
      )}
      <DropMenu label={__("选项")} icon="more-v" items={moreItems} align="end" onClose={focus} />
      {linkEdit && (
        <LinkPopover
          store={store}
          top={40}
          left={0}
          label={linkEdit.label}
          value={linkEdit.value}
          newTab={linkEdit.newTab}
          onApply={linkEdit.onApply}
          onRemove={linkEdit.onRemove}
          announce={announce}
          onClose={() => setLinkEdit(null)}
        />
      )}
    </div>
  );
}
