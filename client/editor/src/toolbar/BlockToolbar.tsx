import { SocialLinksTools } from "./SocialLinksTools";
import { postTemplateAllowsWidth } from "../canvas/query-navigation";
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
  insertAdjacentBlock,
  moveBlocks,
  removeBlocks,
  setBlockAttr,
  wrapBlocks,
  type BlockTarget,
} from "../canvas/blocks";
import { canChangeBlocks, lockAt } from "../canvas/locks";
import { CreatePatternDialog, type CreatePatternRequest } from "../patterns/CreatePatternDialog";
import { usePatternActions } from "../patterns/ResolvedPatternActions";
import { patternCreationSpan } from "../patterns/commands";
import type { AttributeSchema } from "../schema/definitions";
import { Icon } from "../ui/icon";
import { DropMenu, SEPARATOR, valueLabel, type MenuItem } from "../ui/menu";
import { px, relativeRect } from "../ui/position";
import { useEditorState, type EditorStore } from "../ui/store";
import { copyBlocks, copyBlocksHtml } from "./clipboard";
import { BlockLockDialog } from "./BlockLockDialog";
import { groupChoices, groupLayout } from "../inspector/layout/group-layout";
import { RssTools } from "./RssTools";
import { LayoutToolbar } from "./LayoutToolbar";
import { LinkPopover } from "./LinkPopover";
import { IconButton, Sep } from "./parts";
import { BlockSegment, type LinkEdit } from "./segments";
import { hasTransforms, typeMenuItems } from "./typeMenu";
import "./block-toolbar.css";

const ALIGN_LABELS: Readonly<Record<string, string>> = {
  get none() {
    return __("BlockToolbar.AlignNone");
  },
  get left() {
    return __("BlockToolbar.AlignLeft");
  },
  get center() {
    return __("Main.AlignCenter");
  },
  get right() {
    return __("BlockToolbar.AlignRight");
  },
};

const WIDTH_LABELS: Readonly<Record<string, string>> = {
  get none() {
    return __("BlockToolbar.ContentWidth");
  },
  get wide() {
    return __("Labels.Width");
  },
  get full() {
    return __("Labels.FullWidth");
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
  readonly onCreatePattern?: ((request: CreatePatternRequest) => void) | undefined;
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
  const patternActions = usePatternActions(store, target?.node ?? null, announce);
  const anchorPos = range ? range.from : target?.pos;
  const [placement, setPlacement] = useState<Placement | null>(null);
  // 「创建样板」对话框：打开时的范围（多选或当前区块）
  const [creating, setCreating] = useState<CreatePatternRequest | null>(null);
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
      const last = view.nodeDOM(
        multi.to - multi.parent.child(multi.index + multi.count - 1).nodeSize,
      );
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

  const openCreate = view.editable && store.canvas.patterns.canCreate && patternCreationSpan(codec, state)
    ? (opener?: HTMLElement, closeMenu?: () => void) => {
        const span = patternCreationSpan(codec, view.state);
        if (span) (onCreatePattern ?? setCreating)({ from: span.from, to: span.to, opener, closeMenu });
      }
    : undefined;
  const dialog = (
    <>
      {creating && (
        <CreatePatternDialog
          store={store}
          {...creating}
          onClose={() => setCreating(null)}
          announce={announce}
        />
      )}
      {locking && (
        <BlockLockDialog store={store} blockId={locking} onClose={() => setLocking(null)} />
      )}
      {patternActions.dialog}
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
    announce(
      (await copyBlocks(view, span))
        ? __("BlockToolbar.Copied")
        : __("BlockToolbar.CouldNotCopyUseCtrlC"),
    );
    view.focus();
  };
  const copyHtml = async () => {
    const span = blockSpan(view.state);
    if (!span) return;
    announce(
      (await copyBlocksHtml(store, span))
        ? __("BlockToolbar.HTMLCopied")
        : __("BlockToolbar.CouldNotCopy"),
    );
    view.focus();
  };

  if (range) {
    const label = sprintf(__("Create.BlocksSelected"), range.count);
    const moveLocked = !canChangeBlocks(state, range.from, range.to, "move");
    const removeLocked = !canChangeBlocks(state, range.from, range.to, "remove");
    return (
      <>
        <div
          class="npe-bt npe-bt--multi"
          role="toolbar"
          aria-label={label}
          style={{ top: px(placement.top), right: px(placement.right) }}
        >
          <span class="npe-bt__count">{sprintf(__("BlockToolbar.Blocks"), range.count)}</span>
          <Sep />
          {!moveLocked && (
            <>
              <IconButton
                label={__("ListView.MoveUp")}
                icon="chevron-up"
                disabled={!can(moveBlocks(-1))}
                onClick={() => run(moveBlocks(-1), __("Create.MovedUp"))}
              />
              <IconButton
                label={__("ListView.MoveDown")}
                icon="chevron-down"
                disabled={!can(moveBlocks(1))}
                onClick={() => run(moveBlocks(1), __("Create.MovedDown"))}
              />
            </>
          )}
          {!removeLocked && (
            <>
              {groupChoices("multiSelection").map((item) => (
                <IconButton
                  key={item.value}
                  label={item.label}
                  icon={item.value === "group" ? "package" : "layout"}
                  disabled={!can(wrapBlocks(codec, "core/group", groupLayout(null, item.value)!))}
                  onClick={() =>
                    run(
                      wrapBlocks(codec, "core/group", groupLayout(null, item.value)!),
                      __("BlockToolbar.WrappedInAGroup"),
                    )
                  }
                />
              ))}
            </>
          )}
          {openCreate && (
            <IconButton
              label={__("ListView.CreatePattern")}
              icon="layout"
              haspopup="dialog"
              onClick={() => openCreate()}
            />
          )}
          {!removeLocked && (
            <IconButton
              label={__("Common.Delete")}
              icon="trash"
              disabled={!can(removeBlocks)}
              onClick={() =>
                run(removeBlocks, sprintf(__("BlockToolbar.DeletedBlocks"), range.count))
              }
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
        patternItems={patternActions.items(target.node, target.pos).map(({ id, label, onSelect, closeOnSelect, hasPopup }) =>
          ({ id, label, onSelect, closeOnSelect, hasPopup }))}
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
  readonly createPattern?: MenuItem["onSelect"];
  readonly patternItems: readonly MenuItem[];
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
  patternItems,
  lockBlock,
  announce,
}: SingleProps) {
  const { view, codec } = store.canvas;
  const definition = definitionOf(codec, target.node.type);
  const title = definition?.title ?? String(target.node.attrs.type ?? __("InserterLibrary.Blocks"));
  const icon = definition?.icon ?? "code";
  const lock = lockAt(view.state, target.pos);
  const canLock = definition !== undefined && definition.supports?.lock !== false;
  const openLock = () => lockBlock(String(target.node.attrs.id));
  const focus = () => view.focus();

  // 属性模式的链接浮层（图片的链接、按钮的地址）：换了区块就关
  const [linkEdit, setLinkEdit] = useState<LinkEdit | null>(null);
  const targetId = String(target.node.attrs.id ?? target.pos);
  useEffect(() => setLinkEdit(null), [targetId, target.node.attrs.tagName]);

  // 变换为 / 包进（与检查器头部共用）
  const typeItems = typeMenuItems(codec, target, run, can);
  const transformable = hasTransforms(codec, target);

  // 对齐 / 宽度（定义里有 align 属性才有）
  const align: AttributeSchema | undefined = definition?.attributes.align;
  const alignValues = (align?.values ?? []).filter(value => definition?.name !== "core/post-template" || value === "none" || postTemplateAllowsWidth(view.state, target.pos, codec));
  const current = String(target.node.attrs.align ?? align?.default ?? "");
  const alignItems: MenuItem[] = alignValues
    .filter((value) => value in ALIGN_LABELS)
    .map((value) => ({
      id: `align:${value}`,
      label: ALIGN_LABELS[value]!,
      checked: current === value,
      onSelect: () =>
        run(setBlockAttr("align", value), sprintf(__("BlockToolbar.Applied"), ALIGN_LABELS[value])),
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
            run(
              setBlockAttr("align", value),
              sprintf(__("BlockToolbar.Width"), WIDTH_LABELS[value]),
            ),
        }))
    : [];

  const moreItems: MenuItem[] = [
    {
      id: "before",
      label: __("ListView.AddBefore"),
      icon: "chevron-up",
      kbd: "Ctrl Alt T",
      disabled: !can(insertAdjacentBlock(codec, "before")),
      onSelect: () => run(insertAdjacentBlock(codec, "before")),
    },
    {
      id: "after",
      label: __("ListView.AddAfter"),
      icon: "chevron-down",
      kbd: "Ctrl Alt Y",
      disabled: !can(insertAdjacentBlock(codec, "after")),
      onSelect: () => run(insertAdjacentBlock(codec, "after")),
    },
    SEPARATOR,
    { id: "copy", label: __("PublishPanel.Copy"), icon: "copy", kbd: "Ctrl C", onSelect: copy },
    {
      id: "duplicate",
      label: __("ListView.Duplicate"),
      icon: "plus",
      kbd: "Ctrl Shift D",
      disabled: !can(duplicateBlocks),
      onSelect: () => run(duplicateBlocks, __("ListView.Duplicated")),
    },
  ];
  if (store.context)
    moreItems.push({
      id: "html",
      label: __("BlockToolbar.CopyAsHTML"),
      icon: "code",
      onSelect: copyHtml,
    });
  if (createPattern)
    moreItems.push(SEPARATOR, {
      id: "pattern",
      label: __("ListView.CreatePattern"),
      icon: "layout",
      hasPopup: "dialog",
      closeOnSelect: false,
      onSelect: createPattern,
    });
  if (canLock)
    moreItems.push(SEPARATOR, {
      id: "lock",
      label: lock.move || lock.remove ? __("ListView.Unlock") : __("ListView.Locked"),
      icon: "lock",
      onSelect: openLock,
    });
  if (patternItems.length) moreItems.push(SEPARATOR, ...patternItems);
  if (!lock.remove)
    moreItems.push(SEPARATOR, {
      id: "remove",
      label: __("Common.Delete"),
      icon: "trash",
      kbd: "Del",
      danger: true,
      disabled: !can(removeBlocks),
      onSelect: () => run(removeBlocks, sprintf(__("ListView.Deleted"), title)),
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
          label={sprintf(
            __("BlockToolbar.Label"),
            title,
            transformable ? __("BlockToolbar.TransformTo") : __("BlockPanel.WrapIn"),
          )}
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
          <IconButton
            label={__("ListView.Unlock")}
            icon="lock"
            haspopup="dialog"
            onClick={openLock}
          />
        )
      ) : (
        <>
          <IconButton
            label={__("ListView.MoveUp")}
            icon="chevron-up"
            disabled={!can(moveBlocks(-1))}
            onClick={() => run(moveBlocks(-1), __("Create.MovedUp"))}
          />
          <IconButton
            label={__("ListView.MoveDown")}
            icon="chevron-down"
            disabled={!can(moveBlocks(1))}
            onClick={() => run(moveBlocks(1), __("Create.MovedDown"))}
          />
        </>
      )}
      {(alignItems.length > 0 || widthItems.length > 0) && <Sep />}
      {alignItems.length > 0 && (
        <DropMenu
          label={__("Announce.Alignment")}
          icon="layout"
          items={alignItems}
          onClose={focus}
        />
      )}
      {widthItems.length > 0 && (
        <DropMenu
          label={valueLabel(__("Common.Width"), WIDTH_LABELS[current])}
          items={widthItems}
          buttonClass="np-btn np-btn--ghost np-btn--sm"
          onClose={focus}
        >
          {WIDTH_LABELS[current] ?? __("Common.Width")}
          <Icon name="chevron-down" size={14} />
        </DropMenu>
      )}
      {["core/social-links", "core/social-link"].includes(definition?.name ?? "") && <SocialLinksTools store={store} node={target.node} />}
            {definition?.name === "core/rss" && <RssTools store={store} node={target.node} />}
      {definition && (
        <LayoutToolbar
          definition={definition}
          node={target.node}
          onChange={(value) => run(setBlockAttr("layout", value))}
          onClose={focus}
        />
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
      <DropMenu
        label={__("MoreMenu.Options")}
        icon="more-v"
        items={moreItems}
        align="end"
        onClose={focus}
      />
      {linkEdit && target.node.attrs.tagName !== "button" && (
        <LinkPopover
          store={store}
          top={40}
          left={0}
          label={linkEdit.label}
          value={linkEdit.value}
          newTab={linkEdit.newTab}
          newTabDisabled={linkEdit.newTabDisabled}
          nofollow={linkEdit.nofollow}
          nofollowDisabled={linkEdit.nofollowDisabled}
          onApply={linkEdit.onApply}
          onRemove={linkEdit.onRemove}
          announce={announce}
          onClose={() => setLinkEdit(null)}
        />
      )}
    </div>
  );
}
