import { blockEditingMode, editedSectionId, editingSection, enterDesignEditing, exitDesignEditing, sectionMetadata } from "../canvas/editing-mode";
import { FileSettingsPanel } from "./FileSettingsPanel";
import { EmbedSettingsPanel } from "./EmbedSettingsPanel";
import { FiniteDetailsName, FiniteSettingsPanel } from "./FiniteSettingsPanel";
import { FINITE_NAMES } from "../schema/finite-definitions";
import { ListView } from "../list-view/ListView";
import { PostAuthorRecreate, PostLeafSettingsPanel, POST_LEAVES } from "./PostLeafSettingsPanel";
import { PatternRefPanel } from "./PatternRefPanel";
import { TableSettingsPanel } from "./TableSettingsPanel";
import { ColumnsSettingsPanel } from "./ColumnsSettingsPanel";
import { PostFeaturedImagePanel } from "./PostFeaturedImagePanel";
import { PostTemplatePanel } from "./PostTemplatePanel";
import { HtmlSettingsPanel } from "./HtmlSettingsPanel";
import { SocialLinksPanel } from "./SocialLinksPanel";
import { AudioSettingsPanel } from "./AudioSettingsPanel";
import { PlaylistPanel } from "./PlaylistPanel";
import { CommentsPanel } from "./CommentsPanel";
import { LatestCommentsPanel } from "./LatestCommentsPanel";
import { BreadcrumbsPanel } from "./BreadcrumbsPanel";
import { IconPanel } from "./IconPanel";
import { ArchivesPanel } from "./ArchivesPanel";
import { SearchPanel } from "./SearchPanel";
import { AvatarPanel } from "./AvatarPanel";
import { NavigationQueryTitlePanel } from "./NavigationQueryTitlePanel";
import { LoginOutPanel } from "./LoginOutPanel";
import { ImageResolutionPanel } from "./ImageResolutionPanel";
import { GalleryImagesPanel } from "./GalleryImagesPanel";
/**
 * 区块的设置（E5 的检查器「区块」标签，43 起也是新外壳设置栏的「区块」标签）：
 * 头部（图标、名称、说明 / 第几个区块、「变换」）+ 属性一组 + supports 几组 + 外壳追加的面板（「插件」）。
 * 没选中给空态；多选给提示；未知区块（插件没启用）只说明不编辑。改属性走 setBlockAttr，不抢画布焦点。
 * `variant` 决定头部与空态的样子：`inspector` 是旧检查器那套类，`sidebar` 是照 WordPress 的区块卡。
 */
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { ComponentChildren } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { sprintf, __, WpIcon } from "@netpress/editor-sdk";
import {
  blockRange,
  blockTarget,
  definitionOf,
  selectBlockAt,
  setBlockAttrs,
  type BlockTarget,
} from "../canvas/blocks";
import { isPluginBlock } from "../inserter/catalog";
import { activeBlockVariation, blockName } from "../canvas/names";
import { blockVisibility, currentViewport, isBlockHidden } from "../canvas/visibility";
import { UNKNOWN } from "../schema/schema";
import { effectiveLayout } from "../schema/layout";
import { writeViewportStyles, type BlockStyleState, type StyleViewport } from "../schema/viewport-styles";
import { hasTransforms, typeMenuItems } from "../toolbar/typeMenu";
import { Icon } from "../ui/icon";
import { DropMenu } from "../ui/menu";
import { useEditorState, type EditorStore } from "../ui/store";
import { blockEditProps } from "../plugins/props";
import { useModule } from "../plugins/useModule";
import { ModuleSlot } from "../plugins/ModuleSlot";
import { attributeSaid } from "./announce";
import { AttributeControls, editableAttributes } from "./attributes";
import { Box, SupportsPanels } from "./supports";
import { groupChoices, groupMode } from "./layout/group-layout";
import { QueryPanel } from "./query/QueryPanel";
import { QueryPaginationPanel } from "./query/QueryPaginationPanel";
import { BindingsPanel } from "./bindings/BindingsPanel";
import { VideoSettingsPanel } from "./VideoSettingsPanel";
import { isGifVideo } from "../canvas/gif-video";
import { ListInspector } from "./ListInspector";
import { ToggleControl } from "./controls";
import { ToggleControl as SidebarToggle } from "../app/sidebar/controls/controls";
import { CoverInspector } from "./CoverInspector";
import { GallerySettingsPanel } from "./GallerySettingsPanel";
import { PostDateSettingsPanel } from "./PostDateSettingsPanel";
import { postDateVariation, type PostDateSite } from "./post-date";
import { NavigationSettingsPanel } from "./NavigationSettingsPanel";
import { navigationLayoutPatch } from "./navigation-settings";
import { MediaTextPanel } from "./MediaTextPanel";
import { ContentBoundaryPanel } from "./ContentBoundaryPanel";
import { ReadMorePanel } from "./ReadMorePanel";
import { CategoriesPanel } from "./CategoriesPanel";
import { TermsQueryPanel } from "./TermsQueryPanel";
import { PostTimeToReadPanel } from "./PostTimeToReadPanel";
import { PostTermsPanel } from "./PostTermsPanel";
import { RssPanel } from "./RssPanel";
import { useRssEditing } from "../canvas/views/rss-state";
import { LatestPostsPanel } from "./LatestPostsPanel";
import { TagCloudPanel } from "./TagCloudPanel";
import { PageListPanel } from "./PageListPanel";
import { SiteLogoSettingsPanel } from "./SiteLogoSettingsPanel";
import { NavigationOverlayClosePanel } from "./NavigationOverlayClosePanel";
import { ImageMediaControl } from "./ImageBindingControls";
import { Button } from "../app/components/Button";
import {
  ButtonStyleStateMenu,
  clearResponsiveStyles,
  responsiveStylePatch,
  useButtonStylePreview,
} from "./ResponsiveStylePanels";

/** 头部与空态的样子。 */
export type BlockPanelVariant = "inspector" | "sidebar";

export interface BlockPanelProps {
  readonly store: EditorStore;
  readonly announce: (text: string) => void;
  /** 缺省是旧检查器的样子；设置栏给 `sidebar`（WordPress 的区块卡）。 */
  readonly variant?: BlockPanelVariant | undefined;
  /** 缩小模式的分组仅保留可用样式与高级设置，其他区块不受影响。 */
  readonly section?: "zoom" | undefined;
  /** 区域编辑器的站点标题分开显示设置和样式。 */
  readonly region?: boolean | undefined;
  readonly site?: PostDateSite | undefined;
  readonly styleViewport?: StyleViewport | undefined;
  /** 跟在属性与 supports 后面的面板（设置栏的「插件」面板）。 */
  readonly footer?: ((target: BlockTarget) => ComponentChildren) | undefined;
}

const NAVIGATION_BLOCKS = ["core/navigation", "core/navigation-link", "core/navigation-submenu", "core/home-link"];

function Empty(props: {
  readonly title: string;
  readonly text?: string | undefined;
  readonly variant: BlockPanelVariant;
}) {
  if (props.variant === "sidebar") {
    return (
      <div class="npe-block-empty">
        <p class="npe-block-empty__title">{props.title}</p>
        {props.text && <p class="npe-block-empty__text">{props.text}</p>}
      </div>
    );
  }
  return (
    <div class="np-empty np-empty--compact npe-insp__empty">
      <div class="np-empty__title">{props.title}</div>
      {props.text && <p class="np-empty__text">{props.text}</p>}
    </div>
  );
}

/** 区块卡（照 WordPress 的 block-editor-block-card）：图标 + 名称 + 说明 + 在哪儿。 */
function BlockCard(props: {
  readonly icon: string;
  readonly title: string;
  readonly name: string;
  readonly description?: string | null | undefined;
  readonly actions?: ComponentChildren;
}) {
  const heading = (
    <h2 class="npe-block-card__title">
      <span class="npe-block-card__name">{props.name || props.title}</span>
      {props.name && (
        <span class="npe-block-card__badge">
          <span class="npe-block-card__badge-text">{props.title}</span>
        </span>
      )}
    </h2>
  );
  return (
    <div class="npe-block-card">
      <span class="npe-block-card__icon" aria-hidden="true">
        <WpIcon name={props.icon} />
      </span>
      <div class="npe-block-card__content">
        {props.actions ? <div class="npe-block-card__title">{heading}{props.actions}</div> : heading}
        {props.description && <p class="npe-block-card__description">{props.description}</p>}
      </div>
    </div>
  );
}

/** 头部下面那行小字：第几个顶层区块 / 在哪个容器里 / 来自哪个插件。 */
export function describeTarget(store: EditorStore, target: BlockTarget): string {
  const { codec } = store.canvas;
  const definition = definitionOf(codec, target.node.type);
  if (definition && isPluginBlock(definition))
    return sprintf(__("BlockPanel.FromPlugin"), definition.pluginId);
  if (target.depth === 1) return sprintf(__("BlockPanel.Block"), target.index + 1);
  const parent = definitionOf(codec, target.parent.type);
  return parent ? sprintf(__("InserterLibrary.Inside"), parent.title) : "";
}

type InspectorTab = "content" | "list" | "settings" | "styles";
const IMAGE_TABS: readonly InspectorTab[] = ["content", "settings", "styles"];
const SETTINGS_TABS: readonly InspectorTab[] = ["settings", "styles"];
const ACCORDION_TABS: readonly InspectorTab[] = ["list", ...SETTINGS_TABS];
const DATA_SETTINGS_STYLES = new Set(["core/comments", "core/latest-comments", "core/terms-query", "core/term-name", "core/tag-cloud", "core/embed", "core/post-title", "core/post-date", "core/post-excerpt", "core/post-featured-image", "core/post-author", "core/post-author-name"]);

/** 区块标签。 */
export function BlockPanel({
  store,
  announce,
  variant = "inspector",
  section,
  region = false,
  site,
  styleViewport,
  footer,
}: BlockPanelProps) {
  const [tabState, setTab] = useState<{ id: unknown; tab: InspectorTab } | null>(null);
  const [buttonStyle, setButtonStyle] = useState<{
    id: unknown;
    state: BlockStyleState;
    preview: boolean;
  } | null>(null);
  const state = useEditorState(store);
  const { view, codec } = store.canvas;
  const target = blockTarget(state);
  const selectedId = target?.node.attrs.id;
  const definition = target ? definitionOf(codec, target.node.type) : undefined;
  const rss = definition?.name === "core/rss";
  const rssEditing = useRssEditing(store.canvas.events, String(selectedId ?? ""), !target?.node.attrs.feedURL, rss);
  // 换块或结束订阅地址编辑时回到默认页签。
  useLayoutEffect(() => setTab(null), [selectedId, rssEditing]);
  const sidebar = variant === "sidebar";
  const range = blockRange(state);
  const mode = target ? blockEditingMode(state, target.pos) : "disabled";
  const sectionRoot = target ? editingSection(state, target.pos) : null;
  const defaultEditing = mode === "default" && (!sectionRoot || editedSectionId(state) === sectionRoot.id);
  const editableButton = !range && sidebar && defaultEditing && target &&
    definition?.name === "core/button" && "viewportStyles" in target.node.attrs;
  const selectedStyle = editableButton && buttonStyle?.id === selectedId ? buttonStyle : null;
  const styleState = selectedStyle?.state ?? "";
  const showStyleState = selectedStyle?.preview ?? false;
  const activeScope = useRef({ id: selectedId, viewport: styleViewport, state: styleState });
  activeScope.current = { id: selectedId, viewport: styleViewport, state: styleState };
  useLayoutEffect(() => setButtonStyle(null), [selectedId, !!editableButton]);
  useButtonStylePreview(view, selectedId, showStyleState ? styleState : "");
  if (range)
    return (
      <Empty
        title={sprintf(__("Create.BlocksSelected"), range.count)}
        text={__("BlockPanel.ChangeTheSettingsForOneBlockAtATime")}
        variant={variant}
      />
    );
  if (!target)
    return (
      <Empty
        title={__("BlockPanel.NoBlockSelected")}
        text={__("BlockPanel.SelectABlockInTheCanvasToSeeItsSettings")}
        variant={variant}
      />
    );

  const node: Node = target.node;
  if (node.type.name === UNKNOWN) {
    const type = String(node.attrs.type ?? "");
    const name = type.slice(type.indexOf("/") + 1) || __("BlockPanel.UnknownBlock");
    if (sidebar) {
      return (
        <BlockCard
          icon="code"
          title={name}
          name={blockName(node)}
          description={__("BlockPanel.ThisPluginIsInactiveItsContentCannotBeEditedHere")}
        />
      );
    }
    return (
      <div class="npe-insp__body">
        <div class="npe-insp__head">
          <span class="npe-insp__icon">
            <Icon name="code" size={18} />
          </span>
          <div class="npe-insp__title">
            <strong>{blockName(node) || name}</strong>
            <span>{type}</span>
          </div>
        </div>
        <p class="np-help npe-insp__note">
          {__("BlockPanel.ThisPluginIsInactiveItsContentCannotBeEditedHere")}
        </p>
      </div>
    );
  }
  if (!definition) return <Empty title={__("BlockPanel.NoBlockSelected")} variant={variant} />;
  const imageSidebar = sidebar && definition.name === "core/image";
  const siteTitleSidebar =
    sidebar && region && defaultEditing && definition.name === "core/site-title";
  const accordionSidebar = sidebar && defaultEditing && definition.name === "core/accordion";
  const gallerySidebar = sidebar && defaultEditing && definition.name === "core/gallery";
  const detailsSidebar = sidebar && defaultEditing && definition.name === "core/details";
  const navigationSidebar = sidebar && defaultEditing && definition.name === "core/navigation";
  const populatedAudio = definition.name === "core/audio" && (Boolean(node.attrs.src) || Number(node.attrs.media) > 0);
  const populatedFile = definition.name === "core/file" && Boolean(node.attrs.href);
  const populatedVideo = definition.name === "core/video" && (Boolean(node.attrs.src) || Number(node.attrs.media) > 0);
  const embed = definition.name === "core/embed";
  const dataSidebar = sidebar && defaultEditing && (populatedAudio || populatedFile || populatedVideo || (rss && !rssEditing) || DATA_SETTINGS_STYLES.has(definition.name));
  const tabs = imageSidebar ? IMAGE_TABS : accordionSidebar || gallerySidebar ? ACCORDION_TABS : siteTitleSidebar || detailsSidebar || dataSidebar || navigationSidebar ? SETTINGS_TABS : null;
  const defaultTab = gallerySidebar ? "settings" : tabs?.[0] ?? "content";
  const tab =
    mode === "default" && tabState && tabState.id === node.attrs.id && tabs?.includes(tabState.tab)
      ? tabState.tab
      : defaultTab;
  const dataSection = dataSidebar ? (tab === "styles" ? "styles" : "settings") : undefined;
  const imageContent = !imageSidebar || tab === "content";
  const imageSettings = mode === "default" && (!imageSidebar || tab === "settings");
  const zoomGroup = sidebar && section === "zoom" && definition.name === "core/group";
  const dateVariation = definition.name === "core/post-date" ? postDateVariation(node) : null;
  const termsVariation = activeBlockVariation(definition, node);
  const layoutMode = definition.name === "core/group" ? groupMode(effectiveLayout(definition, node.attrs)) : null;
  const layoutVariation = layoutMode && layoutMode !== "group" ? groupChoices().find(item => item.value === layoutMode) : undefined;
  const icon = layoutVariation?.icon ?? termsVariation?.icon ?? definition.icon;
  const title =
    dateVariation === "modified"
      ? __("PostDateSettings.ModifiedDate")
      : dateVariation === "date"
        ? __("PostDateSettings.PostDate")
        : layoutVariation?.label ?? termsVariation?.title ?? definition.title;
  const description =
    dateVariation === "modified"
      ? __("PostDateSettings.ModifiedDateDescription")
      : dateVariation === "date"
        ? __("PostDateSettings.PostDateDescription")
        : layoutVariation?.description ?? termsVariation?.description ?? definition.description;

  const prefix = `npe-${String(node.attrs.id ?? target.pos)}`;
  const tabsPrefix = `${prefix}-${definition.name.slice(5)}`;
  const plugins = store.canvas.plugins;
  const module = useModule(store, definition);
  const patternName = sectionRoot && sectionMetadata(sectionRoot.node).patternName;
  const sectionType = sectionRoot && definitionOf(codec, sectionRoot.node.type)?.name;
  const patternSection = sidebar && typeof patternName === "string" && patternName &&
    sectionType !== "core/pattern-ref" && sectionType !== "core/template-part" ? sectionRoot : null;
  const editingPattern = patternSection !== null && editedSectionId(state) === patternSection.id;
  if (patternSection && !editingPattern) {
    const rootDefinition = definitionOf(codec, patternSection.node.type);
    const name = blockName(patternSection.node) || rootDefinition?.title || title;
    const content: { id: string; pos: number; label: string; icon: string }[] = [];
    patternSection.node.descendants((child, offset) => {
      const pos = patternSection.pos + offset + 1;
      if (blockEditingMode(state, pos) !== "contentOnly") return;
      const childDefinition = definitionOf(codec, child.type);
      if (!childDefinition) return;
      let label = childDefinition.title;
      if (childDefinition.name === "core/post-featured-image") label = __("PostSummary.FeaturedImage");
      if (childDefinition.name === "core/post-date") {
        label = postDateVariation(child) === "modified"
          ? __("PostDateSettings.ModifiedDate")
          : __("PostDateSettings.PostDate");
      }
      content.push({
        id: String(child.attrs.id),
        pos,
        label: blockName(child) || label,
        icon: childDefinition.icon,
      });
    });
    const enter = enterDesignEditing(patternSection.id);
    return (
      <div class="npe-insp__body">
        <BlockCard
          icon={rootDefinition?.icon ?? definition.icon}
          title={__("BlockEditorPage.Pattern")}
          name={name}
          description={__("DesignSection.PatternDescription")}
          actions={
            <Button
              size="compact"
              variant="secondary"
              disabled={!enter(state, undefined, view)}
              onClick={() => {
                if (enter(view.state, view.dispatch, view))
                  selectBlockAt(patternSection.pos)(view.state, view.dispatch, view);
              }}
            >
              {__("DesignSection.EditPattern")}
            </Button>
          }
        />
        {content.length > 0 && (
          <Box title={__("CommandPalette.Content")} sidebar>
            {content.map((item) => (
              <Button
                key={item.id}
                class="npe-pattern-content-item"
                size="compact"
                variant="tertiary"
                icon={item.icon}
                pressed={selectedId === item.id}
                onClick={() => selectBlockAt(item.pos)(view.state, view.dispatch, view)}
              >
                {item.label}
              </Button>
            ))}
          </Box>
        )}
      </div>
    );
  }
  if (mode === "disabled") return <BlockCard icon={icon} title={title} name={blockName(node)} description={description} />;
  // 原生 InspectorControls 的内容模式只接 content/list 两组；各设置面板属于默认组。
  const contentInspector = definition.name === "core/image" || NAVIGATION_BLOCKS.includes(definition.name);
  const autoInspector = module?.autoInspector !== false && (defaultEditing || contentInspector);
  const navigationQueryTitle = ["core/post-navigation-link", "core/query-title"].includes(definition.name);
  const tabbedSupports = autoInspector && (navigationQueryTitle || definition.name === "core/loginout");
  // 改属性：看不见的那几类（对齐、样式、间距、开关）顺手播一句
  const setAttrs = (patch: Readonly<Record<string, unknown>>, separateHistory = false) => {
    if (!view.editable) return;
    // 重置、术语增删与分页设置各自独立，不与前后输入合并成同一个撤销步骤。
    const separate =
      separateHistory ||
      (definition.name === "core/query" && "termFilters" in patch) ||
      definition.name === "core/query-pagination" ||
      definition.name === "core/query-pagination-numbers" ||
      (definition.name === "core/button" && "tagName" in patch);
    if (
      !setBlockAttrs(patch)(view.state, (transaction) => {
        view.dispatch(separate ? closeHistory(transaction) : transaction);
        if (separate) view.dispatch(closeHistory(view.state.tr));
      })
    )
      return;
    for (const [name, value] of Object.entries(patch)) {
      const said = attributeSaid(definition, store.palette, name, value);
      if (said !== null) {
        announce(said);
        break;
      }
    }
  };
  const styleStateMenu = editableButton && (
    <ButtonStyleStateMenu
      key={String(selectedId)}
      state={styleState}
      onChange={(state) => setButtonStyle({ id: selectedId, state, preview: showStyleState })}
    />
  );
  const responsive = !!styleViewport || !!styleState;
  const responsivePanels = () => {
    if (!defaultEditing || !("viewportStyles" in node.attrs)) return null;
    const scope = { viewport: styleViewport ?? null, state: styleState };
    const editStyles = (patch: Readonly<Record<string, unknown>> | null, separateHistory = false) => {
      const active = activeScope.current;
      if (view.isDestroyed || !view.editable || active.id !== selectedId ||
        active.viewport !== styleViewport || active.state !== styleState || blockRange(view.state)) return;
      const current = blockTarget(view.state);
      if (!current || current.node.attrs.id !== selectedId || current.node.type !== node.type ||
        !("viewportStyles" in current.node.attrs) || blockEditingMode(view.state, current.pos) !== "default") return;
      const section = editingSection(view.state, current.pos);
      if (section && editedSectionId(view.state) !== section.id) return;
      const values = patch
        ? responsiveStylePatch(current.node, scope, patch)
        : clearResponsiveStyles(current.node, definition, scope);
      if (Object.keys(values).length === 0) return;
      const viewportStyles = writeViewportStyles(current.node.attrs, scope.viewport, values, scope.state);
      if (JSON.stringify(current.node.attrs.viewportStyles) !== JSON.stringify(viewportStyles))
        setAttrs({ viewportStyles }, separateHistory);
    };
    return (
      <>
        {styleState && (
          <SidebarToggle label={__("BlockPanel.ShowStyleStateOnCanvas")} checked={showStyleState}
            onChange={(preview) => setButtonStyle({ id: selectedId, state: styleState, preview })} />
        )}
        <SupportsPanels
          key={`${prefix}-${styleViewport ?? "desktop"}-${styleState}`}
          store={store}
          sidebar
          section="styles"
          responsive={scope}
          definition={definition}
          node={node}
          palette={store.palette}
          prefix={prefix}
          announce={announce}
          onChange={(name, value) => editStyles({ [name]: value })}
          onChangeMany={editStyles}
        />
        <Button
          variant="secondary"
          disabled={!view.editable || !Object.keys(clearResponsiveStyles(node, definition, scope)).length}
          accessibleWhenDisabled
          onClick={() => editStyles(null, true)}
        >
          {__("BlockPanel.ClearStyleOverrides")}
        </Button>
      </>
    );
  };
  const run = (
    command: Parameters<typeof typeMenuItems>[2] extends (c: infer C, ...r: never[]) => void
      ? C
      : never,
    said?: string,
  ) => {
    if (!command(view.state, view.dispatch)) return;
    view.focus();
    if (said) announce(said);
  };
  const can = (command: Parameters<typeof run>[0]) => command(view.state);
  const menu = defaultEditing && !responsive ? typeMenuItems(codec, target, run, can) : [];
  const dedicatedAttributes = [
    ...(!defaultEditing ? Object.keys(definition.attributes).filter(name => definition.attributes[name]?.role !== "content") : []),
    ...(["core/table", "core/columns", "core/column", "core/pattern-ref", "core/post-featured-image", "core/post-template", "core/html"].includes(definition.name) ? Object.keys(definition.attributes) : []),
    ...(definition.name === "core/post-content" ? Object.keys(definition.attributes) : []),
    ...(definition.name === "core/icon" ? Object.keys(definition.attributes) : []),
    ...(definition.name === "core/math" ? ["latex", "mathML"] : []),
    ...(definition.name === "core/spacer" ? ["height", "width"] : []),
    ...(definition.name === "core/page-list" ? ["parentPageID", "elements"] : []),
    ...(["core/site-title", "core/site-tagline", "core/site-logo"].includes(definition.name)
      ? Object.keys(definition.attributes)
      : []),
    ...(definition.name === "core/navigation-overlay-close" ? ["displayMode", "text", "elements"] : []),
    ...(NAVIGATION_BLOCKS.includes(definition.name) ? Object.keys(definition.attributes) : []),
    ...(definition.name === "core/query-total" ? ["displayType"] : []),
    ...(dateVariation ? ["datetime", "format", "wpDateFormat", "displayType", "isLink"] : []),
    ...(definition.name === "core/cover" ? Object.keys(definition.attributes) : []),
    ...(definition.name === "core/media-text" ? Object.keys(definition.attributes) : []),
    ...(definition.name === "core/more" ? ["customText", "noTeaser"] : []),
    ...(definition.name === "core/read-more" ? Object.keys(definition.attributes) : []),
    ...(["core/categories", "core/archives", "core/calendar", "core/breadcrumbs"].includes(definition.name) ? Object.keys(definition.attributes) : []),
    ...([...POST_LEAVES, "core/search", "core/post-terms", "core/post-navigation-link", "core/query-title", "core/loginout", "core/avatar"].includes(definition.name) ? Object.keys(definition.attributes) : []),
    ...(["core/post-time-to-read", "core/post-author-biography", "core/post-comments-count", "core/post-comments-link", "core/post-comments-form"].includes(definition.name) ? Object.keys(definition.attributes) : []),
    ...((definition.name === "core/comments" || definition.name.startsWith("core/comment") || definition.name === "core/latest-comments") ? Object.keys(definition.attributes) : []),
    ...(["core/latest-posts", "core/rss", "core/social-links", "core/social-link", "core/audio", "core/file", "core/playlist", "core/playlist-track"].includes(definition.name) ? Object.keys(definition.attributes) : []),
    ...(definition.name === "core/tag-cloud" ? Object.keys(definition.attributes) : []),
    ...(["core/terms-query", "core/term-template", "core/term-name", "core/term-count", "core/term-description"].includes(definition.name) ? Object.keys(definition.attributes) : []),
    ...(definition.name === "core/group" ? ["tagName", "position", "elements", "ariaLabel"] : []),
    ...(definition.name === "core/gallery"
      ? [
          "linkTo",
          "linkTarget",
          "columns",
          "randomOrder",
          "caption",
          "navigationButtonType",
          "imageCrop",
          "fixedHeight",
          "sizeSlug",
          "aspectRatio",
          "align",
          "dynamicContent",
        ]
      : []),
    ...(definition.name === "core/image"
      ? [
          "width",
          "height",
          "size",
          "scale",
          "focalPoint",
          "isDecorative",
          "media",
          "src",
          "alt",
          "caption",
          ...(sidebar || node.attrs.isDecorative === true ? ["link"] : []),
        ]
      : []),
    ...(definition.name === "core/footnotes" ? ["notes"] : []),
    ...(definition.name === "core/list"
      ? [
          ...(sidebar ? ["ordered", "type", "start", "reversed"] : []),
          "gradient",
          "customGradient",
          "customCss",
          "border",
          "borderTop",
          "borderRight",
          "borderBottom",
          "borderLeft",
          "borderRadius",
        ]
      : []),
    ...(["core/quote", "core/pullquote", "core/verse", "core/group"].includes(definition.name)
      ? [
          "citation",
          "citationFormat",
          "textAlign",
          "allowedBlocks",
          "elements",
          "backgroundImage",
          "backgroundSize",
          "backgroundPosition",
          "backgroundAttachment",
          "backgroundRepeat",
        ]
      : []),
    ...(definition.name === "core/code" ? ["formattedText"] : []),
    ...(definition.attributes.blockWidth ? ["blockWidth"] : []),
    ...(definition.name === "core/separator"
      ? ["tagName", "opacity", "gradient", "customGradient", "customCss"]
      : []),
    ...([
      "core/paragraph",
      "core/heading",
      "core/code",
      "core/quote",
      "core/footnotes",
      "core/page-list",
      "core/button",
      "core/group",
    ].includes(definition.name)
      ? [
          "gradient",
          "customGradient",
          "customCss",
          "border",
          "borderTop",
          "borderRight",
          "borderBottom",
          "borderLeft",
          "borderRadius",
        ]
      : []),
    ...(definition.name === "core/freeform" ? ["html"] : []),
    ...(definition.name === "core/button"
      ? ["textAlign", "buttonWidth", "rel", "target", "tagName", "type", "title"]
      : []),
    ...(definition.name === "core/buttons" ? ["layout", "buttonGap"] : []),
    ...(definition.name === "core/image"
      ? [
          "title",
          "lightbox",
          "linkDestination",
          "linkTarget",
          "rel",
          "linkClass",
          "duotone",
          "duotonePreset",
          "aspectRatio",
        ]
      : []),
    ...(definition.name === "core/video"
      ? ["tracks", "poster", "width", "height", "autoplay", "loop", "muted", "controls", "playsInline", "preload"]
      : []),
    ...(sidebar && definition.name === "core/paragraph" ? ["dropCap"] : []),
    ...(module?.autoInspector && typeof module.autoInspector === "object"
      ? Object.entries(module.autoInspector)
          .filter(([, enabled]) => enabled === false)
          .map(([name]) => name)
      : []),
  ];
  const attributes = zoomGroup ? [] : editableAttributes(definition, node, dedicatedAttributes);
  const queryPanel = defaultEditing && sidebar && definition.name === "core/query";
  const listPanel = defaultEditing && sidebar && definition.name === "core/list";
  const paginationPanel =
    defaultEditing && sidebar &&
    (definition.name === "core/query-pagination" ||
      definition.name === "core/query-pagination-numbers");

  return (
    <div class="npe-insp__body">
      {sidebar || responsive ? (
        <>
          <BlockCard
            icon={icon}
            title={title}
            name={blockName(node)}
            description={description}
            actions={editingPattern && patternSection.node === node ? (
              <Button size="compact" variant="secondary" onClick={() => exitDesignEditing(view.state, view.dispatch, view)}>
                {__("DesignSection.ExitPattern")}
              </Button>
            ) : styleStateMenu}
          />
          {isBlockHidden(codec, node, currentViewport(state)) && (
            <span class="npe-block-visibility-info">
              <WpIcon name="unseen" size={24} />
              <span>
                {blockVisibility(node) === false
                  ? __("BlockPanel.BlockIsHidden")
                  : sprintf(
                      __("BlockPanel.BlockIsHiddenOn"),
                      currentViewport(state) === "desktop"
                        ? __("PreviewDropdown.Desktop")
                        : currentViewport(state) === "tablet"
                          ? __("PreviewDropdown.Tablet")
                          : __("PreviewDropdown.Mobile"),
                    )}
              </span>
            </span>
          )}
        </>
      ) : (
        <div class="npe-insp__head">
          <span class="npe-insp__icon">
            <Icon name={definition.icon} size={18} />
          </span>
          <div class="npe-insp__title">
            <strong>{blockName(node) || title}</strong>
            <span>{describeTarget(store, target)}</span>
          </div>
          <span class="np-spacer" />
          {menu.length > 0 && (
            <DropMenu
              label={
                hasTransforms(codec, target) ? __("BlockPanel.Transform") : __("BlockPanel.WrapIn")
              }
              items={menu}
              buttonClass="np-btn np-btn--ghost np-btn--sm"
              align="end"
              onClose={() => view.focus()}
            >
              {hasTransforms(codec, target) ? __("BlockPanel.Transform") : __("BlockPanel.WrapIn")}
              <Icon name="chevron-down" size={14} />
            </DropMenu>
          )}
        </div>
      )}
      {responsive ? responsivePanels() : <>
      {tabs && defaultEditing && (
        <div class="npe-cover-tabs" role="tablist" aria-label={__("Inspector.Sidebar")}>
          {tabs.map((name) => (
            <button
              type="button"
              key={name}
              role="tab"
              id={`${tabsPrefix}-tab-${name}`}
              aria-selected={tab === name}
              aria-controls={`${tabsPrefix}-panel-${name}`}
              tabIndex={tab === name ? 0 : -1}
              onClick={() => setTab({ id: node.attrs.id, tab: name })}
              onKeyDown={(event) => {
                if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
                event.preventDefault();
                const rtl =
                  (getComputedStyle(event.currentTarget).direction ||
                    event.currentTarget.closest("[dir]")?.getAttribute("dir") ||
                    "ltr") === "rtl";
                const step = (event.key === "ArrowRight" ? 1 : -1) * (rtl ? -1 : 1);
                const next =
                  tabs[
                    event.key === "Home"
                      ? 0
                      : event.key === "End"
                        ? tabs.length - 1
                        : (tabs.indexOf(name) + step + tabs.length) % tabs.length
                  ]!;
                setTab({ id: node.attrs.id, tab: next });
                document.getElementById(`${tabsPrefix}-tab-${next}`)?.focus();
              }}
            >
              <WpIcon name={name === "list" ? "list-view" : name === "content" ? "page" : name === "settings" ? "cog" : "styles"} />
              <span class="np-sr">
                {name === "list"
                  ? __("ListInspector.ListView")
                  : name === "content"
                  ? __("CommandPalette.Content")
                  : name === "settings"
                    ? __("Cover.Settings")
                    : __("Cover.Styles")}
              </span>
            </button>
          ))}
        </div>
      )}
      <InspectorTabPanel tabs={tabs} prefix={tabsPrefix} selected={tab}>
        {accordionSidebar && tab === "list" && <ListView store={store} rootId={String(node.attrs.id)} announce={announce} />}
        {gallerySidebar && tab === "list" && <GalleryImagesPanel key={prefix} store={store} id={String(node.attrs.id)} announce={announce} />}
        {definition.name === "core/site-logo" && autoInspector && (
          <SiteLogoSettingsPanel
            store={store}
            node={node}
            prefix={prefix}
            sidebar={sidebar}
            onChange={setAttrs}
          />
        )}
        {definition.name === "core/site-title" &&
          autoInspector &&
          (!siteTitleSidebar || tab === "settings") && (
            <Box title={__("Navigation.Settings")} sidebar={sidebar}>
              <ToggleControl
                id={`${prefix}-isLink`}
                label={__("SiteIdentity.LinkToHome")}
                value={node.attrs.isLink !== false}
                disabled={!view.editable}
                onChange={(value) => setAttrs({ isLink: value }, true)}
              />
              {node.attrs.isLink !== false && (
                <ToggleControl
                  id={`${prefix}-linkTarget`}
                  label={
                    siteTitleSidebar
                      ? __("WpLinkPopover.OpenInNewTab")
                      : __("ImageLink.OpenInNewWindow")
                  }
                  value={node.attrs.linkTarget === "_blank"}
                  disabled={!view.editable}
                  onChange={(value) => setAttrs({ linkTarget: value ? "_blank" : "_self" }, true)}
                />
              )}
            </Box>
          )}
        {defaultEditing && definition.name === "core/icon" && <IconPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce} />}
        {listPanel && (
          <ListInspector
            key={prefix}
            store={store}
            definition={definition}
            node={node}
            prefix={prefix}
            onChange={setAttrs}
            announce={announce}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />}
          />
        )}
        {dateVariation && dataSection !== "styles" && autoInspector && (
          <PostDateSettingsPanel
            key={prefix}
            store={store}
            node={node}
            definition={definition}
            prefix={prefix}
            sidebar={sidebar}
            site={site}
            onChange={setAttrs}
          />
        )}
        {definition.name === "core/navigation-overlay-close" && autoInspector && (
          <NavigationOverlayClosePanel
            node={node}
            sidebar={sidebar}
            disabled={!view.editable}
            onChange={setAttrs}
          />
        )}
        {NAVIGATION_BLOCKS.includes(definition.name) && (!navigationSidebar || tab === "settings") &&
          autoInspector && (
            <NavigationSettingsPanel
              contentOnly={!defaultEditing}
              showLayout={!navigationSidebar}
              key={prefix}
              store={store}
              node={node}
              prefix={prefix}
              sidebar={sidebar}
              announce={announce}
            />
          )}
        {definition.name === "core/page-list" && autoInspector && (
          <PageListPanel key={prefix} store={store} node={node} prefix={prefix} />
        )}
        {definition.name === "core/media-text" && autoInspector && (
          <MediaTextPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {definition.name === "core/more" && autoInspector && (
          <ContentBoundaryPanel key={prefix} store={store} node={node} prefix={prefix} />
        )}
        {definition.name === "core/read-more" && autoInspector && (
          <ReadMorePanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {definition.name === "core/breadcrumbs" && autoInspector && (
          <BreadcrumbsPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce} />
        )}
        {definition.name === "core/archives" && autoInspector && (
          <ArchivesPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce} />
        )}
        {definition.name === "core/categories" && autoInspector && (
          <CategoriesPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {definition.name === "core/post-time-to-read" && autoInspector && (
          <PostTimeToReadPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {navigationQueryTitle && autoInspector && (
          <NavigationQueryTitlePanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {definition.name === "core/search" && autoInspector && (
          <SearchPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce} />
        )}
        {definition.name === "core/avatar" && autoInspector && (
          <AvatarPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {definition.name === "core/loginout" && autoInspector && (
          <LoginOutPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {POST_LEAVES.includes(definition.name) && dataSection !== "styles" && autoInspector && <PostLeafSettingsPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} announce={announce} />}
        {definition.name === "core/post-featured-image" && autoInspector && <PostFeaturedImagePanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} announce={announce} section={dataSection} />}
        {definition.name === "core/post-template" && autoInspector && <PostTemplatePanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} announce={announce} />}
        {FINITE_NAMES.includes(definition.name) && autoInspector && ((!accordionSidebar && !detailsSidebar) || tab === "settings") && <FiniteSettingsPanel key={prefix} store={store} node={node} prefix={prefix} />}
        {definition.name === "core/html" && autoInspector && <HtmlSettingsPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} announce={announce} />}
        {definition.name === "core/pattern-ref" && autoInspector && <PatternRefPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} announce={announce} />}
        {definition.name === "core/table" && autoInspector && <TableSettingsPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} announce={announce} />}
        {["core/columns", "core/column"].includes(definition.name) && autoInspector && <ColumnsSettingsPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} announce={announce} />}
        {definition.name === "core/post-terms" && autoInspector && (
          <PostTermsPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {["core/terms-query", "core/term-template", "core/term-name", "core/term-count", "core/term-description"].includes(definition.name) && autoInspector && (
          <TermsQueryPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce} section={dataSection}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {definition.name.startsWith("core/comment") && (definition.name !== "core/comments" || !dataSidebar) && autoInspector && <CommentsPanel store={store} node={node} definition={definition} prefix={prefix} site={site} />}
        {definition.name === "core/latest-comments" && dataSection !== "styles" && autoInspector && <LatestCommentsPanel store={store} node={node} definition={definition} prefix={prefix} />}
        {["core/social-links", "core/social-link"].includes(definition.name) && autoInspector && <SocialLinksPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce} beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />}
        {["core/playlist", "core/playlist-track"].includes(definition.name) && autoInspector && <PlaylistPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce} beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />}
        {populatedFile && dataSection !== "styles" && autoInspector && <FileSettingsPanel key={prefix} store={store} node={node} prefix={prefix} />}
        {embed && dataSection !== "styles" && autoInspector && (
          <EmbedSettingsPanel key={prefix} store={store} target={target} onChange={setAttrs} />
        )}
        {populatedAudio && dataSection !== "styles" && autoInspector && <AudioSettingsPanel key={prefix} store={store} node={node} prefix={prefix} />}
        {rss && autoInspector && (
          <RssPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce} editing={rssEditing} section={dataSection}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {definition.name === "core/latest-posts" && autoInspector && (
          <LatestPostsPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {definition.name === "core/tag-cloud" && autoInspector && (
          <TagCloudPanel key={prefix} store={store} node={node} definition={definition} prefix={prefix} sidebar={sidebar} announce={announce} section={dataSection}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />} />
        )}
        {definition.name === "core/cover" && autoInspector && (
          <CoverInspector
            key={prefix}
            store={store}
            node={node}
            definition={definition}
            prefix={prefix}
            sidebar={sidebar}
            announce={announce}
            beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />}
          />
        )}
        {queryPanel && (
          <QueryPanel
            announce={announce}
            key={prefix}
            store={store}
            node={node}
            definition={definition}
            prefix={prefix}
            onChange={setAttrs}
          />
        )}
        {paginationPanel && (
          <QueryPaginationPanel
            announce={announce}
            key={prefix}
            store={store}
            node={node}
            definition={definition}
            prefix={prefix}
            onChange={setAttrs}
          />
        )}
        {populatedVideo && !isGifVideo(node.attrs) && dataSection !== "styles" && autoInspector && (
          <VideoSettingsPanel
            key={prefix}
            store={store}
            node={node}
            prefix={prefix}
            sidebar={sidebar}
            onChange={setAttrs}
          />
        )}
        {definition.name === "core/gallery" && (!gallerySidebar || tab === "settings") && autoInspector && (
          <GallerySettingsPanel
            key={prefix}
            store={store}
            node={node}
            prefix={prefix}
            onChange={setAttrs}
          />
        )}
        {definition.name === "core/image" && imageContent && autoInspector && (
          <ImageMediaControl
            prefix={prefix}
            onChange={setAttrs}
            props={{
              store,
              target,
              definition,
              announce,
              run: (command) => {
                if (view.editable) command(view.state, view.dispatch, view);
              },
              can: (command) => view.editable && command(view.state),
            }}
          />
        )}
        {definition.name === "core/image" && imageSettings && autoInspector && (
          <ImageResolutionPanel key={prefix} store={store} node={node} prefix={prefix} />
        )}
        {imageSettings && tab !== "list" && !((accordionSidebar || detailsSidebar) && tab === "styles") &&
          !((embed || populatedVideo) && dataSection === "styles") &&
          !listPanel &&
          !queryPanel &&
          !paginationPanel &&
          definition.name !== "core/loginout" &&
          autoInspector &&
          attributes.length > 0 && (
            <Box
              title={
                definition.name === "core/video"
                  ? __("VideoSettings.Source")
                  : sidebar && definition.name === "core/paragraph"
                    ? __("BlockPanel.Typography")
                    : definition.title
              }
              sidebar={sidebar}
              open={definition.name !== "core/video"}
            >
              <AttributeControls
                definition={definition}
                node={node}
                palette={store.palette}
                apiBase={store.context?.apiBase}
                attachedTo={store.media.attachedTo ?? undefined}
                prefix={prefix}
                onChange={(name, value) => setAttrs({ [name]: value })}
                onChangeMany={setAttrs}
                exclude={dedicatedAttributes}
              />
            </Box>
          )}
        {defaultEditing && imageSettings && !zoomGroup && module?.inspector && plugins && (
          <div class="npe-insp__module">
            <ModuleSlot
              support={plugins}
              module={module}
              slot="inspector"
              editProps={blockEditProps({
                codec,
                view,
                plugins,
                definition,
                node,
                pos: () => blockTarget(view.state)?.pos,
                selected: true,
              })}
            />
          </div>
        )}
        {defaultEditing && tab !== "list" && (!imageSidebar || tab !== "content") &&
          !listPanel &&
          !queryPanel &&
          !paginationPanel &&
          !tabbedSupports &&
          !["core/table", "core/columns", "core/column"].includes(definition.name) &&
          definition.name !== "core/icon" && definition.name !== "core/search" && definition.name !== "core/avatar" && definition.name !== "core/cover" && definition.name !== "core/media-text" && definition.name !== "core/read-more" && definition.name !== "core/categories" && definition.name !== "core/archives" && definition.name !== "core/breadcrumbs" && definition.name !== "core/post-terms" && definition.name !== "core/post-time-to-read" && definition.name !== "core/rss" && definition.name !== "core/social-links" && definition.name !== "core/social-link" && definition.name !== "core/latest-posts" && definition.name !== "core/tag-cloud" && !["core/terms-query", "core/term-template", "core/term-name", "core/term-count", "core/term-description", "core/playlist", "core/playlist-track"].includes(definition.name) && (
            <SupportsPanels
              store={store}
              announce={announce}
              sidebar={sidebar}
              section={
                zoomGroup
                  ? "zoom"
                  : tabs
                    ? tab === "styles"
                      ? "styles"
                      : "advanced"
                    : undefined
              }
              definition={(definition.name === "core/navigation" && !navigationSidebar) ||
                definition.name === "core/post-template" && effectiveLayout(definition, node.attrs)?.type === "grid"
                ? { ...definition, supports: { ...definition.supports, layout: false } } : definition}
              node={node}
              palette={store.palette}
              prefix={prefix}
              onChange={(name, value) => setAttrs({ [name]: value })}
              onChangeMany={navigationSidebar
                ? (patch, separate) => setAttrs(navigationLayoutPatch(node, patch), separate)
                : setAttrs}
              beforeAdvanced={
                <BindingsPanel store={store} target={target} definition={definition} />
              }
              advancedContent={
                definition.name === "core/details" ? <FiniteDetailsName store={store} node={node} prefix={prefix} /> :
                definition.name === "core/comments" && dataSidebar && autoInspector
                  ? <CommentsPanel store={store} node={node} definition={definition} prefix={prefix} site={site} />
                  : undefined
              }
            />
          )}
      </InspectorTabPanel>
      {definition.name === "core/post-author" && defaultEditing && autoInspector && !zoomGroup && (
        <PostAuthorRecreate store={store} node={node} definition={definition} />
      )}
      {!zoomGroup && footer?.(target)}
      </>}
    </div>
  );
}

/** 仅启用分栏时包裹面板，其他检查器保持原有结构。 */
function InspectorTabPanel({
  tabs,
  prefix,
  selected,
  children,
}: {
  readonly tabs: readonly InspectorTab[] | null;
  readonly prefix: string;
  readonly selected: InspectorTab;
  readonly children: ComponentChildren;
}) {
  return tabs ? (
    <>
      <div key="current" role="tabpanel" id={`${prefix}-panel-${selected}`} aria-labelledby={`${prefix}-tab-${selected}`}>
        {children}
      </div>
      {tabs.filter((name) => name !== selected).map((name) => (
        <div key={name} role="tabpanel" id={`${prefix}-panel-${name}`} aria-labelledby={`${prefix}-tab-${name}`} hidden />
      ))}
    </>
  ) : (
    <>{children}</>
  );
}
