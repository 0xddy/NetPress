import { __, apiFetch } from "@netpress/editor-sdk";
import { useEffect, useState } from "preact/hooks";
import { bindingsOf } from "../bindings/service";
import { syncEditedImage } from "../canvas/image-crop";
import { ImageEditorDialog } from "../media/ImageEditorDialog";
import {
  cropOperations,
  imageDetails,
  type CropAsset,
  type CropState,
  type ImageDetails,
} from "../media/image-editor";
import { imageSource } from "../schema/schema";
import type { SegmentProps } from "./segments";
import { ToolbarButton } from "./ToolbarParts";
import type { Command } from "prosemirror-state";

function sameImageUrl(left: string, right: string) {
  try {
    return new URL(left, document.baseURI).href === new URL(right, document.baseURI).href;
  } catch {
    return false;
  }
}

/** 只对可编辑的站内图片显示裁剪；打开后以当时的区块和附件为保存目标。 */
export function ImageCropControl({
  props,
  sync = syncEditedImage,
  label = __("ImageCrop.Crop"),
  source: sourceOverride,
  onSaved,
}: {
  readonly props: SegmentProps;
  readonly sync?: (id: string, source: CropAsset, saved: CropAsset) => Command;
  readonly label?: string;
  /** 共享实体（如站点 Logo）提供媒体，不伪造文章区块属性。 */
  readonly source?: { readonly id: number; readonly url?: string; readonly editable: boolean };
  readonly onSaved?: (saved: CropAsset) => void;
}) {
  const { node } = props.target;
  const context = props.store.context;
  const bindings = bindingsOf(node);
  const id = sourceOverride?.id ?? node.attrs.media;
  const eligible =
    sourceOverride?.editable !== false &&
    props.store.media.canUpload &&
    props.store.canvas.view.editable &&
    !bindings.src &&
    !bindings.media &&
    typeof id === "number" &&
    id > 0;
  const [asset, setAsset] = useState<CropAsset | null>(null);
  const [editing, setEditing] = useState<{ asset: CropAsset; blockId: string } | null>(null);
  useEffect(() => {
    setAsset(null);
    if (!eligible || !context) return;
    const controller = new AbortController();
    void apiFetch<CropAsset>(context, `${context.apiBase}/media/${id}?editContext=1`, {
      signal: controller.signal,
    })
      .then((item) => {
        if (
          !controller.signal.aborted &&
          item.canCreateEditedCopy &&
          item.width > 0 &&
          item.height > 0
        )
          setAsset(item);
      })
      .catch(() => {
        /* 编辑能力不可确认时保留正常的替换操作。 */
      });
    return () => controller.abort();
  }, [eligible, context, id]);
  if (!eligible || !context || asset?.id !== id || !asset) return null;
  const src = sourceOverride?.url ?? imageSource(node.attrs);
  if (
    src &&
    !sameImageUrl(src, asset.url) &&
    !Object.values(asset.variants ?? {}).some((v) => sameImageUrl(src, v.url))
  )
    return null;

  const save = async (state: CropState, details: ImageDetails) => {
    if (!editing || !props.store.canvas.view.editable || sourceOverride?.editable === false) return;
    const source = editing.asset;
    const operations = cropOperations(source, state);
    const previous = imageDetails(source);
    const changed = Object.fromEntries(
      Object.entries(details).filter(
        ([key, value]) => previous[key as keyof ImageDetails] !== value,
      ),
    );
    const base = `${context.apiBase}/media/${source.id}`;
    const saved = operations.length
      ? await apiFetch<CropAsset>(context, base + "/edit-copy", {
          method: "POST",
          body: { sourceUrl: source.url, operations, ...changed },
        })
      : await apiFetch<CropAsset>(context, base, { method: "PATCH", body: changed });
    const view = props.store.canvas.view;
    const applied =
      view.editable && sync(editing.blockId, source, saved)(view.state, view.dispatch);
    if (saved.id === source.id) setAsset({ ...source, ...saved, canCreateEditedCopy: true });
    onSaved?.(saved);
    setEditing(null);
    props.announce(applied ? __("ImageCrop.Saved") : __("ImageCrop.SavedToLibrary"));
  };
  return (
    <>
      <ToolbarButton
        label={label}
        icon="crop"
        aria-haspopup="dialog"
        onClick={(event) => {
          event.currentTarget.focus();
          setEditing({ asset, blockId: String(node.attrs.id) });
        }}
      />
      {editing && (
        <ImageEditorDialog asset={editing.asset} onClose={() => setEditing(null)} onSave={save} />
      )}
    </>
  );
}
