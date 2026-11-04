/** 图片替换弹层：以稳定区块 ID 处理异步操作，菜单与网址编辑沿用 WP 布局。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { bindingsOf } from "../bindings/service";
import { bindingControl } from "../bindings/control";
import { findById } from "../serialize/ids";
import { safeAddress } from "../canvas/figure-html";
import { replaceImage, type ImageReplacement } from "../canvas/image-replace";
import { imageSource } from "../schema/schema";
import type { SegmentProps } from "./segments";
import { ToolbarButton } from "./ToolbarParts";
import type { Command } from "prosemirror-state";
import "./ImageReplaceMenu.css";

export function ImageReplaceMenu({
  props,
  replacement,
  mime = "image/",
  mimePrefixes,
  label = __("ImageReplace.Replace"),
  showCurrentURL = true,
  showReset = true,
  embedVideo,
}: {
  readonly props: SegmentProps;
  readonly replacement?: (id: string, value: ImageReplacement) => Command;
  readonly mime?: string;
  /** 封面允许在图片和视频间替换；普通图片沿用单一 MIME。 */
  readonly mimePrefixes?: readonly string[];
  readonly label?: string;
  readonly showCurrentURL?: boolean;
  readonly showReset?: boolean;
  /** 仅封面传入真实的视频网址流程，普通图片不显示此入口。 */
  readonly embedVideo?: (() => void) | undefined;
}) {
  const { media, canvas } = props.store;
  const commandFor =
    replacement ??
    ((targetId: string, value: ImageReplacement) => replaceImage(targetId, value, canvas));
  const id: unknown = props.target.node.attrs.id;
  const control = bindingControl(
    canvas,
    props.target.node,
    () => findById(canvas.view.state.doc, String(id))?.pos,
    "src",
  );
  const source = bindingsOf(props.target.node).src
    ? (control?.read() ?? "")
    : imageSource(props.target.node.attrs);
  const mediaId: unknown = props.target.node.attrs.media;
  const binding = bindingsOf(props.target.node);
  const editable =
    typeof id === "string" &&
    (!binding.src || control?.editable()) &&
    !binding.media &&
    canvas.view.editable &&
    props.can(commandFor(id, { kind: "reset" }));
  const host = useRef<HTMLDivElement>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  const urlInput = useRef<HTMLInputElement>(null);
  const editButton = useRef<HTMLDivElement>(null);
  const currentId = useRef(id);
  currentId.current = id;
  const fileTarget = useRef<string | null>(null);
  const mounted = useRef(true);
  const [open, setOpen] = useState(false);
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState("");
  const [bad, setBad] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [resolved, setResolved] = useState("");
  const [loading, setLoading] = useState(false);
  const [lookupFailed, setLookupFailed] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const url = source || resolved;

  useLayoutEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  useLayoutEffect(() => {
    setOpen(false);
    setEditing(false);
    setBusy(false);
    setError("");
    setResolved("");
  }, [id]);
  useLayoutEffect(() => {
    if (editing) {
      urlInput.current?.focus();
      urlInput.current?.select();
    }
  }, [editing]);
  useLayoutEffect(() => {
    setResolved("");
    setLookupFailed(false);
    if (!open || source || typeof mediaId !== "number" || mediaId <= 0) return;
    let cancelled = false;
    setLoading(true);
    void media
      .get(mediaId)
      .then((info) => {
        if (cancelled) return;
        setResolved(info?.url ?? "");
        setLookupFailed(!info?.url);
      })
      .catch(() => {
        if (!cancelled) setLookupFailed(true);
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
      setLoading(false);
    };
  }, [open, source, mediaId, id, media, attempt]);

  const close = (focus = false) => {
    setOpen(false);
    setEditing(false);
    setBad(false);
    if (focus) host.current?.querySelector("button")?.focus();
  };
  const apply = (targetId: string, value: ImageReplacement) => {
    if (!canvas.view.editable) return false;
    const command = commandFor(targetId, value);
    if (!props.can(command)) return false;
    props.run(command);
    return true;
  };
  const choose = async (targetId: string, file?: File) => {
    if (
      busy ||
      !canvas.view.editable ||
      !props.can(commandFor(targetId, { kind: "reset" })) ||
      (file ? !media.canUpload : !media.canPick)
    )
      return;
    setBusy(true);
    setError("");
    close();
    const original = findById(canvas.view.state.doc, targetId)?.node;
    const signature = original ? JSON.stringify(bindingsOf(original)) : undefined;
    try {
      const allowed = mimePrefixes ?? [mime];
      const accepts = (type: string) => allowed.some((prefix) => type.startsWith(prefix));
      if (file?.type && !accepts(file.type))
        throw new Error(__(mimePrefixes ? "Cover.UnsupportedMedia" : "ImageReplace.Unavailable"));
      const item = file
        ? await media.upload(file)
        : (await media.pick(mimePrefixes ? { mimePrefixes } : { mime }))?.[0];
      if (item && !accepts(item.mimeType))
        throw new Error(__(mimePrefixes ? "Cover.UnsupportedMedia" : "ImageReplace.Unavailable"));
      // 选择器打开后可切换选区；命令仍只写打开时捕获的区块。
      const live = findById(canvas.view.state.doc, targetId)?.node;
      const applied =
        !item ||
        (!!live &&
          JSON.stringify(bindingsOf(live)) === signature &&
          apply(targetId, { kind: "media", item }));
      if (!applied && mounted.current && currentId.current === targetId) {
        setError(__("ImageReplace.Unavailable"));
        setOpen(true);
      }
    } catch (reason) {
      if (!mounted.current || currentId.current !== targetId) return;
      setError(reason instanceof Error ? reason.message : __("ImageReplace.Failed"));
      setOpen(true);
    } finally {
      if (mounted.current && currentId.current === targetId) {
        setBusy(false);
        host.current?.querySelector("button")?.focus();
      }
    }
  };
  const applyURL = () => {
    if (!editable || typeof id !== "string") return;
    const value = draft.trim();
    if (!safeAddress(value)) {
      setBad(true);
      urlInput.current?.focus();
      return;
    }
    if (!apply(id, { kind: "url", url: value })) {
      setError(__("ImageReplace.Unavailable"));
      return;
    }
    setResolved("");
    close();
    canvas.view.focus();
  };
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(url);
      props.announce(__("ImageReplace.Copied"));
    } catch (reason) {
      if (!mounted.current || currentId.current !== id) return;
      setError(reason instanceof Error ? reason.message : __("ImageReplace.CopyFailed"));
    }
  };

  if (binding.src && (!editable || control?.isOmitted())) return null;
  if (props.target.node.type.name === "core_image" && !source && !mediaId) return null;
  return (
    <>
      <div ref={host} class="npe-wbt__menu">
        <ToolbarButton
          label={label}
          aria-haspopup="dialog"
          aria-expanded={open}
          disabled={typeof id !== "string" || busy}
          onClick={() => {
            if (open) close();
            else {
              setError("");
              setOpen(true);
            }
          }}
        >
          {label}
        </ToolbarButton>
        {open && (
          <Popover
            anchor={host.current?.querySelector("button") ?? null}
            placement="bottom-start"
            offset={12}
            onClose={() => close()}
            label={label}
            role="dialog"
            width={332}
            class="npe-image-replace"
            trapFocus
          >
            <div
              class="npe-image-replace__actions"
              role="menu"
              aria-label={label}
              onKeyDown={(event) => {
                if (!["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key)) return;
                const buttons = [
                  ...event.currentTarget.querySelectorAll<HTMLButtonElement>(
                    "button:not(:disabled)",
                  ),
                ];
                if (!buttons.length) return;
                const index = buttons.indexOf(document.activeElement as HTMLButtonElement);
                const next =
                  event.key === "Home"
                    ? 0
                    : event.key === "End"
                      ? buttons.length - 1
                      : (index + (event.key === "ArrowDown" ? 1 : -1) + buttons.length) %
                        buttons.length;
                event.preventDefault();
                event.stopPropagation();
                buttons[next]?.focus();
              }}
            >
              {media.canPick && (
                <Button
                  role="menuitem"
                  disabled={!editable}
                  onClick={() => {
                    if (typeof id === "string") void choose(id);
                  }}
                >
                  {__("ImageReplace.OpenLibrary")}
                  <WpIcon name="image" />
                </Button>
              )}
              {media.canUpload && (
                <Button
                  role="menuitem"
                  disabled={!editable}
                  onClick={() => {
                    if (typeof id !== "string") return;
                    fileTarget.current = id;
                    fileInput.current?.click();
                  }}
                >
                  {__("ImageReplace.Upload")}
                  <WpIcon name="upload" />
                </Button>
              )}
              {embedVideo && (
                <Button
                  role="menuitem"
                  disabled={!editable}
                  onClick={() => {
                    close();
                    embedVideo();
                  }}
                >
                  {__("Cover.EmbedVideoURL")}
                </Button>
              )}
              {showReset && (
                <Button
                  role="menuitem"
                  disabled={
                    !editable ||
                    (!url && !mediaId) ||
                    typeof id !== "string" ||
                    !props.can(commandFor(id, { kind: "reset" }))
                  }
                  onClick={() => {
                    if (typeof id === "string" && apply(id, { kind: "reset" })) {
                      close();
                      canvas.view.focus();
                    }
                  }}
                >
                  {__("ImageReplace.Reset")}
                </Button>
              )}
            </div>
            {showCurrentURL && !binding.src && (
              <div class="npe-image-replace__current">
                <p>{__("ImageReplace.CurrentURL")}</p>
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
                      value={draft}
                      aria-label={__("ImageReplace.EditURL")}
                      aria-invalid={bad || undefined}
                      onInput={(event) => {
                        setDraft(event.currentTarget.value);
                        setBad(false);
                      }}
                    />
                    {bad && <p role="alert">{__("ImageReplace.InvalidURL")}</p>}
                    <div class="npe-image-replace__footer">
                      <Button
                        onClick={() => {
                          setEditing(false);
                          setBad(false);
                          requestAnimationFrame(() =>
                            editButton.current?.querySelector("button")?.focus(),
                          );
                        }}
                      >
                        {__("ImageReplace.Cancel")}
                      </Button>
                      <Button
                        variant="primary"
                        disabled={!editable || !draft.trim() || draft.trim() === url}
                        onClick={applyURL}
                      >
                        {__("ImageReplace.Apply")}
                      </Button>
                    </div>
                  </form>
                ) : (
                  <div ref={editButton} class="npe-image-replace__url">
                    <WpIcon name="globe" />
                    {url ? (
                      safeAddress(url) ? (
                        <a href={url} target="_blank" rel="noopener noreferrer" title={url}>
                          {url}
                          <span aria-hidden="true"> ↗</span>
                        </a>
                      ) : (
                        <span>{url}</span>
                      )
                    ) : (
                      <span role="status">
                        {loading ? __("ImageReplace.Loading") : __("ImageReplace.NoURL")}
                      </span>
                    )}
                    <Button
                      icon="edit"
                      label={__("ImageReplace.EditURL")}
                      disabled={!editable}
                      onClick={() => {
                        setDraft(url);
                        setEditing(true);
                      }}
                    />
                    <Button
                      icon="copy"
                      label={__("ImageReplace.CopyURL")}
                      disabled={!url || !navigator.clipboard?.writeText}
                      onClick={() => void copy()}
                    />
                  </div>
                )}
                {lookupFailed && !editing && (
                  <Button variant="link" onClick={() => setAttempt((value) => value + 1)}>
                    {__("ImageReplace.Retry")}
                  </Button>
                )}
                {error && (
                  <p class="npe-image-replace__error" role="alert">
                    {error}
                  </p>
                )}
              </div>
            )}
            {(!showCurrentURL || binding.src) && error && <p role="alert">{error}</p>}
          </Popover>
        )}
      </div>
      <input
        ref={fileInput}
        type="file"
        accept={(mimePrefixes ?? [mime]).map((prefix) => `${prefix}*`).join(",")}
        hidden
        onChange={(event) => {
          const file = event.currentTarget.files?.[0];
          event.currentTarget.value = "";
          const targetId = fileTarget.current;
          fileTarget.current = null;
          if (file && targetId) void choose(targetId, file);
        }}
      />
    </>
  );
}
