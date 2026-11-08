/** 图库链接菜单：按稳定身份读取媒体，再以一个事务修改实际图片子块。 */
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockMarkup } from "../canvas/blocks";
import { imageLightboxOverride, inheritedImageLightbox } from "../canvas/views/image-duotone";
import type { MediaInfo } from "../media/service";
import { imageSource } from "../schema/schema";
import { findById } from "../serialize/ids";
import { galleryImageLinkAttrs, type GalleryLinkMode } from "./gallery-links";
import type { SegmentProps } from "./segments";
import { ToolbarMenu } from "./ToolbarParts";

function images(node: Node) {
  const result: { node: Node; offset: number }[] = [];
  node.forEach((child, offset) => {
    if (child.type.name === "core_image") result.push({ node: child, offset });
  });
  return result;
}

export function GalleryLinkControl({ props }: { readonly props: SegmentProps }) {
  const { store } = props;
  const id: unknown = props.target.node.attrs.id;
  const identity = useRef(id);
  identity.current = id;
  const request = useRef(0);
  useLayoutEffect(() => {
    identity.current = id;
    return () => {
      identity.current = null;
      request.current++;
    };
  }, [id]);
  const allowed = (node: Node, mode: GalleryLinkMode) => {
    const bindings = bindingsOf(node);
    if (["link", "lightbox", "linkDestination"].some((key) => bindings[key])) return false;
    if ((mode === "media" || mode === "attachment") && (bindings.src || bindings.media))
      return false;
    const inherited = inheritedImageLightbox(node.attrs, store.palette);
    const enabled = imageLightboxOverride(node.attrs) ?? inherited;
    const desired = mode === "none" ? inherited : mode === "lightbox";
    return store.palette.canEditImageLightbox !== false || enabled === desired;
  };
  const command =
    (
      mode: GalleryLinkMode,
      snapshot?: Node,
      media = new Map<number, MediaInfo | null>(),
    ): Command =>
    (state, dispatch) => {
      if (
        typeof id !== "string" ||
        identity.current !== id ||
        !store.canvas.view.editable ||
        blockTarget(state)?.node.attrs.id !== id
      )
        return false;
      const found = findById(state.doc, id);
      if (!found || found.node.type.name !== "core_gallery" || bindingsOf(found.node).linkTo)
        return false;
      const children = images(found.node);
      if (!children.every(({ node }) => allowed(node, mode))) return false;
      if (snapshot) {
        const original = images(snapshot);
        if (
          children.length !== original.length ||
          children.some(({ node }, i) => {
            const before = original[i]!.node;
            return (
              node.attrs.id !== before.attrs.id ||
              node.attrs.media !== before.attrs.media ||
              imageSource(node.attrs) !== imageSource(before.attrs)
            );
          })
        )
          return false;
      }
      const patches = children.map(({ node }) =>
        galleryImageLinkAttrs(
          mode,
          node.attrs,
          media.get(node.attrs.media as number),
          inheritedImageLightbox(node.attrs, store.palette),
        ),
      );
      if (dispatch) {
        const view = store.canvas.view;
        let current = state;
        if (found.node.attrs.linkTo !== mode) {
          const parent = setBlockMarkup(closeHistory(state.tr), found.pos, {
            ...found.node.attrs,
            linkTo: mode,
          });
          parent.setSelection(NodeSelection.create(parent.doc, found.pos));
          dispatch(parent);
          // 父设置若被锁或其它事务过滤器拒绝，不继续批改子图。
          if (!view.state.doc.eq(parent.doc)) return true;
          current = view.state;
        }
        // 与原生的父设置、子图片两次变更一致：第一次撤销子链接，第二次撤销父模式。
        const tr = closeHistory(current.tr);
        children.forEach(({ node, offset }, index) =>
          setBlockMarkup(tr, found.pos + 1 + offset, { ...node.attrs, ...patches[index] }),
        );
        tr.setSelection(NodeSelection.create(tr.doc, found.pos));
        dispatch(tr);
      }
      return true;
    };
  const apply = async (mode: GalleryLinkMode) => {
    const ticket = ++request.current;
    if (!props.can(command(mode))) return;
    const snapshot = findById(store.state.doc, id as string)?.node;
    if (!snapshot) return;
    const media = new Map<number, MediaInfo | null>();
    if (mode === "media" || mode === "attachment") {
      const ids = [
        ...new Set(
          images(snapshot)
            .map(({ node }) => node.attrs.media)
            .filter((value): value is number => typeof value === "number"),
        ),
      ];
      await Promise.all(
        ids.map(async (value) => {
          try {
            media.set(value, await store.media.get(value));
          } catch {
            media.set(value, null);
          }
        }),
      );
    }
    if (ticket !== request.current) return;
    const update = command(mode, snapshot, media);
    if (props.can(update)) props.run(update);
  };
  const choices = [
    { mode: "attachment", label: __("GalleryLink.ToAttachment"), icon: "page" },
    { mode: "media", label: __("GalleryLink.ToMedia"), icon: "image" },
    { mode: "lightbox", label: __("ImageLink.Enlarge"), icon: "fullscreen" },
    { mode: "none", label: __("ColorControl.None"), icon: "link-off" },
  ] as const;
  return (
    <ToolbarMenu
      label={__("Common.Link")}
      icon="link"
      disabled={!choices.some(({ mode }) => props.can(command(mode)))}
      groups={[
        {
          items: choices.map(({ mode, label, icon }) => ({
            id: mode,
            label,
            icon,
            iconPosition: "leading",
            radio: true,
            checked: (props.target.node.attrs.linkTo || "none") === mode,
            info: mode === "lightbox" ? __("ImageLink.DescriptionHelp") : undefined,
            disabled: !props.can(command(mode)),
            onSelect: () => void apply(mode),
          })),
        },
      ]}
    />
  );
}
