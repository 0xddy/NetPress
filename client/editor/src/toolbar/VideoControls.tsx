/** 视频工具栏：说明文字与 WP 媒体替换弹层，海报由检查器编辑。 */
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { bindingsOf } from "../bindings/service";
import { uploadInto } from "../canvas/files";
import { safeAddress } from "../canvas/figure-html";
import { findById } from "../serialize/ids";
import { Sep } from "./parts";
import type { SegmentProps } from "./segments";
import { ToolbarButton } from "./ToolbarParts";
import { VideoTracks } from "./VideoTracks";
import "./VideoControls.css";

export function VideoControls(props: SegmentProps) {
  const { store, target } = props;
  const { view } = store.canvas;
  const media = store.media;
  const host = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const urlInput = useRef<HTMLInputElement>(null);
  const mounted = useRef(true);
  const [open, setOpen] = useState(false);
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState("");
  const [bad, setBad] = useState(false);
  const [captionShown, setCaptionShown] = useState(false);
  const [busy, setBusy] = useState(false);
  useLayoutEffect(() => {
    if (editing) urlInput.current?.focus();
  }, [editing]);
  useLayoutEffect(
    () => () => {
      mounted.current = false;
    },
    [],
  );
  const id: unknown = target.node.attrs.id;
  // 异步选库及系统文件选择器返回后重新定位，不能修改后来选中的邻块。
  const locate = () => (typeof id === "string" ? findById(view.state.doc, id) : null);
  const url = typeof target.node.attrs.src === "string" ? target.node.attrs.src : "";
  const binding = bindingsOf(target.node);
  const editable = !binding.src && !binding.media;
  const resettable = editable && !binding.poster && !binding.caption;
  const hasCaption = target.node.content.size > 0 || captionShown;
  const close = (restoreFocus = true) => {
    setOpen(false);
    setEditing(false);
    setBad(false);
    if (restoreFocus) host.current?.querySelector<HTMLButtonElement>("button")?.focus();
  };
  const update =
    (values: Record<string, unknown>, clearCaption = false): Command =>
    (state, dispatch) => {
      const found = typeof id === "string" ? findById(state.doc, id) : null;
      if (!mounted.current || !found || found.node.type !== target.node.type) return false;
      const liveBindings = bindingsOf(found.node);
      if (
        Object.keys(values).some((name) => liveBindings[name]) ||
        (clearCaption && liveBindings.caption)
      )
        return false;
      if (dispatch) {
        const tr = closeHistory(state.tr).setNodeMarkup(found.pos, undefined, {
          ...found.node.attrs,
          ...values,
        });
        if (clearCaption) tr.delete(found.pos + 1, found.pos + found.node.nodeSize - 1);
        if (state.selection instanceof NodeSelection && state.selection.from === found.pos)
          tr.setSelection(NodeSelection.create(tr.doc, found.pos));
        dispatch(tr);
      }
      return true;
    };
  const replace = async () => {
    if (!editable || !media.canPick || busy) return;
    setBusy(true);
    close(false);
    try {
      const chosen = await media.pick({ mime: "video/" });
      const info = chosen?.[0];
      if (info && mounted.current)
        props.run(
          update({ media: info.id, src: info.url }),
          sprintf(__("Segments.ChangedTo"), info.title || info.fileName),
        );
    } catch (error) {
      if (mounted.current)
        props.announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
    } finally {
      if (mounted.current) {
        setBusy(false);
        if (locate()) view.focus();
      }
    }
  };
  const toggleCaption = () => {
    const found = locate();
    if (!found || !found.node.inlineContent || binding.caption) return;
    if (hasCaption) {
      props.run((state, dispatch) => {
        const current = typeof id === "string" ? findById(state.doc, id) : null;
        if (!current) return false;
        if (dispatch) {
          const tr = closeHistory(state.tr).delete(
            current.pos + 1,
            current.pos + current.node.nodeSize - 1,
          );
          tr.setSelection(NodeSelection.create(tr.doc, current.pos));
          dispatch(tr);
        }
        return true;
      });
      setCaptionShown(false);
    } else {
      setCaptionShown(true);
      view.dispatch(
        view.state.tr.setSelection(TextSelection.create(view.state.doc, found.pos + 1)),
      );
      view.focus();
    }
  };
  const applyURL = () => {
    if (!safeAddress(draft)) {
      setBad(true);
      return;
    }
    props.run(update({ src: draft, media: null }));
    close(false);
    view.focus();
  };

  return (
    <>
      <Sep />
      <ToolbarButton
        label={hasCaption ? __("VideoControls.RemoveCaption") : __("VideoControls.AddCaption")}
        pressed={hasCaption}
        disabled={!target.node.inlineContent || !!binding.caption}
        onClick={toggleCaption}
      >
        <svg
          class="npe-wp-icon"
          width="24"
          height="24"
          viewBox="0 0 24 24"
          fill="currentColor"
          aria-hidden="true"
          focusable="false"
        >
          <path d="M5 4h14a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2Zm0 1.5a.5.5 0 0 0-.5.5v12a.5.5 0 0 0 .5.5h14a.5.5 0 0 0 .5-.5V6a.5.5 0 0 0-.5-.5H5ZM6 14h3v2H6Zm4.5 0h3v2h-3Zm4.5 0h3v2h-3Z" />
        </svg>
      </ToolbarButton>
      <VideoTracks {...props} />
      <div ref={host} class="npe-wbt__menu">
        <ToolbarButton
          label={__("VideoControls.Replace")}
          aria-haspopup="dialog"
          aria-expanded={open}
          disabled={busy}
          onClick={() => (open ? close() : setOpen(true))}
        >
          {__("VideoControls.Replace")}
          <WpIcon name="chevron-down" />
        </ToolbarButton>
        {open && (
          <Popover
            anchor={host.current?.querySelector("button") ?? null}
            onClose={() => close()}
            label={__("VideoControls.Replace")}
            role="dialog"
            width={332}
            class="npe-video-replace"
            trapFocus
          >
            <div class="npe-video-replace__actions">
              {media.canPick && (
                <Button disabled={!editable} onClick={() => void replace()}>
                  {__("InserterLibrary.OpenMediaLibrary")}
                  <WpIcon name="image" />
                </Button>
              )}
              {media.canUpload && (
                <Button
                  disabled={!editable}
                  onClick={() => {
                    close(false);
                    input.current?.click();
                  }}
                >
                  {__("Gallery.Upload")}
                  <WpIcon name="upload" />
                </Button>
              )}
              <Button
                disabled={!resettable || (!url && !target.node.attrs.media)}
                onClick={() => {
                  props.run(update({ media: null, src: "", poster: "" }, true));
                  setCaptionShown(false);
                  close(false);
                  view.focus();
                }}
              >
                {__("ColorRow.Reset")}
              </Button>
            </div>
            {url && (
              <div class="npe-video-replace__current">
                <p>{__("VideoControls.CurrentMediaURL")}</p>
                {editing ? (
                  <form
                    onSubmit={(event) => {
                      event.preventDefault();
                      applyURL();
                    }}
                  >
                    <input
                      ref={urlInput}
                      type="text"
                      aria-label={__("VideoControls.EditMediaURL")}
                      value={draft}
                      aria-invalid={bad || undefined}
                      onInput={(event) => {
                        setDraft(event.currentTarget.value);
                        setBad(false);
                      }}
                    />
                    <Button
                      icon="keyboard-return"
                      label={__("Linktoolbar.Apply")}
                      disabled={!draft.trim()}
                      onClick={applyURL}
                    />
                    {bad && <p role="alert">{__("LinkPopover.InvalidURL")}</p>}
                  </form>
                ) : (
                  <div class="npe-video-replace__url">
                    <WpIcon name="globe" />
                    {safeAddress(url) ? (
                      <a href={url} target="_blank" rel="noopener noreferrer">
                        {url}
                        <span aria-hidden="true"> ↗</span>
                      </a>
                    ) : (
                      <span>{url}</span>
                    )}
                    <Button
                      icon="edit"
                      label={__("VideoControls.EditMediaURL")}
                      disabled={!editable}
                      onClick={() => {
                        setDraft(url);
                        setEditing(true);
                      }}
                    />
                    <Button
                      icon="copy"
                      label={__("VideoControls.CopyMediaURL")}
                      disabled={!navigator.clipboard?.writeText}
                      onClick={() =>
                        void navigator.clipboard
                          .writeText(url)
                          .then(() => props.announce(__("VideoControls.MediaURLCopied")))
                          .catch((error: unknown) =>
                            props.announce(
                              error instanceof Error
                                ? error.message
                                : __("VideoControls.CopyMediaURL"),
                            ),
                          )
                      }
                    />
                  </div>
                )}
              </div>
            )}
          </Popover>
        )}
      </div>
      <input
        ref={input}
        type="file"
        accept="video/*"
        hidden
        onChange={(event) => {
          const file = event.currentTarget.files?.[0];
          event.currentTarget.value = "";
          const found = locate();
          if (
            file &&
            found &&
            editable &&
            media.canUpload &&
            !bindingsOf(found.node).src &&
            !bindingsOf(found.node).media
          )
            uploadInto(view, found.pos, file, { media, announce: props.announce });
          view.focus();
        }}
      />
    </>
  );
}
