/**
 * 行内格式工具栏（E3「行内格式与链接」「更多格式」）：选中文字时浮在选区上方。
 * 只放最常用的六个，别的收进「更多」；链接按钮与 Ctrl K（props.linkRequest 加一）都开链接浮层。
 * 定位相对画布容器（容器 position: relative），量不出坐标时退到左上角，照样能用。
 */
import { __ } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useEffect, useRef, useState } from "preact/hooks";
import { toggleMark } from "prosemirror-commands";
import { NodeSelection } from "prosemirror-state";
import { blockTarget } from "../canvas/blocks";
import { fileWritable } from "../canvas/file";
import { FILE_NAME, FILE_DOWNLOAD } from "../schema/canvas";
import { canLink, canFormat, clearFormats, linkAt, markActive } from "../canvas/marks";
import { Icon } from "../ui/icon";
import { DropMenu, SEPARATOR, type MenuItem } from "../ui/menu";
import { clampLeft, rangeRect, type Rect } from "../ui/position";
import { useEditorState, type EditorStore } from "../ui/store";
import { LinkPopover } from "./LinkPopover";
import { formatOptions } from "./format-options";
import { LanguagePopover } from "./LanguagePopover";
import { imageEditable, useInlineImage } from "./InlineImage";
import { useInlineMath } from "./InlineMath";
import { canInsertFootnote, insertFootnote } from "../canvas/footnotes";
import "./inline-toolbar.css";

/** 工具栏高度：定位时从选区顶上抬这么多。 */
const BAR_HEIGHT = 40;
/** 工具栏估宽：只用来把 left 夹在容器里。 */
const BAR_WIDTH = 268;
/** 链接浮层挂在工具栏下面这么多。 */
const POPOVER_OFFSET = 44;

const ZERO: Rect = { top: 0, left: 0, width: 0, height: 0 };

export interface InlineToolbarProps {
  readonly store: EditorStore;
  /** 定位用的容器（画布那一层）。 */
  readonly container: HTMLElement | null;
  /** 外面要求开链接浮层：每按一次 Ctrl K 加一。 */
  readonly linkRequest: number;
  readonly announce?: ((text: string) => void) | undefined;
}

/** 行内格式工具栏。 */
export function InlineToolbar(props: InlineToolbarProps) {
  const state = useEditorState(props.store);
  const view = props.store.canvas.view;
  const [linkOpen, setLinkOpen] = useState(false);
  const [languageOpen, setLanguageOpen] = useState(false);
  const moreAnchor = useRef<HTMLDivElement>(null);
  const image = useInlineImage(
    props.store,
    view,
    state,
    moreAnchor.current?.querySelector("button") ?? null,
  );
  const seen = useRef(props.linkRequest);
  const math = useInlineMath(
    props.store,
    view,
    state,
    moreAnchor.current?.querySelector("button") ?? null,
  );

  const parent = state.selection.$from.parent;
  const fileLabel = [FILE_NAME, FILE_DOWNLOAD].includes(parent.type.name);
  const file = fileLabel ? blockTarget(state)?.node : null;
  const formattable = canFormat(state) && (!fileLabel || (!!file && fileWritable(view, file, [parent.type.name === FILE_NAME ? "fileName" : "downloadButtonText"])));
  const link = linkAt(state);
  const hasLink = link !== null;

  // Ctrl K：有选中的文字、或光标就在链接里才开
  useEffect(() => {
    if (props.linkRequest === seen.current) return;
    seen.current = props.linkRequest;
    if (!canLink(props.store.state)) return;
    setLinkOpen(true);
  }, [props.linkRequest, props.store]);

  // 选区挪到不能加格式、也不在链接里的地方：浮层跟着关
  useEffect(() => {
    if (!formattable && !hasLink) setLinkOpen(false);
  }, [formattable, hasLink]);

  const linkAllowed = canLink(state);
  const showLink = linkAllowed && linkOpen && (formattable || hasLink);
  if (!formattable && !showLink && !math.active) return null;

  const { from, to } = state.selection;
  let rect = ZERO;
  if (props.container) {
    try {
      rect = rangeRect(view, from, to, props.container);
    } catch {
      // jsdom / 还没排版的时候量不出坐标：当作左上角
    }
  }
  const width = props.container?.clientWidth ?? 0;
  const top = Math.max(0, rect.top - BAR_HEIGHT);
  const left = width > BAR_WIDTH ? clampLeft(rect.left, BAR_WIDTH, width) : 0;

  const toggle = (name: string) => {
    const type = state.schema.marks[name];
    if (!type) return;
    toggleMark(type)(view.state, view.dispatch);
    view.focus();
  };

  const active = (name: string) => {
    const type = state.schema.marks[name];
    return type ? markActive(state, type) : false;
  };

  const button = (name: string, label: string, body: ComponentChildren) => (
    <button
      type="button"
      class="np-icon-btn np-icon-btn--sm"
      aria-label={label}
      title={label}
      aria-pressed={active(name)}
      onMouseDown={(event) => event.preventDefault()}
      onClick={() => toggle(name)}
    >
      {body}
    </button>
  );

  const more: MenuItem[] = [
    ...formatOptions()
      .filter(
        (item) =>
          state.schema.marks[item.mark] ||
          (item.mark === "inlineImage" && state.schema.nodes.inlineImage) ||
          (item.mark === "inlineMath" && state.schema.nodes.inlineMath) ||
          (item.mark === "footnote" && state.schema.nodes.footnote),
      )
      .map((item) => ({
        label: item.label,
        ...(item.key ? { kbd: item.key } : {}),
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
            ? !props.store.media.canPick || !imageEditable(props.store, view)
            : item.mark === "inlineMath"
              ? !math.editable
              : item.mark === "footnote"
                ? !canInsertFootnote(props.store, view)
                : false,
        onSelect: () =>
          item.mark === "inlineImage"
            ? void image.insert()
            : item.mark === "inlineMath"
              ? void math.toggle()
              : item.mark === "footnote"
                ? void insertFootnote(props.store, view)
                : item.mark === "language" && !active("language")
                  ? setLanguageOpen(true)
                  : toggle(item.mark),
      })),
    SEPARATOR,
    {
      label: __("Main.ClearFormatting"),
      icon: "close",
      kbd: "Ctrl \\",
      onSelect: () => {
        clearFormats(view.state, view.dispatch);
        view.focus();
        props.announce?.(__("BlockFormats.FormattingCleared"));
      },
    },
  ];

  return (
    <>
      <div
        class="npe-it"
        role="toolbar"
        aria-label={__("Main.Format")}
        style={{ top: `${top}px`, left: `${left}px` }}
      >
        {button("strong", __("Main.Bold"), <Icon name="bold" />)}
        {button("em", __("Main.Italic"), <Icon name="italic" />)}
        {button(
          "underline",
          __("TypographyPanel.Underline"),
          <span class="npe-it__glyph npe-it__glyph--u">U</span>,
        )}
        {button(
          "strike",
          __("Main.Strikethrough"),
          <span class="npe-it__glyph npe-it__glyph--s">S</span>,
        )}
        <span class="npe-it__sep"></span>
        {linkAllowed && <button
          type="button"
          class="np-icon-btn np-icon-btn--sm"
          aria-label={__("Common.Link")}
          title={__("Common.Link")}
          aria-pressed={hasLink}
          aria-haspopup="dialog"
          aria-expanded={showLink}
          onMouseDown={(event) => event.preventDefault()}
          onClick={() => setLinkOpen(true)}
        >
          <Icon name="link" />
        </button>}
        {button("code", __("BlockFormats.InlineCode"), <Icon name="code" />)}
        <span class="npe-it__sep"></span>
        <div ref={moreAnchor}>
          <DropMenu
            label={__("InlineToolbar.MoreFormatting")}
            icon="more-v"
            align="end"
            items={more}
            onClose={() => view.focus()}
          />
        </div>
      </div>
      {languageOpen && (
        <LanguagePopover
          view={view}
          anchor={moreAnchor.current?.querySelector("button") ?? null}
          onClose={() => setLanguageOpen(false)}
        />
      )}
      {showLink && (
        <LinkPopover
          key={link ? `${link.from}-${link.to}` : "new"}
          store={props.store}
          top={top + POPOVER_OFFSET}
          left={left}
          announce={props.announce}
          onClose={() => setLinkOpen(false)}
        />
      )}
      {image.popover}
      {math.popover}
    </>
  );
}
