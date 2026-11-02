/** 视频文字音轨：保留完整历史数组，只合并作者明确修改的字段。 */
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { SelectControl, TextControl, ToggleControl } from "../app/sidebar/controls/controls";
import { bindingsOf } from "../bindings/service";
import {
  VIDEO_TRACK_KINDS,
  readVideoTrack,
  type VideoTrack,
  type VideoTrackKind,
} from "../canvas/video-tracks";
import type { MediaInfo } from "../media/service";
import { findById } from "../serialize/ids";
import type { SegmentProps } from "./segments";
import { ToolbarButton } from "./ToolbarParts";

interface TrackDraft {
  readonly original: VideoTrack;
  label: string;
  srcLang: string;
  kind: VideoTrackKind;
  default: boolean;
}

function fileName(src: string): string {
  const name = src.split(/[?#]/)[0]?.split("/").at(-1) || src;
  try {
    return decodeURIComponent(name);
  } catch {
    return name;
  }
}

/** 优先使用原记录身份；重建过数组时只在附件 ID / 地址唯一时找回，歧义不得误删另一行。 */
function trackIndex(tracks: readonly unknown[], original: VideoTrack): number {
  const direct = tracks.indexOf(original);
  if (direct >= 0) return direct;
  const matches = tracks
    .map((value, index) => ({ track: readVideoTrack(value), index }))
    .filter(
      ({ track }) =>
        track &&
        (original.id !== undefined ? track.id === original.id : track.src === original.src),
    );
  return matches.length === 1 ? matches[0]!.index : -1;
}

export function VideoTracks(props: SegmentProps) {
  const kindLabels: Record<VideoTrackKind, string> = {
    subtitles: __("VideoTracks.Subtitles"),
    captions: __("VideoTracks.Captions"),
    descriptions: __("VideoTracks.Descriptions"),
    chapters: __("VideoTracks.Chapters"),
    metadata: __("VideoTracks.Metadata"),
  };
  const { store, target } = props;
  const { view } = store.canvas;
  const host = useRef<HTMLDivElement>(null);
  const body = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const mounted = useRef(true);
  const generation = useRef(0);
  const [open, setOpen] = useState(false);
  const [draft, setDraft] = useState<TrackDraft | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const id: unknown = target.node.attrs.id;
  const editable = !bindingsOf(target.node).tracks && Array.isArray(target.node.attrs.tracks);
  const tracks: readonly unknown[] = Array.isArray(target.node.attrs.tracks)
    ? target.node.attrs.tracks
    : [];
  const locate = () => (typeof id === "string" ? findById(view.state.doc, id) : null);
  useLayoutEffect(
    () => () => {
      mounted.current = false;
      generation.current++;
    },
    [],
  );
  useLayoutEffect(() => {
    if (open) {
      const first = body.current?.querySelector<HTMLElement>(
        draft ? "input[type=text]:not(:disabled)" : "button:not(:disabled)",
      );
      (first ?? body.current)?.focus();
    }
  }, [open, !!draft]);
  const close = () => {
    generation.current++;
    setOpen(false);
    setDraft(null);
    setError("");
    setBusy(false);
    host.current?.querySelector<HTMLButtonElement>("button")?.focus();
  };
  const edit = (track: VideoTrack) => {
    setError("");
    setDraft({
      original: track,
      label: track.label ?? "",
      srcLang: track.srcLang ?? "",
      kind: track.kind ?? "subtitles",
      default: track.default ?? false,
    });
  };
  const back = () => {
    setDraft(null);
    setError("");
  };
  const fail = () => {
    setError(__("VideoTracks.Changed"));
    props.announce(__("VideoTracks.Changed"));
  };
  // 每次提交都从当前节点读数组；不从打开面板时的快照覆盖其他音轨或未知字段。
  const change = (mutate: (current: readonly unknown[]) => readonly unknown[] | null): boolean => {
    const found = locate();
    if (
      !mounted.current ||
      !found ||
      found.node.type !== target.node.type ||
      bindingsOf(found.node).tracks ||
      !Array.isArray(found.node.attrs.tracks)
    )
      return false;
    const next = mutate(found.node.attrs.tracks as unknown[]);
    if (!next) return false;
    props.run((state, dispatch) => {
      const live = typeof id === "string" ? findById(state.doc, id) : null;
      if (!live || live.node !== found.node || bindingsOf(live.node).tracks) return false;
      if (dispatch) {
        const tr = closeHistory(state.tr).setNodeMarkup(live.pos, undefined, {
          ...live.node.attrs,
          tracks: next,
        });
        if (state.selection instanceof NodeSelection && state.selection.from === live.pos)
          tr.setSelection(NodeSelection.create(tr.doc, live.pos));
        dispatch(tr);
      }
      return true;
    });
    return true;
  };
  const apply = () => {
    if (!draft) return;
    const ok = change((current) => {
      const index = trackIndex(current, draft.original);
      if (index < 0) return null;
      const live = readVideoTrack(current[index]);
      if (!live) return null;
      const patch: Record<string, unknown> = {};
      if (draft.label !== (draft.original.label ?? "")) patch.label = draft.label;
      if (draft.srcLang !== (draft.original.srcLang ?? "")) patch.srcLang = draft.srcLang;
      if (draft.kind !== (draft.original.kind ?? "subtitles")) patch.kind = draft.kind;
      if (draft.default !== (draft.original.default ?? false)) patch.default = draft.default;
      return current.map((value, at) => {
        if (at === index) return { ...live, ...patch };
        // 选择默认轨道的显式操作可以清除历史记录的 default，其他扩展字段一律保留。
        if (
          patch.default === true &&
          value &&
          typeof value === "object" &&
          !Array.isArray(value) &&
          (value as Record<string, unknown>).default === true
        )
          return { ...value, default: false };
        return value;
      });
    });
    if (ok) back();
    else fail();
  };
  const remove = () => {
    if (!draft) return;
    if (
      change((current) => {
        const index = trackIndex(current, draft.original);
        return index < 0 ? null : current.filter((_, at) => at !== index);
      })
    )
      back();
    else fail();
  };
  const add = (info: MediaInfo) => {
    if (info.mimeType !== "text/vtt" || !readVideoTrack({ src: info.url, id: info.id })) {
      setError(__("VideoTracks.WebVTTOnly"));
      return;
    }
    const track: VideoTrack = {
      id: info.id,
      src: info.url,
      label: info.title || info.fileName,
      kind: "subtitles",
      default: false,
    };
    if (change((current) => [...current, track])) edit(track);
    else fail();
  };
  const acquire = async (file?: File) => {
    const media = store.media;
    if (!open || busy || !editable || (file ? !media.canUpload : !media.canPick)) return;
    if (file && file.type !== "text/vtt" && !/\.vtt$/i.test(file.name)) {
      setError(__("VideoTracks.WebVTTOnly"));
      return;
    }
    const token = ++generation.current;
    setBusy(true);
    setError("");
    try {
      const info = file ? await media.upload(file) : (await media.pick({ mime: "text/vtt" }))?.[0];
      if (!mounted.current || token !== generation.current) return;
      if (info) add(info);
    } catch (caught) {
      if (mounted.current && token === generation.current)
        setError(caught instanceof Error ? caught.message : __("Files.UploadFailed"));
    } finally {
      if (mounted.current && token === generation.current) setBusy(false);
    }
  };

  return (
    <div ref={host} class="npe-wbt__menu">
      <ToolbarButton
        label={__("VideoTracks.Title")}
        aria-label={__("VideoTracks.Title")}
        aria-haspopup="dialog"
        aria-expanded={open}
        onClick={() => (open ? close() : setOpen(true))}
      >
        {__("VideoTracks.Title")}
      </ToolbarButton>
      {open && (
        <Popover
          anchor={host.current?.querySelector("button") ?? null}
          label={draft ? __("VideoTracks.EditTrack") : __("VideoTracks.Title")}
          role="dialog"
          onClose={close}
          width={360}
          class="npe-video-tracks"
          trapFocus
          focusOnMount={false}
        >
          <div
            ref={body}
            class="npe-video-tracks__body"
            tabIndex={-1}
            onKeyDown={(event) => {
              if (event.key === "Escape" && draft) {
                event.preventDefault();
                event.stopPropagation();
                back();
              }
            }}
          >
            {draft ? (
              <>
                <h2>{__("VideoTracks.EditTrack")}</h2>
                <p>{sprintf(__("VideoTracks.File"), fileName(draft.original.src))}</p>
                <fieldset disabled={!editable || busy} class="npe-video-tracks__fields">
                  <div class="npe-video-tracks__columns">
                    <TextControl
                      label={__("VideoTracks.Label")}
                      help={__("VideoTracks.LabelHelp")}
                      value={draft.label}
                      onChange={(label) => setDraft({ ...draft, label })}
                    />
                    <TextControl
                      label={__("VideoTracks.SourceLanguage")}
                      help={__("VideoTracks.LanguageHelp")}
                      value={draft.srcLang}
                      onChange={(srcLang) => setDraft({ ...draft, srcLang })}
                    />
                  </div>
                  <SelectControl
                    class="npe-video-tracks__kind"
                    label={__("VideoTracks.Kind")}
                    value={draft.kind}
                    options={VIDEO_TRACK_KINDS.map((kind) => ({
                      value: kind,
                      label: kindLabels[kind],
                    }))}
                    onChange={(kind) => setDraft({ ...draft, kind: kind as VideoTrackKind })}
                  />
                  <ToggleControl
                    label={__("VideoTracks.SetDefault")}
                    checked={draft.default}
                    onChange={(value) => setDraft({ ...draft, default: value })}
                  />
                  <div class="npe-video-tracks__footer">
                    <Button variant="link" destructive onClick={remove}>
                      {__("VideoTracks.RemoveTrack")}
                    </Button>
                    <Button variant="primary" onClick={apply}>
                      {__("Linktoolbar.Apply")}
                    </Button>
                  </div>
                </fieldset>
              </>
            ) : (
              <>
                <h2>{__("VideoTracks.Title")}</h2>
                {tracks.length ? (
                  <ul class="npe-video-tracks__list">
                    {tracks.map((value, index) => {
                      const track = readVideoTrack(value);
                      const name = track
                        ? track.label || fileName(track.src)
                        : __("VideoTracks.LegacyTrack");
                      return (
                        <li key={index}>
                          <div>
                            <span>{name}</span>
                            {track?.default && <small>{__("Common.Default")}</small>}
                          </div>
                          {track && (
                            <Button
                              icon="edit"
                              label={sprintf(__("VideoTracks.EditNamed"), name)}
                              disabled={!editable || busy}
                              onClick={() => edit(track)}
                            />
                          )}
                        </li>
                      );
                    })}
                  </ul>
                ) : (
                  <p>{__("VideoTracks.EmptyHelp")}</p>
                )}
                {!editable && <p>{__("VideoTracks.ReadOnly")}</p>}
                <h2>{__("VideoTracks.AddTrack")}</h2>
                <div class="npe-video-replace__actions">
                  {store.media.canPick && (
                    <Button disabled={!editable || busy} onClick={() => void acquire()}>
                      {__("InserterLibrary.OpenMediaLibrary")}
                      <WpIcon name="image" />
                    </Button>
                  )}
                  {store.media.canUpload && (
                    <Button disabled={!editable || busy} onClick={() => input.current?.click()}>
                      {__("Gallery.Upload")}
                      <WpIcon name="upload" />
                    </Button>
                  )}
                </div>
              </>
            )}
            {busy && <p role="status">{__("Chrome.Uploading")}</p>}
            {error && <p role="alert">{error}</p>}
          </div>
        </Popover>
      )}
      <input
        ref={input}
        type="file"
        accept="text/vtt,.vtt"
        hidden
        onChange={(event) => {
          const file = event.currentTarget.files?.[0];
          event.currentTarget.value = "";
          if (file) void acquire(file);
        }}
      />
    </div>
  );
}
