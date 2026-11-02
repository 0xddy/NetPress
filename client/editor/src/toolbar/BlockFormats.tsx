/**
 * 区块工具栏里的「文字格式」那一组（照 WordPress：把原来单独浮着的行内工具栏并进区块工具栏）：
 * 加粗、斜体、链接，再一个「更多」⌄ 收起下划线、行内代码、删除线、高亮、上标、下标、清除格式。
 * 链接按钮与 Ctrl K 都开链接浮层，快捷键请求由外壳保留到关闭。
 */
import { __ } from "@netpress/editor-sdk";
import { useEffect, useState } from "preact/hooks";
import { toggleMark } from "prosemirror-commands";
import type { EditorState } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { canFormat, clearFormats, linkAt, markActive } from "../canvas/marks";
import type { MenuGroup } from "../app/components/DropdownMenu";
import type { EditorStore } from "../ui/store";
import { ToolbarButton, ToolbarGroup, ToolbarMenu } from "./ToolbarParts";
import { WpLinkPopover } from "./WpLinkPopover";

export interface BlockFormatsProps {
  readonly store: EditorStore;
  readonly state: EditorState;
  /** 独立引文视图；未提供时沿用主文档。 */
  readonly view?: EditorView | undefined;
  readonly allowCaret?: boolean | undefined;
  readonly popoverClass?: string | undefined;
  readonly hideLink?: boolean;
  readonly linkRequested?: boolean | undefined;
  readonly onLinkClose?: (() => void) | undefined;
  readonly announce: (text: string) => void;
}

/** 「更多」里的格式：标记名 → 名字与快捷键。 */
const MORE_FORMATS: readonly {
  readonly mark: string;
  readonly label: string;
  readonly key?: string;
}[] = [
  {
    mark: "underline",
    get label() {
      return __("TypographyPanel.Underline");
    },
    key: "Ctrl+U",
  },
  {
    mark: "code",
    get label() {
      return __("BlockFormats.InlineCode");
    },
    key: "Shift+Alt+X",
  },
  {
    mark: "strike",
    get label() {
      return __("Main.Strikethrough");
    },
    key: "Shift+Alt+D",
  },
  {
    mark: "mark",
    get label() {
      return __("BlockFormats.Highlight");
    },
  },
  {
    mark: "sup",
    get label() {
      return __("BlockFormats.Superscript");
    },
  },
  {
    mark: "sub",
    get label() {
      return __("BlockFormats.Subscript");
    },
  },
];

/** 文字格式组；这个区块不是富文本就不画。 */
export function BlockFormats({
  store,
  state,
  linkRequested,
  hideLink,
  onLinkClose,
  announce,
  view: nestedView,
  allowCaret = false,
  popoverClass,
}: BlockFormatsProps) {
  const view = nestedView ?? store.canvas.view;
  const [linkOpen, setLinkOpen] = useState(false);
  const [linkButton, setLinkButton] = useState<HTMLDivElement | null>(null);

  const formattable =
    (!nestedView || nestedView.editable) &&
    (canFormat(state) ||
      (allowCaret &&
        state.selection.empty &&
        state.selection.$from.parent.inlineContent &&
        state.selection.$from.parent.type.spec.marks !== ""));
  const link = linkAt(state);
  const hasLink = link !== null;

  // 选区挪到不能加格式、也不在链接里的地方：浮层跟着关
  useEffect(() => {
    if (!formattable && !hasLink) {
      setLinkOpen(false);
      if (linkRequested) onLinkClose?.();
    }
  }, [formattable, hasLink, linkRequested, onLinkClose]);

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
      items: MORE_FORMATS.filter((item) => state.schema.marks[item.mark] !== undefined).map(
        (item) => ({
          id: item.mark,
          label: item.label,
          shortcut: item.key,
          checked: active(item.mark),
          disabled: !formattable,
          onSelect: () => toggle(item.mark),
        }),
      ),
    },
    {
      items: [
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
      ],
    },
  ];

  return (
    <ToolbarGroup class="npe-wbt__group--formats">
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
      {!hideLink && (
        <div class="npe-wbt__menu" ref={setLinkButton}>
          <ToolbarButton
            label={__("Common.Link")}
            shortcut="Ctrl+K"
            icon="link"
            pressed={hasLink}
            disabled={!formattable && !hasLink}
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
              insertAtCaret={allowCaret}
              class={popoverClass}
              anchor={linkButton?.querySelector("button") ?? null}
              announce={announce}
              onClose={closeLink}
            />
          )}
        </div>
      )}
      <ToolbarMenu
        label={__("Common.More")}
        icon="chevron-down"
        placement="bottom-end"
        groups={moreGroups}
        popoverClass={popoverClass}
        onClose={() => view.focus()}
      />
    </ToolbarGroup>
  );
}
