import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import type { CoverFocalPoint } from "../schema/cover";
import { imageSource, nodeName } from "../schema/schema";
import { findById, newId } from "../serialize/ids";
import { allowsBlockTypes } from "./allowed-blocks";
import { setBlockMarkup } from "./blocks";
import { coverIsDark, coverOverlayIsManual, emptyCoverColor } from "./cover-color";
import { canInsertChildren, canRemoveBlock } from "./locks";

export const coverFocalPreviewEvent = "npe:cover-focal-preview";
export interface CoverFocalPreview {
  readonly id: string;
  readonly point: CoverFocalPoint | null;
}

/** 把图片转成真正的封面，将富文本说明作为第一个子段落，单次撤销恢复原图。 */
export function imageToCover(id: string): Command {
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    const cover = state.schema.nodes[nodeName("core/cover")];
    const paragraph = state.schema.nodes[nodeName("core/paragraph")];
    if (
      view?.editable === false ||
      !target ||
      !cover ||
      !paragraph ||
      target.node.type.name !== nodeName("core/image")
    )
      return false;
    const { node, pos } = target;
    const src = imageSource(node.attrs);
    if (
      (!src && !node.attrs.media) ||
      Object.keys(bindingsOf(node)).length ||
      !canRemoveBlock(state, pos)
    )
      return false;
    const at = state.doc.resolve(pos);
    if (
      !allowsBlockTypes(at.parent, [cover]) ||
      !canInsertChildren(state, at.depth ? at.before() : null) ||
      !at.parent.canReplaceWith(at.index(), at.index() + 1, cover)
    )
      return false;
    if (dispatch) {
      const content = paragraph.create(
        { id: newId(), align: "center", fontSize: "large" },
        node.content,
      );
      const converted = cover.create(
        {
          id,
          media: node.attrs.media,
          src,
          alt: node.attrs.isDecorative ? "" : node.attrs.alt,
          dimRatio: 50,
          align: node.attrs.align === "none" ? null : node.attrs.align,
          duotone: node.attrs.duotone,
          duotonePreset: node.attrs.duotonePreset,
        },
        content,
      );
      const tr = closeHistory(state.tr).replaceWith(pos, pos + node.nodeSize, converted);
      dispatch(tr.setSelection(NodeSelection.create(tr.doc, pos)).scrollIntoView());
    }
    return true;
  };
}

/** 在封面媒体工具栏和空白占位器之间共享特色图片切换。 */
export function setCoverFeaturedImage(id: string, enabled: boolean): Command {
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    if (!target || target.node.type.name !== nodeName("core/cover")) return false;
    const attrs = target.node.attrs;
    const manual = coverOverlayIsManual(attrs);
    const dimRatio = attrs.dimRatio === 100 ? 50 : attrs.dimRatio;
    return setCoverBackground(id, {
      useFeaturedImage: enabled,
      src: "",
      media: null,
      backgroundType: "image",
      dimRatio,
      isUserOverlayColor: manual,
      ...(enabled || manual ? {} : { overlayColor: null, customOverlayColor: null }),
      isDark: coverIsDark(dimRatio, manual ? attrs.customOverlayColor : emptyCoverColor, emptyCoverColor),
    })(state, dispatch, view);
  };
}

/** 设置封面的背景，并只在空封面首次选择背景时初始化可编辑文字。 */
export function setCoverBackground(id: string, patch: Readonly<Record<string, unknown>>): Command {
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    if (!target || target.node.type.name !== nodeName("core/cover") || view?.editable === false)
      return false;
    const bindings = bindingsOf(target.node);
    if (Object.keys(patch).some((name) => bindings[name])) return false;
    if (dispatch) {
      const { node, pos } = target;
      const tr = setBlockMarkup(closeHistory(state.tr), pos, { ...node.attrs, ...patch });
      if (
        !node.childCount &&
        (patch.src ||
          patch.media ||
          patch.useFeaturedImage ||
          patch.overlayColor ||
          patch.customOverlayColor ||
          patch.overlayGradient ||
          patch.customOverlayGradient) &&
        canInsertChildren(state, pos)
      ) {
        const paragraph = state.schema.nodes[nodeName("core/paragraph")];
        if (paragraph)
          tr.insert(
            pos + 1,
            paragraph.create({ id: newId(), align: "center", fontSize: "large" }),
          );
      }
      dispatch(tr);
    }
    return true;
  };
}
