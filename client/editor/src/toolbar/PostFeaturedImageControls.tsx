import { __ } from "@netpress/editor-sdk";
import { useRef, useState } from "preact/hooks";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { chooseFeaturedMedia, editableFeaturedBlock } from "../canvas/featured-media";
import { ToolbarMenu } from "./ToolbarParts";
import type { SegmentProps } from "./segments";

export function PostFeaturedImageControls({ store, target, announce }: SegmentProps) {
  const { view, featuredMediaId, setFeaturedMediaId } = store.canvas;
  const fileInput = useRef<HTMLInputElement>(null);
  const busy = useRef(false);
  const [pending, setPending] = useState(false);
  const id = String(target.node.attrs.id);
  if (!setFeaturedMediaId || !editableFeaturedBlock(view, id)) return null;

  const hasImage = !!featuredMediaId?.();
  const label = hasImage ? __("ImageReplace.Replace") : __("Content.SetFeaturedImage");
  const choose = async (file?: File) => {
    if (busy.current) return;
    busy.current = true;
    setPending(true);
    try {
      await chooseFeaturedMedia(view, id, { media: store.media, featuredMediaId, setFeaturedMediaId }, file);
    } catch (error) {
      announce(error instanceof Error ? error.message : __("ImageReplace.Failed"));
    } finally {
      busy.current = false;
      setPending(false);
    }
  };
  const remove = () => {
    if (!editableFeaturedBlock(view, id) || blockTarget(view.state)?.node.attrs.id !== id) return;
    setBlockAttrs({ isLink: false, linkTarget: "_self", rel: "", size: "large" })(view.state, view.dispatch, view);
    setFeaturedMediaId(null);
  };
  const items = [
    ...(store.media.canPick ? [{ id: "library", label: __("ImageReplace.OpenLibrary"), onSelect: () => void choose() }] : []),
    ...(store.media.canUpload ? [{ id: "upload", label: __("ImageReplace.Upload"), onSelect: () => fileInput.current?.click() }] : []),
    ...(hasImage ? [{ id: "remove", label: __("ImageReplace.Reset"), onSelect: remove }] : []),
  ];
  if (!items.length) return null;
  return <>
    <ToolbarMenu label={label} text={label} disabled={pending} groups={[{ items }]} onClose={() => view.focus()} />
    <input key={id} ref={fileInput} type="file" accept="image/*" hidden onChange={event => {
      const file = event.currentTarget.files?.[0];
      event.currentTarget.value = "";
      if (file) void choose(file);
    }} />
  </>;
}
