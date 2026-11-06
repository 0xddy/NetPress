/** 父列表添加、替换与说明；子曲目只替换真实音频附件。 */
import { __ } from "@netpress/editor-sdk";
import { TextSelection } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { PLAYLIST_CAPTION } from "../schema/canvas";
import { nodeName } from "../schema/schema";
import { findById } from "../serialize/ids";
import { playlistMedia } from "../media/playlist";
import { PLAYLIST_MEDIA_EVENT, type PlaylistMediaRequest } from "../canvas/views/playlist";
import { ToolbarMenu } from "./ToolbarParts";
import { CaptionButton } from "./CaptionButton";
import type { SegmentProps } from "./segments";

export function PlaylistTools({ store, target, announce }: SegmentProps) {
  const view = store.canvas.view;
  const parent = target.node.type.name === nodeName("core/playlist");
  const id = String(target.node.attrs.id);
  const live = () => (!view.isDestroyed && view.editable ? findById(view.state.doc, id) : null);
  const request = (action: PlaylistMediaRequest["action"]) => {
    if (!live()) return;
    store.canvas.events.dispatchEvent(
      new CustomEvent<PlaylistMediaRequest>(PLAYLIST_MEDIA_EVENT, { detail: { id, action } }),
    );
  };
  const pickTrack = async () => {
    const original = live();
    if (!original) return;
    try {
      const chosen = await store.media.pick({ mime: "audio/", multiple: false });
      const current = live();
      if (
        chosen &&
        current &&
        current.node.attrs.src === original.node.attrs.src &&
        current.node.attrs.media === original.node.attrs.media
      )
        playlistMedia(id, chosen)(view.state, view.dispatch);
    } catch (error) {
      if (live()) announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
    }
  };
  return (
    <>
      <ToolbarMenu
        label={(parent ? __("Playlist.AddTrack") : __("MediaControl.Replace"))}
        icon={parent ? "plus" : "audio"}
        disabled={!live() || (!store.media.canPick && !store.media.canUpload)}
        groups={[
          {
            items: [
              ...(store.media.canPick
                ? [
                    {
                      id: "pick",
                      label: __("Mediapicker.MediaLibrary"),
                      onSelect: () => (parent ? request("pick") : void pickTrack()),
                    },
                  ]
                : []),
              ...(store.media.canUpload
                ? [{ id: "upload", label: __("Gallery.Upload"), onSelect: () => request("upload") }]
                : []),
              ...(parent && store.media.canPick
                ? [
                    {
                      id: "replace",
                      label: __("Playlist.ReplaceTracks"),
                      onSelect: () => request("replace"),
                    },
                  ]
                : []),
            ],
          },
        ]}
      />
      {parent && (
        <CaptionButton
          visible={!!target.node.lastChild?.textContent}
          disabled={!live()}
          onClick={() => {
            const found = live();
            const caption = found?.node.lastChild;
            if (!found || caption?.type.name !== PLAYLIST_CAPTION) return;
            const pos = found.pos + found.node.nodeSize - 1 - caption.nodeSize;
            const tr = view.state.tr;
            if (caption.content.size) tr.delete(pos + 1, pos + caption.nodeSize - 1);
            tr.setSelection(TextSelection.create(tr.doc, pos + 1));
            view.dispatch(closeHistory(tr));
            view.focus();
          }}
        />
      )}
    </>
  );
}
