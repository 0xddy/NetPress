/**
 * 区块工具栏「按区块换的那一段」（E3「媒体区块的工具栏」推广到所有核心区块，第 7 周补的设计）：
 * - 图片：更换、链接；图集：添加、列数；视频：更换、封面；嵌入：更换地址；
 * - 表格：「表格」菜单（表头、加删行列）；多列：「布局」预设；列表：有序 / 无序、缩进；
 * - 按钮：链接、加按钮；按钮组：加按钮；代码：语言；
 * - 同步样板（core/pattern-ref）：编辑原样板（新标签页开后台的编辑页）、脱离同步（换成原样板区块的副本）。
 * 对齐 / 宽度与「选项」由外层工具栏提供，这里复用统一的按钮与菜单。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import { bindingsOf } from "../bindings/service";
import type { Command } from "prosemirror-state";
import { useState } from "preact/hooks";
import type { MenuEntry, MenuGroup } from "../app/components/DropdownMenu";
import { setBlockAttrs, type BlockTarget } from "../canvas/blocks";
import { addButton } from "../canvas/buttons";
import { COLUMNS_PRESETS, applyColumnsPreset, currentPreset } from "../canvas/columns";
import { indentListItem, outdentListItem, setListOrdered } from "../canvas/lists";
import { addColumn, addRow, removeColumn, removeRow, tableAt, toggleHeader } from "../canvas/table";
import { EMBED_EDIT_EVENT } from "../canvas/views";
import { detachPatternRef, findPatternRef } from "../patterns/commands";
import { PATTERN_REF, patternEditUrl } from "../patterns/service";
import { blockEditProps } from "../plugins/props";
import { useModule } from "../plugins/useModule";
import type { BlockDefinition } from "../schema/definitions";
import { clampColumns } from "../schema/schema";
import type { EditorStore } from "../ui/store";
import { IconButton, Sep, TextButton } from "./parts";
import { ToolbarButton, ToolbarMenu } from "./ToolbarParts";

/** 打开属性模式的链接浮层。 */
export interface LinkEdit {
  readonly label: string;
  readonly value: string;
  readonly newTab?: boolean | undefined;
  readonly onApply: (href: string, newTab: boolean) => void;
  readonly onRemove: () => void;
}

export interface SegmentProps {
  readonly store: EditorStore;
  readonly target: BlockTarget;
  readonly definition: BlockDefinition;
  readonly run: (command: Command, said?: string) => void;
  readonly can: (command: Command) => boolean;
  readonly announce: (text: string) => void;
  readonly openLink: (edit: LinkEdit) => void;
}

/** 常见语言（代码区块的「语言」菜单）；其余在检查器里填。 */
export const CODE_LANGUAGES: readonly { readonly id: string; readonly label: string }[] = [
  {
    id: "",
    get label() {
      return __("无");
    },
  },
  { id: "html", label: "HTML" },
  { id: "css", label: "CSS" },
  { id: "javascript", label: "JavaScript" },
  { id: "typescript", label: "TypeScript" },
  { id: "csharp", label: "C#" },
  { id: "python", label: "Python" },
  { id: "bash", label: "Shell" },
  { id: "json", label: "JSON" },
  { id: "sql", label: "SQL" },
  { id: "markdown", label: "Markdown" },
];

/** 中间那一段；没有的区块给 null。 */
export function BlockSegment(props: SegmentProps) {
  switch (props.definition.name) {
    case "core/image":
      return <ImageSegment {...props} />;
    case "core/gallery":
      return <GallerySegment {...props} />;
    case "core/video":
      return <VideoSegment {...props} />;
    case "core/embed":
      return <EmbedSegment {...props} />;
    case "core/table":
      return <TableSegment {...props} />;
    case "core/columns":
      return <ColumnsSegment {...props} />;
    case "core/list":
      return <ListSegment {...props} />;
    case "core/button":
      return <ButtonSegment {...props} />;
    case "core/buttons":
      return <ButtonsSegment {...props} />;
    case "core/code":
      return <CodeSegment {...props} />;
    case PATTERN_REF:
      return <PatternRefSegment {...props} />;
    default:
      return <ModuleSegment {...props} />;
  }
}

/** 插件区块：编辑模块的 toolbar 插槽。 */
function ModuleSegment(props: SegmentProps) {
  const module = useModule(props.store, props.definition);
  const plugins = props.store.canvas.plugins;
  if (!module?.toolbar || !plugins) return null;
  const { codec, view } = props.store.canvas;
  const target = props.target;
  return (
    <>
      <Sep />
      {module.toolbar(
        blockEditProps({
          codec,
          view,
          plugins,
          definition: props.definition,
          node: target.node,
          pos: () => target.pos,
          selected: true,
        }),
      )}
    </>
  );
}

function patch(props: SegmentProps, values: Record<string, unknown>, said?: string) {
  props.run(setBlockAttrs(values), said);
}

function ImageSegment(props: SegmentProps) {
  const { media } = props.store;
  const attrs = props.target.node.attrs;
  const bindings = bindingsOf(props.target.node);
  const replace = async () => {
    const chosen = await media.pick({ mime: "image/" });
    const info = chosen?.[0];
    if (!info) return;
    patch(
      props,
      {
        media: info.id,
        src: info.url,
        alt: attrs.alt || info.alt,
        width: info.width ?? null,
        height: info.height ?? null,
      },
      sprintf(__("已换成 {0}"), info.title || info.fileName),
    );
  };
  const link = typeof attrs.link === "string" ? attrs.link : "";
  return (
    <>
      <Sep />
      {media.canPick && !bindings.src && !bindings.media && (
        <TextButton label={__("更换")} onClick={() => void replace()} />
      )}
      <IconButton
        label={link ? __("链接（已设置）") : __("链接")}
        icon="link"
        pressed={link !== ""}
        haspopup="dialog"
        disabled={!!bindings.link}
        onClick={() =>
          props.openLink({
            label: __("图片链接"),
            value: link,
            onApply: (href) => patch(props, { link: href }),
            onRemove: () => patch(props, { link: "" }),
          })
        }
      />
    </>
  );
}

function GallerySegment(props: SegmentProps) {
  const { media } = props.store;
  const attrs = props.target.node.attrs;
  const items = Array.isArray(attrs.items) ? (attrs.items as unknown[]) : [];
  const columns = clampColumns(attrs.columns);
  const add = async () => {
    const chosen = await media.pick({ mime: "image/", multiple: true });
    if (!chosen || chosen.length === 0) return;
    const ids = chosen.map((info) => info.id).filter((id) => !items.includes(id));
    if (ids.length === 0) return;
    patch(props, { items: [...items, ...ids] }, sprintf(__("已添加 {0} 张"), ids.length));
  };
  const columnItems: MenuEntry[] = [1, 2, 3, 4, 5, 6, 7, 8].map((n) => ({
    id: `columns:${n}`,
    label: sprintf(__("{0} 列"), n),
    checked: n === columns,
    radio: true,
    onSelect: () => patch(props, { columns: n }, sprintf(__("{0} 列"), n)),
  }));
  return (
    <>
      <Sep />
      {media.canPick && <TextButton label={__("添加")} onClick={() => void add()} />}
      <ToolbarMenu
        label={sprintf(__("列数：{0} 列"), columns)}
        text={sprintf(__("{0} 列"), columns)}
        groups={[{ items: columnItems }]}
        onClose={() => props.store.canvas.view.focus()}
      />
    </>
  );
}

function VideoSegment(props: SegmentProps) {
  const { media } = props.store;
  if (!media.canPick) return null;
  const replace = async () => {
    const chosen = await media.pick({ mime: "video/" });
    const info = chosen?.[0];
    if (!info) return;
    patch(
      props,
      { media: info.id, src: info.url },
      sprintf(__("已换成 {0}"), info.title || info.fileName),
    );
  };
  const poster = async () => {
    const chosen = await media.pick({ mime: "image/" });
    const info = chosen?.[0];
    if (!info) return;
    patch(props, { poster: info.url }, __("已设封面"));
  };
  return (
    <>
      <Sep />
      <TextButton label={__("更换")} onClick={() => void replace()} />
      <TextButton label={__("封面")} onClick={() => void poster()} />
    </>
  );
}

function EmbedSegment(props: SegmentProps) {
  const url = typeof props.target.node.attrs.url === "string" ? props.target.node.attrs.url : "";
  if (!url) return null;
  return (
    <>
      <Sep />
      <TextButton
        label={__("更换地址")}
        onClick={() =>
          props.store.canvas.events.dispatchEvent(
            new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: props.target.pos } }),
          )
        }
      />
    </>
  );
}

function TableSegment(props: SegmentProps) {
  const { run, can } = props;
  const location = tableAt(props.store.state);
  const inCell = location?.row !== null && location?.row !== undefined;
  const hasHeader = props.target.node.attrs.hasHeader === true;
  const groups: MenuGroup[] = [
    {
      items: [
        {
          id: "header",
          label: __("第一行是表头"),
          checked: hasHeader,
          onSelect: () => run(toggleHeader, hasHeader ? __("已取消表头") : __("已设为表头")),
        },
      ],
    },
    {
      items: [
        {
          id: "row-above",
          label: __("在上方插入行"),
          disabled: !can(addRow(-1)),
          onSelect: () => run(addRow(-1), __("已加一行")),
        },
        {
          id: "row-below",
          label: __("在下方插入行"),
          disabled: !can(addRow(1)),
          onSelect: () => run(addRow(1), __("已加一行")),
        },
        {
          id: "row-remove",
          label: __("删除行"),
          disabled: !inCell || !can(removeRow),
          onSelect: () => run(removeRow, __("已删一行")),
        },
      ],
    },
    {
      items: [
        {
          id: "col-left",
          label: __("在左侧插入列"),
          disabled: !can(addColumn(-1)),
          onSelect: () => run(addColumn(-1), __("已加一列")),
        },
        {
          id: "col-right",
          label: __("在右侧插入列"),
          disabled: !can(addColumn(1)),
          onSelect: () => run(addColumn(1), __("已加一列")),
        },
        {
          id: "col-remove",
          label: __("删除列"),
          disabled: !inCell || !can(removeColumn),
          onSelect: () => run(removeColumn, __("已删一列")),
        },
      ],
    },
  ];
  return (
    <>
      <Sep />
      <ToolbarMenu
        label={__("表格")}
        icon="table"
        groups={groups}
        onClose={() => props.store.canvas.view.focus()}
      />
    </>
  );
}

function ColumnsSegment(props: SegmentProps) {
  const { codec, view } = props.store.canvas;
  const current = currentPreset(props.target.node);
  const items: MenuEntry[] = COLUMNS_PRESETS.map((preset) => ({
    id: preset.id,
    label: preset.label,
    checked: current?.id === preset.id,
    radio: true,
    onSelect: () =>
      props.run(applyColumnsPreset(codec, preset), sprintf(__("布局：{0}"), preset.label)),
  }));
  const shown = current?.label ?? sprintf(__("{0} 栏"), props.target.node.childCount);
  return (
    <>
      <Sep />
      <ToolbarMenu
        label={sprintf(__("布局：{0}"), shown)}
        text={shown}
        groups={[{ items }]}
        onClose={() => view.focus()}
      />
    </>
  );
}

function ListSegment(props: SegmentProps) {
  const { codec } = props.store.canvas;
  const ordered = props.target.node.attrs.ordered === true;
  return (
    <>
      <Sep />
      <IconButton
        label={__("无序列表")}
        icon="format-list-bullets"
        pressed={!ordered}
        onClick={() => props.run(setListOrdered(codec, false), __("已变成无序列表"))}
      />
      <IconButton
        label={__("有序列表")}
        icon="format-list-numbered"
        pressed={ordered}
        onClick={() => props.run(setListOrdered(codec, true), __("已变成有序列表"))}
      />
      <Sep />
      <IconButton
        label={__("减少缩进")}
        icon="format-outdent"
        disabled={!props.can(outdentListItem(codec))}
        onClick={() => props.run(outdentListItem(codec), __("已减少缩进"))}
      />
      <IconButton
        label={__("缩进")}
        icon="format-indent"
        disabled={!props.can(indentListItem(codec))}
        onClick={() => props.run(indentListItem(codec), __("已缩进"))}
      />
    </>
  );
}

function ButtonSegment(props: SegmentProps) {
  const { codec } = props.store.canvas;
  const attrs = props.target.node.attrs;
  const url = typeof attrs.url === "string" ? attrs.url : "";
  return (
    <>
      <Sep />
      <IconButton
        label={url ? __("链接（已设置）") : __("链接")}
        icon="link"
        disabled={!!bindingsOf(props.target.node).url}
        pressed={url !== ""}
        haspopup="dialog"
        onClick={() =>
          props.openLink({
            label: __("按钮链接"),
            value: url,
            newTab: attrs.target === "_blank",
            onApply: (href, newTab) =>
              patch(props, { url: href, target: newTab ? "_blank" : "_self" }),
            onRemove: () => patch(props, { url: "" }),
          })
        }
      />
      <IconButton
        label={__("加一个按钮")}
        icon="plus"
        onClick={() => props.run(addButton(codec), __("已加按钮"))}
      />
    </>
  );
}

function ButtonsSegment(props: SegmentProps) {
  const { codec } = props.store.canvas;
  return (
    <>
      <Sep />
      <TextButton
        label={__("加一个按钮")}
        onClick={() => props.run(addButton(codec), __("已加按钮"))}
      />
    </>
  );
}

/** 同步样板：编辑原样板、脱离同步。 */
function PatternRefSegment(props: SegmentProps) {
  const { store, target, announce } = props;
  const [busy, setBusy] = useState(false);
  const ref = target.node.attrs.ref;
  if (typeof ref !== "number" || !Number.isInteger(ref) || ref <= 0) return null;
  const { patterns } = store.canvas;
  const detach = async () => {
    const { view, codec } = store.canvas;
    const id: unknown = target.node.attrs.id;
    const hint = target.pos;
    setBusy(true);
    try {
      const tree = await patterns.read(ref);
      // 读回来时文档可能变了：按原位置或区块 id 再找一次
      const pos = findPatternRef(view.state.doc, id, ref, hint);
      if (pos === null || !detachPatternRef(codec, pos, tree)(view.state, view.dispatch)) {
        announce(__("没能脱离同步"));
        return;
      }
      view.focus();
      const count = Math.max(1, tree.blocks.length);
      announce(sprintf(__("已脱离同步，换成了 {0} 个区块"), count));
    } catch (error) {
      announce(
        sprintf(
          __("没能脱离同步：{0}"),
          error instanceof Error ? error.message : __("取不到原样板"),
        ),
      );
    } finally {
      setBusy(false);
    }
  };
  return (
    <>
      <Sep />
      <ToolbarButton label={__("编辑原样板")} href={patternEditUrl(ref)} target="_blank">
        {__("编辑原样板")}
      </ToolbarButton>
      <TextButton
        label={__("脱离同步")}
        disabled={busy || !patterns.available}
        onClick={() => void detach()}
      />
    </>
  );
}

function CodeSegment(props: SegmentProps) {
  const language =
    typeof props.target.node.attrs.language === "string" ? props.target.node.attrs.language : "";
  const known = CODE_LANGUAGES.find((item) => item.id === language);
  const items: MenuEntry[] = CODE_LANGUAGES.map((item) => ({
    id: `lang:${item.id || "none"}`,
    label: item.label,
    checked: item.id === language,
    radio: true,
    onSelect: () =>
      patch(
        props,
        { language: item.id },
        item.id ? sprintf(__("语言：{0}"), item.label) : __("已清除语言"),
      ),
  }));
  const shown = known && known.id ? known.label : language || __("语言");
  return (
    <>
      <Sep />
      <ToolbarMenu
        label={sprintf(__("语言：{0}"), shown)}
        text={shown}
        groups={[{ items }]}
        onClose={() => props.store.canvas.view.focus()}
      />
    </>
  );
}
