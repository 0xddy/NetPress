import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { blockTarget } from "../canvas/blocks";
import { canInsertChildren } from "../canvas/locks";
import { addGalleryImages } from "../canvas/views/gallery";
import { ListView } from "../list-view/ListView";
import type { EditorStore } from "../ui/store";
import { attachedGallery } from "./gallery-settings";

/** 图库局部列表共享文档树的选择、移动和删除，追加图片仍走媒体库。 */
export function GalleryImagesPanel({ store, id, announce }: {
  readonly store: EditorStore;
  readonly id: string;
  readonly announce: (text: string) => void;
}) {
  const [pending, setPending] = useState(false);
  const { view } = store.canvas;
  const target = blockTarget(view.state);
  const canAdd = store.media.canPick && view.editable && target?.node.attrs.id === id &&
    !attachedGallery(target.node) && canInsertChildren(view.state, target.pos);
  const add = async () => {
    if (!canAdd || pending) return;
    setPending(true);
    try {
      const images = await store.media.pick({ mime: "image/", multiple: true });
      if (!images?.length || view.isDestroyed || !view.editable || blockTarget(view.state)?.node.attrs.id !== id) return;
      const append = addGalleryImages(id, images, store.palette.imageLightboxEnabled === true);
      if (append(view.state, (transaction) => view.dispatch(closeHistory(transaction))))
        announce(sprintf(__("Gallery.AddedImages"), images.length));
    } catch (error) {
      announce(error instanceof Error ? error.message : __("MediaControl.CouldNotOpenThePicker"));
    } finally {
      setPending(false);
    }
  };
  return (
    <>
      <ListView store={store} rootId={id} announce={announce} />
      {canAdd && (
        <div class="npe-lv__appender">
          <button type="button" class="npe-lv__append" aria-label={__("ImageReplace.AddImage")} disabled={pending}
            onClick={() => void add()}>
            <WpIcon name="plus" size={24} />
          </button>
        </div>
      )}
    </>
  );
}
