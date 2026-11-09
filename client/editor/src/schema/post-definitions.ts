/** 文章动态叶的离线定义；真实宿主定义优先，作者能力由共同声明投影。 */
import { __ } from "@netpress/editor-sdk";
import type { BlockDefinition } from "./definitions";

const appearance = { elements: { type: "object" as const }, textAlign: { type: "enum" as const, values: ["left", "center", "right", "justify"] }, customCss: { type: "string" as const, default: null, maxLength: 8192 } };
const link = { isLink: { type: "boolean" as const, default: false }, linkTarget: { type: "string" as const, default: "_self" } };
export const POST_BLOCK_DEFINITIONS: readonly BlockDefinition[] = [
  { name: "core/post-featured-image", get title() { return __("CoreBlocks.PostFeaturedImage"); }, get description() { return __("CoreBlocks.DisplayAPostSFeaturedImage"); }, category: "theme", icon: "media", usesContext: ["contentId", "contentType"], render: "renderer", content: { kind: "none" }, supports: { anchor: true, align: ["left", "center", "right", "wide", "full"] },
    attributes: {
      size: { type: "enum", values: ["thumbnail", "medium", "large", "full"], default: "large" },
      ...link, rel: { type: "string", default: "" }, aspectRatio: { type: "string", default: "auto" },
      width: { type: "string", default: null }, height: { type: "string", default: null },
      scale: { type: "enum", values: ["cover", "contain", "fill"], default: null },
      dimRatio: { type: "integer", default: 0, min: 0, max: 100 },
      overlayColor: { type: "string", default: null }, customOverlayColor: { type: "string", default: null },
      gradient: { type: "string", default: null }, customGradient: { type: "string", default: null },
      duotone: { type: "array", items: "string", default: null }, duotonePreset: { type: "string", default: null },
      useFirstImageFromPost: { type: "boolean", default: false },
    } },
  { name: "core/post-content", get title() { return __("PostContent.Title"); }, get description() { return __("PostContent.Description"); }, category: "theme", icon: "post-content", usesContext: ["contentId", "contentType"], render: "renderer", content: { kind: "none" },
    attributes: { tagName: { type: "enum", values: ["div", "main", "section", "article"], default: "div" }, customCss: { type: "string", default: null, maxLength: 8192 }, elements: { type: "object" }, layout: { type: "object" }, backgroundImage: { type: "object" },
      backgroundSize: { type: "string", default: null, maxLength: 64 }, backgroundPosition: { type: "string", default: null, maxLength: 64 }, backgroundRepeat: { type: "enum", values: ["repeat", "no-repeat"], default: null } } },
  { name: "core/post-author-name", get title() { return __("PostAuthorName.Title"); }, get description() { return __("PostAuthorName.Description"); }, category: "theme", icon: "post-author", usesContext: ["contentId", "contentType"], render: "renderer", content: { kind: "none" },
    attributes: { ...appearance, ...link } },
  { name: "core/post-title", get title() { return __("Decorations.Title"); }, category: "theme", icon: "heading", usesContext: ["contentId", "contentType"], render: "renderer", content: { kind: "none" },
    attributes: { ...appearance, ...link, level: { type: "integer", default: 2, min: 0, max: 6 }, levelOptions: { type: "array", items: "integer", default: null }, placeholder: { type: "string", default: null }, rel: { type: "string", default: "" } } },
  { name: "core/post-excerpt", get title() { return __("PostSummary.Excerpt"); }, version: 2, category: "theme", icon: "paragraph", usesContext: ["contentId", "contentType"], render: "renderer", content: { kind: "none" },
    attributes: { ...appearance, length: { type: "integer", default: 120, min: 1, max: 1000 }, excerptLength: { type: "integer", default: 55, min: 0, max: 100 }, showMoreOnNewLine: { type: "boolean", default: true }, moreText: { type: "richtext", default: "" } } },
  { name: "core/post-author", get title() { return __("PostLeafSettings.AuthorDeprecated"); }, version: 2, category: "theme", icon: "user", usesContext: ["contentId", "contentType"], render: "renderer", content: { kind: "none" }, supports: { inserter: false },
    attributes: { ...appearance, ...link, prefix: { type: "string", default: "" }, byline: { type: "richtext", default: null }, avatarSize: { type: "integer", default: 48, min: 1, max: 512 }, showAvatar: { type: "boolean", default: true }, showBio: { type: "boolean", default: false }, duotone: { type: "array", items: "string", default: null }, duotonePreset: { type: "string", default: null } } },
];
