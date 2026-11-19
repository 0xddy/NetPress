/**
 * 区块工具栏里的「文字格式」那一组（照 WordPress：把原来单独浮着的行内工具栏并进区块工具栏）：
 * 加粗、斜体、链接；「更多」按 WordPress 顺序呈现格式，并保留下划线与清除格式。
 * 链接按钮与 Ctrl K 都开链接浮层，快捷键请求由外壳保留到关闭。
 */
import { __ } from "@netpress/editor-sdk";
import { useEffect, useState } from "preact/hooks";
import { toggleMark } from "prosemirror-commands";
import { NodeSelection, TextSelection, type EditorState } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { canFormat, canLink, clearFormats, linkAt, markActive } from "../canvas/marks";
import type { MenuGroup } from "../app/components/DropdownMenu";
import type { EditorStore } from "../ui/store";
import { ToolbarButton, ToolbarGroup, ToolbarMenu } from "./ToolbarParts";
import { WpLinkPopover } from "./WpLinkPopover";
import { formatOptions } from "./format-options";
import { LanguagePopover } from "./LanguagePopover";
import { imageEditable, useInlineImage } from "./InlineImage";
import { useInlineMath } from "./InlineMath";
import { canInsertFootnote, insertFootnote } from "../canvas/footnotes";
import { nodeName } from "../schema/schema";

export interface BlockFormatsProps {
  readonly store: EditorStore;
  readonly state: EditorState;
  /** 独立引文视图；未提供时沿用主文档。 */
  readonly view?: EditorView | undefined;
  readonly allowCaret?: boolean | undefined;
  readonly popoverClass?: string | undefined;
  readonly hideLink?: boolean;
  readonly withoutInteractiveFormatting?: boolean;
  readonly linkRequested?: boolean | "pointer" | undefined;
  readonly onLinkClose?: (() => void) | undefined;
  readonly announce: (text: string) => void;
}

/** 文字格式组；这个区块不是富文本就不画。 */
export function BlockFormats({
  store,
  state,
  linkRequested,
  hideLink,
  withoutInteractiveFormatting,
  onLinkClose,
  announce,
  view: nestedView,
  allowCaret = false,
  popoverClass,
}: BlockFormatsProps) {
  const view = nestedView ?? store.canvas.view;
  const [linkOpen, setLinkOpen] = useState(false);
  const [languageOpen, setLanguageOpen] = useState(false);
  const [moreAnchor, setMoreAnchor] = useState<HTMLDivElement | null>(null);
  const [linkButton, setLinkButton] = useState<HTMLDivElement | null>(null);
  const image = useInlineImage(
    store,
    view,
    state,
    moreAnchor?.querySelector("button") ?? null,
    popoverClass,
  );

  const formattable =
    store.canvas.view.editable &&
    (!nestedView || nestedView.editable) &&
    (canFormat(state) ||
      (allowCaret &&
        state.selection.empty &&
        state.selection.$from.parent.inlineContent &&
        state.selection.$from.parent.type.spec.marks !== ""));
  const math = useInlineMath(
    store,
    view,
    state,
    moreAnchor?.querySelector("button") ?? null,
    popoverClass,
  );
  const link = linkAt(state);
  const hasLink = link !== null;
  const editable = view.editable && store.canvas.view.editable;
  const linkable = editable && canLink(state);

  // 选区挪到不能加格式、也不在链接里的地方：浮层跟着关
  useEffect(() => {
    if (!editable || (!hasLink && (!linkable || linkRequested === "pointer"))) {
      setLinkOpen(false);
      if (linkRequested) onLinkClose?.();
    }
  }, [editable, linkable, hasLink, linkRequested, onLinkClose]);

  const closeLink = () => {
    setLinkOpen(false);
    onLinkClose?.();
    if (nestedView && !view.isDestroyed) view.focus();
  };
  const showLink = linkOpen || linkRequested;

  const active = (name: string) => {
    const type = state.schema.marks[name];
    return type ? markActive(state, type) : false;
  };
  const toggle = (name: string) => {
    const type = state.schema.marks[name];
    if (!type) return;
    toggleMark(type)(view.state, view.dispatch);
    view.focus();
  };

  const moreGroups: readonly MenuGroup[] = [
    {
      items: formatOptions()
        .filter((item) => item.mark !== "footnote" || (!withoutInteractiveFormatting && state.selection.$from.parent.type.name !== nodeName("core/read-more")))
        .filter(
          (item) =>
            state.schema.marks[item.mark] !== undefined ||
            (item.mark === "inlineImage" && state.schema.nodes.inlineImage) ||
            (item.mark === "inlineMath" && state.schema.nodes.inlineMath) ||
            (item.mark === "footnote" && state.schema.nodes.footnote),
        )
        .map((item) => ({
          id: item.mark,
          label: item.label,
          shortcut: item.key,
          checked:
            item.mark === "inlineImage"
              ? state.selection instanceof NodeSelection &&
                state.selection.node.type.name === "inlineImage"
              : item.mark === "inlineMath"
                ? math.active
                : item.mark === "footnote"
                  ? state.selection instanceof NodeSelection &&
                    state.selection.node.type.name === "footnote"
                  : active(item.mark),
          disabled:
            item.mark === "inlineImage"
              ? !store.media.canPick || !imageEditable(store, view)
              : item.mark === "inlineMath"
                ? !math.editable
                : item.mark === "footnote"
                  ? !canInsertFootnote(store, view)
                  : !formattable,
          onSelect: () =>
            item.mark === "inlineImage"
              ? void image.insert()
              : item.mark === "inlineMath"
                ? void math.toggle()
                : item.mark === "footnote"
                  ? void insertFootnote(store, view)
                  : item.mark === "language" && !active("language")
                    ? setLanguageOpen(true)
                    : toggle(item.mark),
        })),
    },
    {
      items: [
        {
          id: "underline",
          label: __("TypographyPanel.Underline"),
          shortcut: "Ctrl+U",
          checked: active("underline"),
          disabled: !formattable,
          onSelect: () => toggle("underline"),
        },
        {
          id: "clear",
          label: __("Main.ClearFormatting"),
          shortcut: "Ctrl+\\",
          disabled: !formattable,
          onSelect: () => {
            clearFormats(view.state, view.dispatch);
            view.focus();
            announce(__("BlockFormats.FormattingCleared"));
          },
        },
      ].filter((item) => item.id !== "underline" || !!state.schema.marks.underline),
    },
  ];

  return (
    <ToolbarGroup
      class="npe-wbt__group--formats"
      onMouseDownCapture={() => {
        const selection = view.dom.ownerDocument.getSelection();
        if (
          view.composing ||
          !view.hasFocus() ||
          !(view.state.selection instanceof TextSelection) ||
          !selection?.anchorNode ||
          !selection.focusNode ||
          selection.isCollapsed ||
          !view.dom.contains(selection.anchorNode) ||
          !view.dom.contains(selection.focusNode)
        )
          return;
        // 菜单获得焦点前，接收浏览器尚未派发的最后一次文字选区变化。
        const anchor = view.posAtDOM(selection.anchorNode, selection.anchorOffset);
        const head = view.posAtDOM(selection.focusNode, selection.focusOffset);
        if (anchor !== view.state.selection.anchor || head !== view.state.selection.head)
          view.dispatch(
            view.state.tr.setSelection(TextSelection.create(view.state.doc, anchor, head)),
          );
      }}
    >
      <ToolbarButton
        label={__("Main.Bold")}
        shortcut="Ctrl+B"
        icon="format-bold"
        pressed={active("strong")}
        disabled={!formattable}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => toggle("strong")}
      />
      <ToolbarButton
        label={__("Main.Italic")}
        shortcut="Ctrl+I"
        icon="format-italic"
        pressed={active("em")}
        disabled={!formattable}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => toggle("em")}
      />
      {!hideLink && !withoutInteractiveFormatting && (
        <div class="npe-wbt__menu" ref={setLinkButton}>
          <ToolbarButton
            label={__("Common.Link")}
            shortcut="Ctrl+K"
            icon="link"
            pressed={hasLink}
            disabled={!editable || (!linkable && !hasLink)}
            aria-haspopup="dialog"
            aria-expanded={Boolean(showLink)}
            onMouseDown={(event) => event.preventDefault()}
            onClick={() => (showLink ? closeLink() : setLinkOpen(true))}
          />
          {showLink && (
            <WpLinkPopover
              key={link ? `${link.from}-${link.to}` : "new"}
              store={store}
              view={view}
              state={state}
              insertAtCaret
              inlineOptions={!nestedView}
              openedFromCanvas={Boolean(linkRequested)}
              focusPreview={linkRequested !== "pointer"}
              class={popoverClass}
              anchor={linkButton?.querySelector("button") ?? null}
              announce={announce}
              onClose={closeLink}
            />
          )}
        </div>
      )}
      <div ref={setMoreAnchor}>
        <ToolbarMenu
          label={__("Common.More")}
          icon="chevron-down"
          placement="bottom-end"
          groups={moreGroups}
          popoverClass={popoverClass}
          onClose={() => view.focus()}
        />
      </div>
      {languageOpen && (
        <LanguagePopover
          view={view}
          anchor={moreAnchor?.querySelector("button") ?? null}
          class={popoverClass}
          onClose={() => setLanguageOpen(false)}
        />
      )}
      {image.popover}
      {math.popover}
    </ToolbarGroup>
  );
}
