import { __ } from "@netpress/editor-sdk";
import { useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { chooseFeaturedMedia, editableFeaturedBlock } from "../canvas/featured-media";
import type { MediaService } from "../media/service";
import { ToolbarMenu } from "./ToolbarParts";
import type { SegmentProps } from "./segments";

export function PostFeaturedImageControls({ store, target, announce }: SegmentProps) {
  const { view, featuredMediaId, setFeaturedMediaId } = store.canvas;
  const id = String(target.node.attrs.id);
  if (!setFeaturedMediaId || !editableFeaturedBlock(view, id)) return null;
  const canEdit = () => !!editableFeaturedBlock(view, id);
  return <FeaturedMediaTools media={store.media} featuredMediaId={featuredMediaId} setFeaturedMediaId={setFeaturedMediaId}
    canEdit={canEdit} announce={announce} focus={() => view.focus()} remove={() => {
      if (!canEdit() || blockTarget(view.state)?.node.attrs.id !== id) return;
      setBlockAttrs({ isLink: false, linkTarget: "_self", rel: "", size: "large" })(view.state, view.dispatch, view);
      setFeaturedMediaId(null);
    }} />;
}

export function FeaturedMediaTools({ media, featuredMediaId, setFeaturedMediaId, canEdit, announce, remove, focus, standalone, directEmpty }: {
  readonly media: MediaService;
  readonly featuredMediaId?: (() => number | null) | undefined;
  readonly setFeaturedMediaId: (id: number | null) => void;
  readonly canEdit: () => boolean;
  readonly announce: (message: string) => void;
  readonly remove: () => void;
  readonly focus: () => void;
  readonly standalone?: boolean;
  readonly directEmpty?: boolean;
}) {
  const fileInput = useRef<HTMLInputElement>(null);
  const busy = useRef(false);
  const [pending, setPending] = useState(false);

  const hasImage = !!featuredMediaId?.();
  const label = hasImage ? __("ImageReplace.Replace") : __("Content.SetFeaturedImage");
  const choose = async (file?: File) => {
    if (busy.current) return;
    busy.current = true;
    setPending(true);
    try {
      await chooseFeaturedMedia({ media, featuredMediaId, setFeaturedMediaId }, canEdit, file);
    } catch (error) {
      announce(error instanceof Error ? error.message : __("ImageReplace.Failed"));
    } finally {
      busy.current = false;
      setPending(false);
    }
  };
  const items = [
    ...(media.canPick ? [{ id: "library", label: __("ImageReplace.OpenLibrary"), onSelect: () => void choose() }] : []),
    ...(media.canUpload ? [{ id: "upload", label: __("ImageReplace.Upload"), onSelect: () => fileInput.current?.click() }] : []),
    ...(hasImage ? [{ id: "remove", label: __("ImageReplace.Reset"), onSelect: remove }] : []),
  ];
  if (!items.length) return null;
  return <>
    {directEmpty && !hasImage
      ? <Button class="npe-template-context__add-featured" variant="primary" icon="upload" label={label}
        disabled={pending} accessibleWhenDisabled onClick={() => media.canPick ? void choose() : fileInput.current?.click()} />
      : <ToolbarMenu label={label} text={label} disabled={pending} groups={[{ items }]} onClose={focus} tabIndex={standalone ? 0 : undefined} />}
    <input ref={fileInput} type="file" accept="image/*" hidden onChange={event => {
      const file = event.currentTarget.files?.[0];
      event.currentTarget.value = "";
      if (file) void choose(file);
    }} />
  </>;
}
