import { CaptionButton } from "./CaptionButton";
/** 音频工具栏：说明文字与 WP 媒体替换弹层，海报由检查器编辑。 */
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { bindingsOf } from "../bindings/service";
import { uploadInto } from "../canvas/files";
import { safeAddress } from "../canvas/figure-html";
import { findById } from "../serialize/ids";
import { Sep } from "./parts";
import type { SegmentProps } from "./segments";
import { ToolbarButton } from "./ToolbarParts";
import { audioUpdate, applyAudioURL } from "../canvas/views/audio";
import { blockTarget } from "../canvas/blocks";
import "../canvas/views/audio.css";

export function AudioControls(props: SegmentProps) {
  const { store, target } = props;
  const { view } = store.canvas;
  const media = store.media;
  const host = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const uploadOriginal = useRef<Node | null>(null);
  const urlInput = useRef<HTMLInputElement>(null);
  const mounted = useRef(true);
  const [open, setOpen] = useState(false);
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState("");
  const [bad, setBad] = useState(false);
  const [captionShown, setCaptionShown] = useState(false);
  const [busy, setBusy] = useState(false);
  useLayoutEffect(() => {
    const found =
      typeof target.node.attrs.id === "string"
        ? findById(view.state.doc, target.node.attrs.id)
        : null;
    const dom = found ? view.nodeDOM(found.pos) : null;
    if (!(dom instanceof HTMLElement)) return;
    dom.classList.toggle("npe-audio-caption-open", captionShown);
    return () => dom.classList.remove("npe-audio-caption-open");
  }, [captionShown, target.node.attrs.id, view]);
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
  const editable = view.editable && !binding.src && !binding.media;
  const resettable = editable && !binding.caption;
  const hasCaption = target.node.content.size > 0 || captionShown;
  const close = (restoreFocus = true) => {
    setOpen(false);
    setEditing(false);
    setBad(false);
    if (restoreFocus) host.current?.querySelector<HTMLButtonElement>("button")?.focus();
  };
  const update = (values: Record<string, unknown>, clearCaption = false) =>
    audioUpdate(id, values, clearCaption ? "" : undefined);
  const replace = async () => {
    if (!editable || !media.canPick || busy) return;
    setBusy(true);
    close(false);
    try {
      const chosen = await media.pick({ mime: "audio/" });
      const info = chosen?.[0];
      const current = locate()?.node;
      if (
        info &&
        current &&
        info.mimeType.startsWith("audio/") &&
        safeAddress(info.url) &&
        mounted.current &&
        current?.attrs.src === target.node.attrs.src &&
        current?.attrs.media === target.node.attrs.media
      )
        props.run(
          audioUpdate(
            id,
            { media: info.id, src: info.url },
            bindingsOf(current).caption ? undefined : (info.caption ?? ""),
          ),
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
    if (
      !view.editable ||
      !found ||
      !found.node.inlineContent ||
      bindingsOf(found.node).caption ||
      blockTarget(view.state)?.node.attrs.id !== id
    )
      return;
    if (hasCaption) {
      props.run((state, dispatch) => {
        const current = typeof id === "string" ? findById(state.doc, id) : null;
        if (
          !view.editable ||
          !current ||
          bindingsOf(current.node).caption ||
          blockTarget(state)?.node.attrs.id !== id
        )
          return false;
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
    if (!editable || busy) return;
    setBusy(true);
    void applyAudioURL(view, target.node, draft, media, () => mounted.current)
      .catch((error: unknown) =>
        props.announce(
          error instanceof Error ? error.message : __("Service.CouldNotResolveThisURL"),
        ),
      )
      .finally(() => {
        if (mounted.current) setBusy(false);
      });
    close(false);
  };

  return (
    <>
      <Sep />
      {!props.contentOnly && <CaptionButton
        visible={hasCaption}
        disabled={!view.editable || !target.node.inlineContent || !!binding.caption}
        onClick={toggleCaption}
      />}
      <div ref={host} class="npe-wbt__menu">
        <ToolbarButton
          label={__("AudioControls.Replace")}
          aria-haspopup="dialog"
          aria-expanded={open}
          disabled={busy}
          onClick={() => (open ? close() : setOpen(true))}
        >
          {__("AudioControls.Replace")}
          <WpIcon name="chevron-down" />
        </ToolbarButton>
        {open && (
          <Popover
            anchor={host.current?.querySelector("button") ?? null}
            onClose={() => close()}
            label={__("AudioControls.Replace")}
            role="dialog"
            width={332}
            class="npe-audio-replace"
            trapFocus
          >
            <div class="npe-audio-replace__actions">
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
                    uploadOriginal.current = locate()?.node ?? null;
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
                  props.run(update({ media: null, src: "" }, true));
                  setCaptionShown(false);
                  close(false);
                  view.focus();
                }}
              >
                {__("ColorRow.Reset")}
              </Button>
            </div>
            {
              <div class="npe-audio-replace__current">
                <p>{__("AudioControls.CurrentMediaURL")}</p>
                {editing || !url ? (
                  <form
                    onSubmit={(event) => {
                      event.preventDefault();
                      applyURL();
                    }}
                  >
                    <input
                      ref={urlInput}
                      type="text"
                      disabled={!editable || busy}
                      aria-label={__("AudioControls.EditMediaURL")}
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
                      disabled={!editable || !draft.trim() || busy}
                      onClick={applyURL}
                    />
                    {bad && <p role="alert">{__("LinkPopover.InvalidURL")}</p>}
                  </form>
                ) : (
                  <div class="npe-audio-replace__url">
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
                      label={__("AudioControls.EditMediaURL")}
                      disabled={!editable}
                      onClick={() => {
                        setDraft(url);
                        setEditing(true);
                      }}
                    />
                    <Button
                      icon="copy"
                      label={__("AudioControls.CopyMediaURL")}
                      disabled={!navigator.clipboard?.writeText}
                      onClick={() =>
                        void navigator.clipboard
                          .writeText(url)
                          .then(() => props.announce(__("AudioControls.MediaURLCopied")))
                          .catch((error: unknown) =>
                            props.announce(
                              error instanceof Error
                                ? error.message
                                : __("AudioControls.CopyMediaURL"),
                            ),
                          )
                      }
                    />
                  </div>
                )}
              </div>
            }
          </Popover>
        )}
      </div>
      <input
        ref={input}
        type="file"
        accept="audio/*"
        hidden
        onChange={(event) => {
          const file = event.currentTarget.files?.[0];
          event.currentTarget.value = "";
          const found = locate();
          if (
            file &&
            file.type.startsWith("audio/") &&
            view.editable &&
            blockTarget(view.state)?.node.attrs.id === id &&
            found &&
            uploadOriginal.current?.attrs.src === found.node.attrs.src &&
            uploadOriginal.current?.attrs.media === found.node.attrs.media &&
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
