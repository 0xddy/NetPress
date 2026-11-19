import { StructureView } from "./structure-setup";
import { tableCellView } from "./table-cell";
import { TABLE_CELL } from "../../schema/canvas";
import { shortcodeView } from "./shortcode";
import { FileView } from "./file";
import { FiniteView } from "./finite";
import { FINITE_NAMES } from "../../schema/finite-definitions";
import { PostLeafView } from "./post-leaf";
import { PostContentView } from "./post-content";
import { SocialLinksView, SocialLinkView } from "./social-links";
import { audioView } from "./audio";
import { playlistView, playlistTrackView } from "./playlist";
import { CommentTemplateView } from "./comment-template";
import { CommentsContainerView, commentsPreview } from "./comments";
import { BreadcrumbsView } from "./breadcrumbs";
import { IconView } from "./icon";
import { DateWidgetsView } from "./date-widgets";
import { MathView } from "./math";
import { SearchView } from "./search";
import { avatarView } from "./avatar";
import { PostNavigationLinkView } from "./post-navigation-link";
import { queryTitleView } from "./query-title";
import { loginoutView } from "./loginout";
import { SpacerView } from "./spacer";
import { __ } from "@netpress/editor-sdk";
import { PageListView } from "./page-list";
import { CategoriesView } from "./categories";
import { PostTermsView } from "./post-terms";
import "./post-author-biography.css";
import "./post-time-to-read.css";
import { RssView } from "./rss";
import { LatestPostsView } from "./latest-posts";
import { TagCloudView } from "./tag-cloud";
/**
 * 节点视图表：节点名 → 构造器。图片在 image.ts；图集 / 视频 / 嵌入各一个文件，结构照 image.ts；
 * 插件区块（以及任何带编辑模块的原子区块）走 plugin.tsx；同步样板的引用块走 pattern.ts（也是 plugin.tsx 那一套）。
 */
import { PATTERN_REF } from "../../patterns/service";
import type { BlockDefinition } from "../../schema/definitions";
import { nodeName, UNKNOWN } from "../../schema/schema";
import type { Codec } from "../../serialize/json";
import { classicView } from "./classic-block";
import { htmlView } from "./html-block";
import { unknownView } from "./unknown-block";
import { CoverView } from "./cover";
import { MediaTextView } from "./media-text";
import { ContentBoundaryView } from "./content-boundary";
import { embedView } from "./embed";
import { galleryAwareImageView, galleryView } from "./gallery";
import { patternRefView } from "./pattern";
import { PostCommentsFormView } from "./post-comments-form";
import { postCommentsView } from "./post-comments";
import { pluginView, usesPluginView } from "./plugin";
import type { NodeViewMap, ViewContext } from "./types";
import { videoView } from "./video";
import { PostTemplateView } from "./query";
import { TermLeafView, TermsQueryView } from "./terms-query";
import { QueryBlockView } from "./query-block";
import { QueryTotalView } from "./query-total";
import { bindingView } from "./bindings";
import { QuoteCitationView } from "../quote-citation";
import { FootnotesView } from "../footnotes";
import { ButtonView } from "./button";
import { SiteLogoView } from "./site-logo";
import { SiteIdentityView } from "./site-identity";
import { NavigationMenuView, SharedNavigationView } from "./navigation-menu";
import { NavigationOverlayCloseView } from "./navigation-overlay-close";
import { isSharedNavigation } from "../navigation-menu";
import {
  QueryContainerView,
  QueryPaginationLinkView,
  QueryPaginationNumbersView,
} from "./query-pagination";

export { EMBED_EDIT_EVENT, type NodeViewMap, type PluginSupport, type ViewContext } from "./types";

/** 建节点视图表；给了 codec 与定义才登记插件区块与同步样板的视图。 */
export function createNodeViews(
  context: ViewContext,
  codec?: Codec,
  definitions: readonly BlockDefinition[] = [],
): NodeViewMap {
  const views: NodeViewMap = {
    [UNKNOWN]: unknownView(context),
    [nodeName("core/shortcode")]: shortcodeView,
    [nodeName("core/math")]: (node, view, getPos) => new MathView(node, view, getPos, definitions.find(item => item.name === "core/math")!, context),
    [nodeName("core/button")]: (node, view) => new ButtonView(node, view),
    [nodeName("core/footnotes")]: (node, view, getPos) => new FootnotesView(node, view, getPos),
    [nodeName("core/quote")]: (node, view, getPos) => new QuoteCitationView(node, view, getPos),
    [nodeName("core/pullquote")]: (node, view, getPos) => new QuoteCitationView(node, view, getPos),
    [nodeName("core/site-logo")]: (node, view, getPos) => new SiteLogoView(node, view, getPos, context),
    [nodeName("core/image")]: galleryAwareImageView(context, definitions.find(item => item.name === "core/image")),
    [nodeName("core/gallery")]: galleryView(context, definitions.find((item) => item.name === "core/gallery"), codec),
    [nodeName("core/video")]: videoView(context, definitions.find((item) => item.name === "core/video")),
    [nodeName("core/file")]: (node, view, getPos) => new FileView(node, view, getPos, context, definitions.find(item => item.name === "core/file")),
    [nodeName("core/audio")]: audioView(context),
    [nodeName("core/playlist")]: playlistView(context),
    [nodeName("core/playlist-track")]: playlistTrackView(context),
    [nodeName("core/embed")]: embedView(context, definitions.find((item) => item.name === "core/embed")),
  };
  for (const name of FINITE_NAMES) if (definitions.some(item => item.name === name)) views[nodeName(name)] = (node, view, getPos, decorations) => new FiniteView(node, view, getPos, definitions.find(item => item.name === name)!, decorations);
  const cover = definitions.find((definition) => definition.name === "core/cover");
  if (cover)
    views[nodeName("core/cover")] = (node, view, getPos) => new CoverView(node, view, getPos, context, cover);
  const mediaText = definitions.find((definition) => definition.name === "core/media-text");
  for (const definition of definitions.filter((definition) => ["core/more", "core/nextpage"].includes(definition.name)))
    views[nodeName(definition.name)] = (node, view, getPos) => new ContentBoundaryView(node, view, getPos, definition);
  if (mediaText)
    views[nodeName("core/media-text")] = (node, view, getPos) => new MediaTextView(node, view, getPos, context, mediaText);
  const spacer = definitions.find((definition) => definition.name === "core/spacer");
  if (spacer) views[nodeName("core/spacer")] = (node, view, getPos) => new SpacerView(node, view, getPos, spacer);
  const icon = definitions.find(definition => definition.name === "core/icon");
  if (icon) views[nodeName("core/icon")] = (node, view, getPos) => new IconView(node, view, getPos, icon, context);
  if (!codec) return views;
  views[nodeName("core/freeform")] = classicView(context);
  views[nodeName("core/html")] = htmlView(context);
  views[nodeName("core/terms-query")] = (node, view, getPos) => new TermsQueryView(node, view, getPos, codec);
  for (const definition of definitions.filter(item => ["core/term-name", "core/term-count", "core/term-description"].includes(item.name)))
    views[nodeName(definition.name)] = (node, view, getPos) => new TermLeafView(node, view, getPos, definition, context, codec);
  views[nodeName("core/query")] = (node, view, getPos) =>
    new QueryBlockView(node, view, getPos, context, codec);
  views[nodeName("core/post-template")] = (node, view, getPos) =>
    new PostTemplateView(node, view, getPos, context, codec);
  views[nodeName("core/term-template")] = (node, view, getPos) =>
    new PostTemplateView(node, view, getPos, context, codec);
  for (const definition of definitions) {
    const name = nodeName(definition.name);
    if (name in views) continue;
    if (definition.name === "core/comments") {
      const legacy = commentsPreview(context, codec, definition);
      views[name] = (node, view, getPos) => node.attrs.legacy ? legacy(node, view, getPos) : new CommentsContainerView(node, definition);
    }
    else if (definition.name === "core/comment-template")
      views[name] = (node, view, getPos) => new CommentTemplateView(node, view, getPos, context, codec);
    else if (["core/comments-title", "core/comment-author-name", "core/comment-date", "core/comment-content", "core/comment-edit-link", "core/comment-reply-link", "core/latest-comments"].includes(definition.name))
      views[name] = commentsPreview(context, codec, definition);
    else if (definition.name === "core/comments-pagination")
      views[name] = node => new CommentsContainerView(node, definition);
    else if (["core/comments-pagination-previous", "core/comments-pagination-next"].includes(definition.name))
      views[name] = node => {
        const result = new QueryPaginationLinkView(node, { ...definition, name: definition.name.replace("comments-pagination", "query-pagination") });
        result.dom.dataset.block = definition.name;
        result.dom.classList.add(`wp-block-${definition.name.slice(5)}`);
        const label = (definition.name.endsWith("previous") ? __("CommentsBlock.OlderComments") : __("CommentsBlock.NewerComments"));
        result.contentDOM.dataset.placeholder = label;
        result.contentDOM.setAttribute("aria-label", label);
        return result;
      };
    else if (definition.name === "core/comments-pagination-numbers")
      views[name] = node => {
        const result = new QueryPaginationNumbersView(node, definition);
        result.dom.classList.add("wp-block-comments-pagination-numbers");
        return result;
      };
    else if (definition.name === "core/page-list")
      views[name] = (node, view, getPos) => new PageListView(node, view, getPos, definition, context);
    else if (definition.name === "core/categories")
      views[name] = (node, view, getPos) => new CategoriesView(node, view, getPos, definition, context);
    else if (definition.name === "core/post-navigation-link")
      views[name] = (node, view, getPos) => new PostNavigationLinkView(node, view, getPos, definition);
    else if (definition.name === "core/query-title")
      views[name] = queryTitleView(context, codec, definition);
    else if (definition.name === "core/avatar")
      views[name] = avatarView(context, codec, definition);
    else if (definition.name === "core/loginout")
      views[name] = loginoutView(context, codec, definition);
    else if (["core/post-featured-image", "core/post-title", "core/post-excerpt", "core/post-author", "core/post-author-name"].includes(definition.name))
      views[name] = (node, view, getPos) => new PostLeafView(node, view, getPos, definition, context, codec);
    else if (definition.name === "core/post-content")
      views[name] = (node, view, getPos) => new PostContentView(node, view, getPos, definition, context, codec);
    else if (definition.name === "core/post-terms")
      views[name] = (node, view, getPos) => new PostTermsView(node, view, getPos, definition, context, codec);
    else if (definition.name === "core/post-comments-form")
      views[name] = (node, view, getPos) => new PostCommentsFormView(node, view, getPos, definition, context, codec);
    else if (["core/post-comments-count", "core/post-comments-link"].includes(definition.name))
      views[name] = postCommentsView(context, codec, definition);
    else if (definition.name === "core/post-time-to-read")
      views[name] = pluginView(context, codec, definition);
    else if (definition.name === "core/post-author-biography") {
      const biographyView = pluginView(context, codec, definition, {
        emptyText: __("PostAuthorBiography.Placeholder"),
      });
      views[name] = (node, view, getPos) => {
        const preview = biographyView(node, view, getPos);
        // 简介里的作者链接只供预览，画布内点击不能离开编辑器。
        preview.dom.addEventListener("click", (event) => {
          if (event.target instanceof Element && event.target.closest("a")) event.preventDefault();
        });
        return preview;
      };
    }
    else if (["core/table", "core/columns"].includes(definition.name))
      views[name] = (node, view, getPos) => new StructureView(node, view, getPos, codec, definition);
    else if (definition.name === "core/search")
      views[name] = (node, view, getPos) => new SearchView(node, view, getPos, definition);
    else if (definition.name === "core/social-links")
      views[name] = (node, view, getPos) => new SocialLinksView(node, view, getPos, definition);
    else if (definition.name === "core/social-link")
      views[name] = (node, view, getPos) => new SocialLinkView(node, view, getPos, context, definition);
    else if (definition.name === "core/rss")
      views[name] = (node, view, getPos) => new RssView(node, view, getPos, definition, context, codec);
    else if (definition.name === "core/latest-posts")
      views[name] = (node, view, getPos) => new LatestPostsView(node, view, getPos, definition, context, codec);
    else if (definition.name === "core/breadcrumbs")
      views[name] = (node, view, getPos) => new BreadcrumbsView(node, view, getPos, definition, context, codec);
    else if (["core/archives", "core/calendar"].includes(definition.name))
      views[name] = (node, view, getPos) => new DateWidgetsView(node, view, getPos, definition, context, codec);
    else if (definition.name === "core/tag-cloud")
      views[name] = (node, view, getPos) => new TagCloudView(node, view, getPos, definition, context, codec);
    else if (["core/site-title", "core/site-tagline"].includes(definition.name))
      views[name] = (node, view, getPos) => new SiteIdentityView(node, view, getPos, definition, context);
    else if (definition.name === "core/navigation-overlay-close")
      views[name] = (node, view, getPos) =>
        new NavigationOverlayCloseView(node, view, getPos, definition);
    else if (
      ["core/navigation", "core/navigation-link", "core/navigation-submenu", "core/home-link"].includes(
        definition.name,
      )
    )
      views[name] = (node, view, getPos) =>
        isSharedNavigation(node)
          ? new SharedNavigationView(node, context, codec, view)
          : new NavigationMenuView(node, view, getPos, definition, context, codec);
    else if (
      definition.name === "core/query-pagination" ||
      definition.name === "core/query-no-results"
    )
      views[name] = (node) => new QueryContainerView(node, definition);
    else if (
      definition.name === "core/query-pagination-previous" ||
      definition.name === "core/query-pagination-next"
    )
      views[name] = (node) => new QueryPaginationLinkView(node, definition);
    else if (definition.name === "core/query-pagination-numbers")
      views[name] = (node) => new QueryPaginationNumbersView(node, definition);
    else if (definition.name === "core/query-total")
      views[name] = (node, view, getPos) => new QueryTotalView(node, view, getPos, definition, context, codec);
    else if (definition.name === PATTERN_REF)
      views[name] = patternRefView(context, codec, definition, definitions);
    else if (definition.name === "core/template-part")
      views[name] = pluginView(context, codec, definition, {
        tag: (node) => typeof node.attrs.slug === "string" ? node.attrs.slug : __("Navigation.TemplatePart"),
        emptyText: __("RegionsPage.Empty"),
        inlinePart: true,
      });
    else if (usesPluginView(definition)) views[name] = pluginView(context, codec, definition);
  }
  for (const definition of definitions) {
    if (
      ["core/shortcode", "core/file", "core/post-featured-image", "core/post-content", "core/post-terms", "core/post-title", "core/post-excerpt", "core/post-author", "core/post-author-name"].includes(definition.name) ||
      // 原生表单没有可绑定作者字段；未知导入绑定保留且禁写，不能把其只读示意换成任意服务端 HTML。
      (definition.name === "core/post-comments-form" && !Object.values(definition.attributes).some((attribute) => attribute.bindable)) ||
      definition.content.kind === "blocks" ||
      (definition.content.kind === "textblocks" && definition.name !== "core/list-item")
    )
      continue;
    const name = nodeName(definition.name);
    views[name] = bindingView(views[name], context, codec, definition);
  }
  if (codec.schema.nodes[TABLE_CELL]) views[TABLE_CELL] = tableCellView;
  return views;
}
