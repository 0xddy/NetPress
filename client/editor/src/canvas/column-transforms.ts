/** WordPress 的布局专用变换优先于把整块包进一栏。 */
import type { Node, NodeType } from "prosemirror-model";
import { BORDER_ATTRIBUTES } from "../schema/border";
import { COLOR_ATTRIBUTES } from "../schema/colors";
import { mediaTextLayout } from "../schema/media-text";
import { BINDINGS_ATTR, EXTRA_ATTRS, NAME_ATTR, VISIBILITY_ATTR, nodeName } from "../schema/schema";
import { SPACING_ATTRIBUTES } from "../schema/spacing";
import { TYPOGRAPHY_ATTRIBUTES } from "../schema/typography";
import { captionedNode, type Codec } from "../serialize/json";

// 导入的列数可以远大于编辑器能即时展开的区块数量。
const MAX_EXPANDED_COLUMNS = 1000;

type AllocateId = () => string | null;

function layoutAttrs(source: Node, target: NodeType, omit: readonly string[]) {
  const extra: Record<string, unknown> = { ...source.attrs[EXTRA_ATTRS] };
  const attrs = { ...extra, ...source.attrs };
  for (const name of omit) {
    delete attrs[name];
    delete extra[name];
  }
  for (const name of Object.keys(target.spec.attrs ?? {})) delete extra[name];
  attrs[EXTRA_ATTRS] = Object.keys(extra).length > 0 ? extra : null;
  return attrs;
}

function mediaColumn(codec: Codec, source: Node, allocateId: AllocateId): Node | null {
  const attrs = source.attrs;
  const video = attrs.mediaType === "video";
  const type = codec.schema.nodes[nodeName(video ? "core/video" : "core/image")];
  if (!type) return null;
  const media = { id: allocateId(), media: attrs.mediaId, src: attrs.mediaUrl ?? "" };
  if (video) return captionedNode(type, { ...media, playsInline: false }, "");
  const bindings = attrs[BINDINGS_ATTR];
  const imageBindings = Object.fromEntries(
    Object.entries({ media: "mediaId", src: "mediaUrl", alt: "mediaAlt", link: "href" })
      .filter(([, name]) => bindings?.[name] != null)
      .map(([target, name]) => [target, bindings[name]]),
  );
  return captionedNode(type, {
    ...media,
    alt: attrs.mediaAlt ?? "",
    size: attrs.mediaSizeSlug ?? "full",
    link: attrs.href ?? "",
    linkClass: attrs.linkClass,
    linkDestination: attrs.linkDestination,
    linkTarget: attrs.linkTarget,
    rel: attrs.rel,
    [BINDINGS_ATTR]: Object.keys(imageBindings).length ? imageBindings : null,
  }, "");
}

const MEDIA_TEXT_APPEARANCE = [
  "align", "style", "gradient", "customGradient", "elements",
  ...COLOR_ATTRIBUTES, ...BORDER_ATTRIBUTES, ...SPACING_ATTRIBUTES, ...TYPOGRAPHY_ATTRIBUTES,
] as const;

/** undefined 表示改走通用变换，null 表示专用变换当前不可用。 */
export function columnsFromLayout(
  codec: Codec,
  source: Node,
  target: NodeType,
  allocateId: AllocateId,
): Node | null | undefined {
  const layout = source.attrs.layout;
  const count = layout?.columnCount;
  const fixedGrid = source.type.name === "core_group" && layout?.type === "grid" &&
    Number.isInteger(count) && count > 0;
  const mediaText = source.type.name === "core_media_text";
  if (!fixedGrid && !mediaText) return undefined;
  const column = codec.schema.nodes[nodeName("core/column")];
  if (!column) return null;
  const id = source.attrs.id ?? allocateId();
  if (fixedGrid) {
    if (count > MAX_EXPANDED_COLUMNS) return null;
    const children: Node[][] = Array.from({ length: count }, () => []);
    source.forEach((child, _offset, index) => children[index % count]!.push(child));
    const width = Number((100 / count).toFixed(2)) + "%";
    const columns = children.map((content) => column.createChecked({ id: allocateId(), width }, content));
    return target.createChecked({ ...layoutAttrs(source, target, ["layout"]), id }, columns);
  }
  const media = mediaColumn(codec, source, allocateId);
  if (!media) return null;
  const { width, right } = mediaTextLayout(source.attrs);
  const mediaSide = column.createChecked({ id: allocateId(), width: width + "%" }, media);
  const textSide = column.createChecked({ id: allocateId(), width: (100 - width) + "%" }, source.content);
  const appearance = Object.fromEntries(MEDIA_TEXT_APPEARANCE.map(name => [name, source.attrs[name]]));
  return target.createChecked({
    ...appearance,
    id,
    verticalAlign: source.attrs.verticalAlignment ?? "top",
    lock: source.attrs.lock,
    templateLock: source.attrs.templateLock,
    [NAME_ATTR]: source.attrs[NAME_ATTR],
    [VISIBILITY_ATTR]: source.attrs[VISIBILITY_ATTR],
  }, right ? [textSide, mediaSide] : [mediaSide, textSide]);
}

/** 一栏对应一个网格项；栏内多块用受限分组保持为一项。 */
export function gridFromColumns(source: Node, target: NodeType, allocateId: AllocateId): Node {
  const items: Node[] = [];
  source.forEach((column) => {
    if (column.childCount > 1) {
      items.push(target.createChecked({ id: allocateId(), layout: { type: "constrained" } }, column.content));
    } else if (column.firstChild) {
      items.push(column.firstChild);
    }
  });
  const layout = source.childCount ? { type: "grid", columnCount: source.childCount } : { type: "grid" };
  return target.createChecked({
    ...layoutAttrs(source, target, ["isStackedOnMobile", "verticalAlign", "verticalAlignment"]),
    id: source.attrs.id ?? allocateId(),
    layout,
  }, items);
}
