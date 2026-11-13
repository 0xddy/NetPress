import { FileControls } from "./FileControls";
import { FiniteControls } from "./FiniteControls";
/**
 * 区块工具栏「按区块换的那一段」（E3「媒体区块的工具栏」推广到所有核心区块，第 7 周补的设计）：
 * - 图片：更换、链接；图集：添加、列数；视频：替换、说明文字；嵌入：更换地址；
 * - 表格：「表格」菜单（表头、加删行列）；多列：「布局」预设；列表：有序 / 无序、缩进；
 * - 按钮：链接、加按钮；按钮组：加按钮；代码：语言；
 * - 同步样板（core/pattern-ref）：编辑原样板（新标签页开后台的编辑页）、脱离同步（换成原样板区块的副本）。
 * 对齐 / 宽度与「选项」由外层工具栏提供，这里复用统一的按钮与菜单。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import { PostTemplateControls } from "./PostTemplateControls";
import { HtmlControls } from "./HtmlControls";
import { bindingsOf } from "../bindings/service";
import { bindingControl, stageBindingValue } from "../bindings/control";
import { BEFORE_BODY_HISTORY } from "../bindings/field-edits";
import { NodeSelection, type Command } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { useContext, useLayoutEffect, useRef, useState } from "preact/hooks";
import type { MenuEntry, MenuGroup } from "../app/components/DropdownMenu";
import { blockTarget, setBlockAttrs, type BlockTarget } from "../canvas/blocks";
import { isPatternInstance } from "../canvas/editing-mode";
import { CLASSIC_EDIT_EVENT } from "../canvas/views/classic-block";
import { convertClassic } from "../canvas/classic-convert";
import { convertNavigationSubmenuToLink } from "../canvas/navigation";
import { canAddNavigationSubmenuAt } from "../canvas/navigation-depth";
import { addButton } from "../canvas/buttons";
import {
  addNavigationLink,
  addNavigationSubmenu,
  setNavigationLink,
} from "../canvas/navigation-menu";
import { COLUMNS_PRESETS, applyColumnsPreset, currentPreset, setColumnsVerticalAlignment } from "../canvas/columns";
import { indentListItem, outdentListItem, setListOrdered } from "../canvas/lists";
import {
  addColumn,
  addRow,
  mergeTableCells,
  removeColumn,
  removeRow,
  setColumnAlignment,
  splitTableCell,
  tableAt,
  toggleHeader,
} from "../canvas/table";
import { EMBED_EDIT_EVENT } from "../canvas/views";
import { EMBED_STATE_EVENT } from "../canvas/views/types";
import { canDetachPattern, DetachPatternDialog } from "../patterns/DetachPatternDialog";
import { usePatternInfo } from "../inspector/PatternRefPanel";
import { PATTERN_REF, patternEditUrl } from "../patterns/service";
import { setPatternInstanceContent } from "../patterns/commands";
import { hasPatternContent } from "../patterns/overrides";
import { blockEditProps } from "../plugins/props";
import { useModule } from "../plugins/useModule";
import { ModuleSlot } from "../plugins/ModuleSlot";
import type { BlockDefinition } from "../schema/definitions";
import { clampColumns, imageSource } from "../schema/schema";
import type { EditorStore } from "../ui/store";
import { IconButton, Sep, TextButton } from "./parts";
import { ToolbarButton, ToolbarMenu } from "./ToolbarParts";
import { VideoControls } from "./VideoControls";
import { AudioControls } from "./AudioControls";
import { PlaylistTools } from "./PlaylistTools";
import { MediaTextControls } from "./MediaTextControls";
import { ImageReplaceMenu } from "./ImageReplaceMenu";
import { ImageCropControl } from "./ImageCropControl";
import { ImageLinkControl } from "./ImageLinkControl";
import { GalleryLinkControl } from "./GalleryLinkControl";
import { addGalleryImages } from "../canvas/views/gallery";
import { ImageDuotoneControl } from "./ImageDuotoneControl";
import { CaptionButton } from "./CaptionButton";
import { editingImageCaption, toggleImageCaption, toggleEmbedCaption } from "../canvas/image-caption";
import { findById } from "../serialize/ids";
import { quoteCitationOpen, toggleQuoteCitation } from "../canvas/quote-citation";
import { tableCaptionOpen, toggleTableCaption } from "../canvas/table-caption";
import { imageToCover } from "../canvas/cover";
import { CoverSegment } from "./CoverControls";
import { SiteLogoSegment } from "./SiteLogoControls";
import { PageListEdit } from "../inspector/PageListPanel";
import { PostDateControls } from "./PostDateControls";
import { PostFeaturedImageControls } from "./PostFeaturedImageControls";
import { AppContext, type AppServices } from "../app/services";
import { templateParts, useOpenTemplatePart } from "../app/template-part-actions";

/** 打开属性模式的链接浮层。 */
export interface LinkEdit {
  readonly editable?: boolean;
  readonly label: string;
  readonly value: string;
  readonly newTab?: boolean | undefined;
  readonly newTabDisabled?: boolean | undefined;
  readonly nofollow?: boolean | undefined;
  readonly nofollowDisabled?: boolean | undefined;
  readonly advancedOptions?: boolean | undefined;
  readonly onApply: (href: string, newTab: boolean, nofollow?: boolean) => boolean | void;
  readonly onRemove: () => boolean | void;
}

export interface SegmentProps {
  readonly contentOnly?: boolean;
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
      return __("ColorControl.None");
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
    case "core/template-part":
      return <TemplatePartOriginalSegment {...props} />;
    case "core/html":
      return <HtmlControls store={props.store} node={props.target.node} definition={props.definition} announce={props.announce} />;
    case "core/post-template":
    case "core/term-template":
      return <PostTemplateControls store={props.store} node={props.target.node} definition={props.definition} announce={props.announce} />;
    case "core/site-logo":
      return <SiteLogoSegment {...props} />;
    case "core/comments-title":
    case "core/site-title":
    case "core/site-tagline":
      return <SiteIdentitySegment {...props} />;
    case "core/post-date":
      return <PostDateControls {...props} />;
    case "core/post-featured-image":
      return <PostFeaturedImageControls key={String(props.target.node.attrs.id)} {...props} />;
    case "core/freeform": {
      const id = props.target.node.attrs.id;
      if (typeof id !== "string") return null;
      const convert = convertClassic(props.store.canvas.codec, id);
      return (
        <>
          <TextButton
            label={__("ClassicBlock.Convert")}
            disabled={!props.can(convert)}
            onClick={() => props.run(convert)}
          />
          <TextButton
            label={__("Common.Edit")}
            disabled={!!bindingsOf(props.target.node).html}
            onClick={() =>
              props.store.canvas.events.dispatchEvent(
                new CustomEvent(CLASSIC_EDIT_EVENT, { detail: { id } }),
              )
            }
          />
        </>
      );
    }
    case "core/details":
    case "core/accordion":
    case "core/accordion-item":
    case "core/accordion-heading":
    case "core/accordion-panel":
    case "core/tabs":
    case "core/tab-list":
    case "core/tab-panels":
    case "core/tab-panel":
      return <FiniteControls {...props} />;
    case "core/image":
      return <ImageSegment {...props} />;
    case "core/media-text":
      return <MediaTextControls key={props.target.node.attrs.id} {...props} />;
    case "core/cover":
      return <CoverSegment key={props.target.node.attrs.id} {...props} />;
    case "core/gallery":
      return <GallerySegment {...props} />;
    case "core/video":
      return <VideoControls key={props.target.node.attrs.id} {...props} />;
    case "core/file":
      return <FileControls {...props} />;
    case "core/audio":
      return <AudioControls key={props.target.node.attrs.id} {...props} />;
    case "core/playlist":
    case "core/playlist-track":
      return <PlaylistTools key={props.target.node.attrs.id} {...props} />;
    case "core/embed":
      return <EmbedSegment {...props} />;
    case "core/table":
      return <TableSegment {...props} />;
    case "core/columns":
      return <ColumnsSegment {...props} />;
    case "core/column":
      return <><Sep /><ColumnsVerticalAlignment {...props} /></>;
    case "core/list":
    case "core/list-item":
      return <ListSegment {...props} />;
    case "core/page-list":
      return <PageListEdit store={props.store} node={props.target.node} confirm />;
    case "core/navigation":
    case "core/navigation-submenu":
    case "core/navigation-link":
      return <NavigationSegment {...props} />;
    case "core/button":
      return <ButtonSegment {...props} />;
    case "core/buttons":
      return <ButtonsSegment {...props} />;
    case "core/code":
      return <CodeSegment {...props} />;
    case "core/quote": {
      const id = props.target.node.attrs.id;
      if (typeof id !== "string" || !props.definition.attributes.citation) return null;
      const command = toggleQuoteCitation(id);
      return (
        <ToolbarButton
          label={
            quoteCitationOpen(props.store.state, props.target.node)
              ? __("Quote.RemoveCitation")
              : __("Quote.AddCitation")
          }
          icon="quote"
          disabled={!props.can(command) || !!bindingsOf(props.target.node).citation}
          onClick={() => props.run(command)}
        />
      );
    }
    case PATTERN_REF:
      return <PatternRefSegment {...props} />;
    default:
      return <ModuleSegment {...props} />;
  }
}

function TemplatePartOriginalSegment({ store, target }: SegmentProps) {
  const app = useContext(AppContext);
  if (!app || app.store !== store || !store.canvas.view.editable) return null;
  const part = templateParts(app).find(({ name }) => name === target.node.attrs.slug);
  return part ? <EditOriginalTemplatePart app={app} name={part.name} /> : null;
}

function EditOriginalTemplatePart({ app, name }: { readonly app: AppServices; readonly name: string }) {
  const { disabled, open } = useOpenTemplatePart(app);
  const label = __("TemplatePart.EditOriginal");
  return <ToolbarButton label={label} disabled={disabled} onClick={() => void open(name)}>{label}</ToolbarButton>;
}

function SiteIdentitySegment(props: SegmentProps) {
  if (props.contentOnly) return null;
  const options: unknown = props.target.node.attrs.levelOptions;
  const levels = Array.isArray(options)
    ? [0, 1, 2, 3, 4, 5, 6].filter((level) => options.includes(level))
    : [0, 1, 2, 3, 4, 5, 6];
  if (levels.length < 2) return null;
  const current = Number(props.target.node.attrs.level);
  return <ToolbarMenu
    label={__("SiteIdentity.ChangeLevel")}
    text={current ? `H${current}` : "P"}
    onClose={() => props.store.canvas.view.focus()}
    groups={[{ items: levels.map((level) => ({
      id: `level:${level}`, label: level ? `H${level}` : __("Commands.Paragraph"),
      radio: true, checked: current === level,
      disabled: !props.can(setBlockAttrs({ level })),
      onSelect: () => props.run(setBlockAttrs({ level })),
    })) }]}
  />;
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
      <ModuleSlot
        support={plugins}
        module={module}
        slot="toolbar"
        editProps={blockEditProps({
          codec,
          view,
          plugins,
          definition: props.definition,
          node: target.node,
          pos: () => target.pos,
          selected: true,
        })}
      />
    </>
  );
}

function patch(props: SegmentProps, values: Record<string, unknown>, said?: string) {
  props.run(setBlockAttrs(values), said);
}

function ImageSegment(props: SegmentProps) {
  const attrs = props.target.node.attrs;
  const bindings = bindingsOf(props.target.node);
  const source = bindingControl(
    props.store.canvas,
    props.target.node,
    () => findById(props.store.canvas.view.state.doc, String(attrs.id))?.pos,
    "src",
  );
  const hasImage = source?.isCleared() !== true && !!(imageSource(attrs) || attrs.media);
  return (
    <>
      <Sep />
      {!props.contentOnly && <ImageDuotoneControl props={props} />}
      {!isPatternInstance(props.store.state) && <ImageLinkControl props={props} />}
      {!props.contentOnly && <ImageCropControl props={props} />}
      {!props.contentOnly && hasImage && (
        <ToolbarButton
          label={__("Cover.AddText")}
          icon="cover"
          disabled={!props.store.canvas.view.editable || !props.can(imageToCover(String(attrs.id)))}
          onClick={() => props.run(imageToCover(String(attrs.id)))}
        />
      )}
      {!attrs.isDecorative && hasImage ? (
        <CaptionButton
          visible={
            props.target.node.content.size > 0 ||
            editingImageCaption(props.store.state, props.target.node)
          }
          disabled={!!bindings.caption}
          onClick={() => props.run(toggleImageCaption(String(attrs.id)))}
        />
      ) : null}
      {!bindings.media && (
        <>
          <span class="npe-bt__sep npe-wbt__group-separator" />
          <ImageReplaceMenu props={props} />
        </>
      )}
    </>
  );
}

function GallerySegment(props: SegmentProps) {
  const { media } = props.store;
  const attrs = props.target.node.attrs;
  const columns = clampColumns(attrs.columns);
  const id: unknown = attrs.id;
  const add = async () => {
    if (typeof id !== "string" || !props.store.canvas.view.editable) return;
    const chosen = await media.pick({ mime: "image/", multiple: true });
    if (!chosen || chosen.length === 0) return;
    if (!props.store.canvas.view.editable || blockTarget(props.store.state)?.node.attrs.id !== id)
      return;
    const command = addGalleryImages(id, chosen, props.store.palette.imageLightboxEnabled === true);
    if (props.can(command)) props.run(command, sprintf(__("Segments.AddedImages"), chosen.length));
  };
  const columnItems: MenuEntry[] = [1, 2, 3, 4, 5, 6, 7, 8].map((n) => ({
    id: `columns:${n}`,
    label: sprintf(__("Table.ColumnCount"), n),
    checked: n === columns,
    radio: true,
    onSelect: () => patch(props, { columns: n }, sprintf(__("Table.ColumnCount"), n)),
  }));
  return (
    <>
      <Sep />
      <GalleryLinkControl props={props} />
      {media.canPick && (
        <TextButton
          label={__("Common.Add")}
          disabled={!props.store.canvas.view.editable}
          onClick={() => void add()}
        />
      )}
      {!props.contentOnly && <ToolbarMenu
        label={sprintf(__("Table.ColumnsAnnouncement"), columns)}
        text={sprintf(__("Table.ColumnCount"), columns)}
        groups={[{ items: columnItems }]}
        onClose={() => props.store.canvas.view.focus()}
      />}
    </>
  );
}

function EmbedSegment(props: SegmentProps) {
  const { view, events } = props.store.canvas;
  const { node, pos } = props.target;
  const [ready, setReady] = useState(false);
  useLayoutEffect(() => {
    const sync = () => {
      const dom = view.nodeDOM(pos);
      setReady(dom instanceof HTMLElement && dom.dataset.state === "ready");
    };
    sync();
    events.addEventListener(EMBED_STATE_EVENT, sync);
    return () => events.removeEventListener(EMBED_STATE_EVENT, sync);
  }, [events, view, pos, node.attrs.id]);
  if (!ready) return null;
  return (
    <>
      <Sep />
      <IconButton
        icon="edit"
        label={__("Embed.ChangeURL")}
        disabled={!view.editable || !!bindingsOf(node).url || !!bindingsOf(node).provider}
        onClick={() => events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos } }))}
      />
      <CaptionButton
        visible={node.content.size > 0 || editingImageCaption(props.store.state, node)}
        disabled={!view.editable || !!bindingsOf(node).caption}
        onClick={() => props.run(toggleEmbedCaption(String(node.attrs.id)))}
      />
    </>
  );
}

function TableSegment(props: SegmentProps) {
  if (props.contentOnly) return null;
  const { run, can } = props;
  const location = tableAt(props.store.state);
  if (!location) return null;
  const inCell = location?.row !== null && location?.row !== undefined;
  const caption = toggleTableCaption(String(props.target.node.attrs.id));
  const captionShown = tableCaptionOpen(props.store.state, props.target.node);
  const hasHeader = props.target.node.attrs.hasHeader === true;
  const cellAlign =
    location && location.row !== null && location.col !== null
      ? location.table.child(location.row).child(location.col).attrs.align
      : null;
  const columnAlignments = [
    { align: "left", label: __("Table.AlignColumnLeft") },
    { align: "center", label: __("Table.AlignColumnCenter") },
    { align: "right", label: __("Table.AlignColumnRight") },
  ] as const;
  const groups: MenuGroup[] = [
    {
      items: [
        {
          id: "header",
          label: __("Segments.HeaderRow"),
          checked: hasHeader,
          onSelect: () =>
            run(
              toggleHeader,
              hasHeader ? __("Segments.HeaderRowRemoved") : __("Segments.SetAsHeaderRow"),
            ),
        },
      ],
    },
    {
      items: [
        {
          id: "row-above",
          label: __("Segments.InsertRowBefore"),
          disabled: !inCell || !can(addRow(-1, true)),
          onSelect: () => run(addRow(-1, true), __("Segments.RowAdded")),
        },
        {
          id: "row-below",
          label: __("Segments.InsertRowBelow"),
          disabled: !inCell || !can(addRow(1, true)),
          onSelect: () => run(addRow(1, true), __("Segments.RowAdded")),
        },
        {
          id: "row-remove",
          label: __("Segments.DeleteRow"),
          disabled: !inCell || !can(removeRow),
          onSelect: () => run(removeRow, __("Segments.RowDeleted")),
        },
      ],
    },
    {
      items: [
        {
          id: "col-left",
          label: __("Segments.InsertColumnBefore"),
          disabled: !inCell || !can(addColumn(-1)),
          onSelect: () => run(addColumn(-1), __("Segments.ColumnAdded")),
        },
        {
          id: "col-right",
          label: __("Segments.InsertColumnAfter"),
          disabled: !inCell || !can(addColumn(1)),
          onSelect: () => run(addColumn(1), __("Segments.ColumnAdded")),
        },
        {
          id: "col-remove",
          label: __("Segments.DeleteColumn"),
          disabled: !inCell || !can(removeColumn),
          onSelect: () => run(removeColumn, __("Segments.ColumnDeleted")),
        },
      ],
    },
    {
      items: [
        {
          id: "merge-cells",
          label: __("Table.MergeCells"),
          disabled: !can(mergeTableCells),
          onSelect: () => run(mergeTableCells),
        },
        {
          id: "split-cell",
          label: __("Table.SplitCell"),
          disabled: !can(splitTableCell),
          onSelect: () => run(splitTableCell),
        },
      ],
    },
  ];
  return (
    <>
      <Sep />
      <ToolbarMenu
        label={__("Table.ChangeColumnAlignment")}
        icon={`align-${cellAlign || "left"}`}
        disabled={!inCell}
        groups={[
          {
            items: columnAlignments.map(({ align, label }) => ({
              id: `column-align-${align}`,
              label,
              icon: `align-${align}`,
              checked: cellAlign === align,
              radio: true,
              onSelect: () => run(setColumnAlignment(align)),
            })),
          },
        ]}
        onClose={() => props.store.canvas.view.focus()}
      />
      <ToolbarButton
        label={__(captionShown ? "VideoControls.RemoveCaption" : "VideoControls.AddCaption")}
        icon="caption" pressed={captionShown} disabled={!can(caption)}
        onClick={() => run(caption)}
      />
      <ToolbarMenu
        label={__("Table.EditTable")}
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
      props.run(applyColumnsPreset(codec, preset), sprintf(__("Segments.Layout"), preset.label)),
  }));
  const shown = current?.label ?? sprintf(__("Columns.ColumnCount"), props.target.node.childCount);
  return (
    <>
      <Sep />
      <ColumnsVerticalAlignment {...props} />
      <ToolbarMenu
        label={sprintf(__("Segments.Layout"), shown)}
        text={shown}
        groups={[{ items }]}
        onClose={() => view.focus()}
      />
    </>
  );
}

function ColumnsVerticalAlignment({ target, definition, can, run, store }: SegmentProps) {
  const child = definition.name === "core/column";
  const current = target.node.attrs.verticalAlign;
  const options = [
    { value: "top", label: __("ButtonGroupLayout.Top"), icon: "arrow-up" },
    { value: "center", label: __("BlockTools.AlignCenter"), icon: "position-center" },
    { value: "bottom", label: __("ButtonGroupLayout.Bottom"), icon: "arrow-down" },
    ...(child ? [{ value: "stretch", label: __("GroupLayout.StretchItems"), icon: "stretch-full-width" }] : []),
  ];
  const items = options.map(({ value, label, icon }) => {
    const checked = current === value && (child || value !== "top" ||
      target.node.children.every(column => column.attrs.verticalAlign === "top"));
    const command = setColumnsVerticalAlignment(checked ? null : value);
    return { id: value, label, icon, radio: true, checked, disabled: !can(command),
      onSelect: () => run(command, label) };
  });
  return <ToolbarMenu label={__("ButtonGroupLayout.ChangeVertical")}
    icon={options.find(option => option.value === current)?.icon ?? "arrow-up"}
    disabled={items.every(item => item.disabled)} groups={[{ items }]}
    onClose={() => store.canvas.view.focus()} />;
}

function ListSegment(props: SegmentProps) {
  const { codec } = props.store.canvas;
  const ordered = props.target.node.attrs.ordered === true;
  const parent = props.definition.name === "core/list";
  return (
    <>
      <Sep />
      {parent && (
        <>
          <IconButton
            label={__("Segments.UnorderedList")}
            icon="format-list-bullets"
            pressed={!ordered}
            onClick={() =>
              props.run(setListOrdered(codec, false), __("Segments.ConvertedToAnUnorderedList"))
            }
          />
          <IconButton
            label={__("Segments.OrderedList")}
            icon="format-list-numbered"
            pressed={ordered}
            onClick={() =>
              props.run(setListOrdered(codec, true), __("Segments.TransformedToAnOrderedList"))
            }
          />
          <Sep />
        </>
      )}
      <IconButton
        label={__("ListInspector.Outdent")}
        icon="format-outdent"
        disabled={!props.can(outdentListItem(codec))}
        onClick={() => props.run(outdentListItem(codec), __("Segments.IndentDecreased"))}
      />
      {!parent && (
        <IconButton
          label={__("Segments.Indent")}
          icon="format-indent"
          disabled={!props.can(indentListItem(codec))}
          onClick={() => props.run(indentListItem(codec), __("Segments.Indented"))}
        />
      )}
    </>
  );
}

export function navigationLinkEdit(
  store: EditorStore,
  target: BlockTarget,
  run: SegmentProps["run"],
): LinkEdit {
  const attrs = target.node.attrs;
  const instance = isPatternInstance(store.state);
  return {
    label: __("Common.Link"),
    value: typeof attrs.url === "string" ? attrs.url : "",
    newTab: attrs.opensInNewTab === true,
    ...(instance && { newTabDisabled: true }),
    onApply: (url, newTab) => run(setNavigationLink(String(attrs.id), url, instance ? attrs.opensInNewTab === true : newTab)),
    onRemove: () => run(setNavigationLink(String(attrs.id), "", instance && attrs.opensInNewTab === true)),
  };
}

function NavigationSegment(props: SegmentProps) {
  const menu = props.definition.name === "core/navigation";
  const link = props.definition.name === "core/navigation-link";
  const instance = isPatternInstance(props.store.state);
  const edit = navigationLinkEdit(props.store, props.target, props.run);
  const convert = convertNavigationSubmenuToLink(props.store.canvas.codec);
  const showAddSubmenu = link && canAddNavigationSubmenuAt(props.store.state.doc, props.target.pos);
  return (
    <>
      <Sep />
      {!menu && (
        <IconButton
          label={__("Common.Link")}
          icon="link"
          haspopup="dialog"
          pressed={!!props.target.node.attrs.url}
          disabled={!!bindingsOf(props.target.node).url}
          onClick={() => props.openLink(edit)}
        />
      )}
      {!instance && !menu && !link && (
        <ToolbarButton label={__("Navigation.ConvertToLink")}
          disabled={!props.can(convert)} onClick={() => props.run(convert)}>
          <svg width="24" height="24" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true" focusable="false">
            <path fill-rule="evenodd" clip-rule="evenodd" d="m13.955 20.748 8-17.5-.91-.416L19.597 6H13.5v1.5h5.411l-1.6 3.5H13.5v1.5h3.126l-1.6 3.5H13.5l.028 1.5h.812l-1.295 2.832.91.416ZM17.675 16l-.686 1.5h4.539L21.5 16h-3.825Zm2.286-5-.686 1.5H21.5V11h-1.54ZM2 12c0 3.58 2.42 5.5 6 5.5h.5V19l3-2.5-3-2.5v2H8c-2.48 0-4.5-1.52-4.5-4S5.52 7.5 8 7.5h3.5V6H8c-3.58 0-6 2.42-6 6Z" />
          </svg>
        </ToolbarButton>
      )}
      {!instance && (link ? showAddSubmenu && (
        <IconButton
          label={__("Navigation.AddSubmenu")}
          icon="format-indent"
          disabled={!props.can(addNavigationSubmenu)}
          onClick={() => props.run(addNavigationSubmenu)}
        />
      ) : (
        <IconButton
          label={__("Navigation.AddLink")}
          icon="plus"
          disabled={!props.can(addNavigationLink())}
          onClick={() => props.run(addNavigationLink())}
        />
      ))}
    </>
  );
}

function ButtonSegment(props: SegmentProps) {
  const { codec } = props.store.canvas;
  const attrs = props.target.node.attrs;
  const linkEdit = buttonLinkEdit(props.store, props.target, props.run);
  const url = linkEdit.value;
  return (
    <>
      <Sep />
      {attrs.tagName !== "button" && url && linkEdit.editable && (
        <IconButton
          label={__("Linktoolbar.RemoveLink")}
          icon="link-off"
          onClick={linkEdit.onRemove}
        />
      )}
      {attrs.tagName !== "button" && linkEdit.editable && (
        <IconButton
          label={url ? __("Segments.LinkSet") : __("Common.Link")}
          icon={url ? "edit" : "link"}
          pressed={url !== ""}
          haspopup="dialog"
          onClick={() => props.openLink(linkEdit)}
        />
      )}
      {!props.contentOnly && <IconButton
        label={__("Segments.AddAButton")}
        icon="plus"
        onClick={() => props.run(addButton(codec), __("Segments.ButtonAdded"))}
      />}
    </>
  );
}

/** 按钮链接是区块属性，快捷键与工具栏复用此入口，不能在正文中另建 a 标记。 */
export function buttonLinkEdit(
  store: EditorStore,
  target: BlockTarget,
  run: SegmentProps["run"],
): LinkEdit {
  const id: unknown = target.node.attrs.id;
  const originalBindings = bindingsOf(target.node);
  const originalSignature = JSON.stringify(originalBindings);
  const controls = Object.fromEntries(
    (["url", "target", "rel"] as const).map((attribute) => [
      attribute,
      bindingControl(
        store.canvas,
        target.node,
        () => typeof id === "string" ? findById(store.canvas.view.state.doc, id)?.pos : undefined,
        attribute,
      ),
    ]),
  );
  const source = controls.url;
  const bound = !!originalBindings.url;
  const read = (attribute: string, node = target.node): string =>
    originalBindings[attribute] && controls[attribute]
      ? controls[attribute]?.read() ?? ""
      : typeof node.attrs[attribute] === "string" ? node.attrs[attribute] : "";
  const optionDisabled = (attribute: string) =>
    !!originalBindings[attribute] &&
    (!controls[attribute] || (controls[attribute]!.hasSetter && !controls[attribute]!.editable()));
  const update =
    (url: string, newTab: boolean, nofollow?: boolean, remove = false): Command =>
    (state, dispatch) => {
      if (state.schema !== store.canvas.codec.schema) return false;
      const found = typeof id === "string" ? findById(state.doc, id) : null;
      if (
        !store.canvas.view.editable ||
        !found ||
        found.node.type !== target.node.type ||
        found.node.attrs.tagName === "button" ||
        blockTarget(state)?.node.attrs.id !== id ||
        JSON.stringify(bindingsOf(found.node)) !== originalSignature ||
        (bound && !source?.editable())
      )
        return false;
      if (dispatch) {
        const attrs: Record<string, unknown> = { ...found.node.attrs };
        const tr = closeHistory(state.tr);
        if (bound) {
          if (!stageBindingValue(tr, store.canvas.bindingForm, source, remove ? undefined : url)) return false;
        } else attrs.url = url;
        const bindings = bindingsOf(found.node);
        const writeOption = (attribute: string, value: string | undefined): boolean => {
          if (bindings[attribute] && !controls[attribute]) return true;
          if (optionDisabled(attribute)) return false;
          if (bindings[attribute] && controls[attribute]?.hasSetter)
            return stageBindingValue(tr, store.canvas.bindingForm, controls[attribute], value);
          // 没有 setter 的来源继续渲染来源值，原生开关只修改独立回退。
          attrs[attribute] = value ?? null;
          return true;
        };
        if (remove) {
          // 原生移除链接同时省略三个来源值，一次撤销恢复；绑定原文不变。
          if (!writeOption("target", undefined) || !writeOption("rel", undefined)) return false;
        } else {
          // 原生每次应用都重算三个属性，关闭新窗口时命名窗口也被清除。
          if (!writeOption("target", newTab ? "_blank" : undefined)) return false;
          {
            const rel = read("rel", found.node);
            const tokens = rel.split(/\s+/).filter(Boolean);
            const changeToken = (token: string, enabled: boolean) => {
              const existing = tokens.findIndex((item) => item.toLowerCase() === token);
              if (enabled && existing < 0) tokens.push(token);
              else if (!enabled) {
                for (let index = tokens.length - 1; index >= 0; index--)
                  if (tokens[index]!.toLowerCase() === token) tokens.splice(index, 1);
              }
            };
            changeToken("noopener", newTab);
            if (nofollow !== undefined) changeToken("nofollow", nofollow);
            if (!writeOption("rel", tokens.join(" ") || undefined)) return false;
          }
        }
        const separate = tr.steps.length > 0;
        const body = separate ? closeHistory(state.tr) : tr;
        body.setNodeMarkup(found.pos, undefined, attrs);
        if (state.selection instanceof NodeSelection && state.selection.from === found.pos)
          body.setSelection(NodeSelection.create(body.doc, found.pos));
        if (separate && !body.doc.eq(state.doc)) dispatch(body.setMeta(BEFORE_BODY_HISTORY, tr));
        else if (separate || !body.doc.eq(state.doc)) dispatch(separate ? tr : body);
      }
      return true;
    };
  return {
    editable: store.canvas.view.editable && (!bound || !!source?.editable()),
    advancedOptions: true,
    label: __("Segments.ButtonLink"),
    value: read("url"),
    newTab: read("target") === "_blank",
    newTabDisabled: optionDisabled("target"),
    nofollow: read("rel").split(/\s+/).some((token) => token.toLowerCase() === "nofollow"),
    nofollowDisabled: optionDisabled("rel"),
    onApply: (url, newTab, nofollow) => {
      let applied = false;
      run((state, dispatch) => (applied = update(url, newTab, nofollow)(state, dispatch)));
      return applied;
    },
    onRemove: () => {
      let applied = false;
      run((state, dispatch) => (applied = update("", false, undefined, true)(state, dispatch)));
      return applied;
    },
  };
}

function ButtonsSegment(props: SegmentProps) {
  const { codec } = props.store.canvas;
  return (
    <>
      <Sep />
      <TextButton
        label={__("Segments.AddAButton")}
        onClick={() => props.run(addButton(codec), __("Segments.ButtonAdded"))}
      />
    </>
  );
}

/** 同步样板：编辑原样板、脱离同步。 */
function PatternRefSegment(props: SegmentProps) {
  const { store, target, announce } = props;
  const [confirming, setConfirming] = useState(false);
  const opener = useRef<HTMLElement | null>(null);
  const ref = target.node.attrs.ref;
  useLayoutEffect(() => { setConfirming(false); }, [store, target.node.attrs.id, ref]);
  // 原文入口仅信任真实列表条目的服务端对象级授权。
  const pattern = usePatternInfo(store, typeof ref === "number" ? ref : 0);
  if (typeof ref !== "number" || !Number.isInteger(ref) || ref <= 0) return null;
  return <>
    <Sep />
    {pattern?.canEdit === true && <ToolbarButton label={__("Segments.EditOriginalPattern")} href={patternEditUrl(ref)} target="_blank">{__("Segments.EditOriginalPattern")}</ToolbarButton>}
    {hasPatternContent(target.node.attrs.content) && <TextButton label={__("Common.Reset")}
      onClick={() => props.run(setPatternInstanceContent(target.pos, {}, true))} />}
    {pattern?.canEdit === true && <TextButton label={__("Segments.Detach")} disabled={!canDetachPattern(store, target.pos)}
      haspopup="dialog" onClick={event => {
        opener.current = event.currentTarget;
        setConfirming(true);
      }} />}
    {confirming && <DetachPatternDialog key={`${String(target.node.attrs.id)}:${ref}`} store={store}
      id={target.node.attrs.id} ref={ref} pos={target.pos} announce={announce} opener={opener.current} onClose={() => setConfirming(false)} />}
  </>;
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
        item.id ? sprintf(__("Segments.Language"), item.label) : __("Segments.LanguageCleared"),
      ),
  }));
  const shown = known && known.id ? known.label : language || __("Common.Language");
  return (
    <>
      <Sep />
      <ToolbarMenu
        label={sprintf(__("Segments.Language"), shown)}
        text={shown}
        groups={[{ items }]}
        onClose={() => props.store.canvas.view.focus()}
      />
    </>
  );
}
