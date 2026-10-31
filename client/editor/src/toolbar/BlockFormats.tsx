/**
 * 区块工具栏里的「文字格式」那一组（照 WordPress：把原来单独浮着的行内工具栏并进区块工具栏）：
 * 加粗、斜体、链接，再一个「更多」⌄ 收起下划线、行内代码、删除线、高亮、上标、下标、清除格式。
 * 链接按钮与 Ctrl K（linkRequest 加一）都开链接浮层。
 */
import { useEffect, useRef, useState } from "preact/hooks";
import { toggleMark } from "prosemirror-commands";
import type { EditorState } from "prosemirror-state";
import { canFormat, clearFormats, linkAt, markActive } from "../canvas/marks";
import type { MenuGroup } from "../app/components/DropdownMenu";
import type { EditorStore } from "../ui/store";
import { ToolbarButton, ToolbarGroup, ToolbarMenu } from "./ToolbarParts";
import { WpLinkPopover } from "./WpLinkPopover";

export interface BlockFormatsProps {
  readonly store: EditorStore;
  readonly state: EditorState;
  /** 外面要求开链接浮层：每按一次 Ctrl K 加一。 */
  readonly linkRequest?: number | undefined;
  readonly announce: (text: string) => void;
}

/** 「更多」里的格式：标记名 → 名字与快捷键。 */
const MORE_FORMATS: readonly {
  readonly mark: string;
  readonly label: string;
  readonly key?: string;
}[] = [
  { mark: "underline", label: "下划线", key: "Ctrl+U" },
  { mark: "code", label: "行内代码", key: "Ctrl+E" },
  { mark: "strike", label: "删除线", key: "Ctrl+Shift+X" },
  { mark: "mark", label: "高亮" },
  { mark: "sup", label: "上标" },
  { mark: "sub", label: "下标" },
];

/** 文字格式组；这个区块不是富文本就不画。 */
export function BlockFormats({ store, state, linkRequest, announce }: BlockFormatsProps) {
  const { view } = store.canvas;
  const [linkOpen, setLinkOpen] = useState(false);
  const linkButton = useRef<HTMLDivElement>(null);
  const seen = useRef(linkRequest ?? 0);

  const formattable = canFormat(state);
  const link = linkAt(state);
  const hasLink = link !== null;

  // Ctrl K：有选中的文字、或光标就在链接里才开
  useEffect(() => {
    if (linkRequest === undefined || linkRequest === seen.current) return;
    seen.current = linkRequest;
    if (!canFormat(store.state) && linkAt(store.state) === null) return;
    setLinkOpen(true);
  }, [linkRequest, store]);

  // 选区挪到不能加格式、也不在链接里的地方：浮层跟着关
  useEffect(() => {
    if (!formattable && !hasLink) setLinkOpen(false);
  }, [formattable, hasLink]);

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
          label: "清除格式",
          shortcut: "Ctrl+\\",
          disabled: !formattable,
          onSelect: () => {
            clearFormats(view.state, view.dispatch);
            view.focus();
            announce("已清除格式");
          },
        },
      ],
    },
  ];

  return (
    <ToolbarGroup class="npe-wbt__group--formats">
      <ToolbarButton
        label="加粗"
        shortcut="Ctrl+B"
        icon="format-bold"
        pressed={active("strong")}
        disabled={!formattable}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => toggle("strong")}
      />
      <ToolbarButton
        label="斜体"
        shortcut="Ctrl+I"
        icon="format-italic"
        pressed={active("em")}
        disabled={!formattable}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => toggle("em")}
      />
      <div class="npe-wbt__menu" ref={linkButton}>
        <ToolbarButton
          label="链接"
          shortcut="Ctrl+K"
          icon="link"
          pressed={hasLink}
          disabled={!formattable && !hasLink}
          aria-haspopup="dialog"
          aria-expanded={linkOpen}
          onMouseDown={(event) => event.preventDefault()}
          onClick={() => setLinkOpen((open) => !open)}
        />
        {linkOpen && (
          <WpLinkPopover
            key={link ? `${link.from}-${link.to}` : "new"}
            store={store}
            anchor={linkButton.current?.querySelector("button") ?? null}
            announce={announce}
            onClose={() => setLinkOpen(false)}
          />
        )}
      </div>
      <ToolbarMenu
        label="更多"
        icon="chevron-down"
        placement="bottom-end"
        groups={moreGroups}
        onClose={() => view.focus()}
      />
    </ToolbarGroup>
  );
}
