/** 图片替换弹层：以稳定区块 ID 处理异步操作，菜单与网址编辑沿用 WP 布局。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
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
import type { Node } from "prosemirror-model";
import "./ImageReplaceMenu.css";

export function ImageReplaceMenu({
  props,
  replacement,
  mime = "image/",
  mimePrefixes,
  label: customLabel,
  variant = "toolbar",
  showCurrentURL = true,
  showReset = true,
  embedVideo,
  featuredToggle,
}: {
  readonly props: SegmentProps;
  readonly replacement?: (id: string, value: ImageReplacement) => Command;
  readonly mime?: string;
  /** 封面允许在图片和视频间替换；普通图片沿用单一 MIME。 */
  readonly mimePrefixes?: readonly string[];
  readonly label?: string;
  readonly variant?: "toolbar" | "sidebar";
  readonly showCurrentURL?: boolean;
  readonly showReset?: boolean;
  /** 仅封面传入真实的视频网址流程，普通图片不显示此入口。 */
  readonly embedVideo?: (() => void) | undefined;
  readonly featuredToggle?: { readonly checked: boolean; readonly command: Command } | undefined;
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
  const bindingSignature = JSON.stringify(binding);
  const emptyFor = (node: Node) => {
    const bindings = bindingsOf(node);
    const current = bindingControl(
      canvas,
      node,
      () => findById(canvas.view.state.doc, String(node.attrs.id))?.pos,
      "src",
    );
    return (
      node.type.name === "core_image" &&
      (current?.isCleared() === true ||
        (!bindings.src && !imageSource(node.attrs) && !node.attrs.media))
    );
  };
  const adding = emptyFor(props.target.node);
  const replacementSignature = (node: Node) => {
    const bindings = bindingsOf(node);
    const source = bindings.src
      ? bindingControl(
          canvas,
          node,
          () => findById(canvas.view.state.doc, String(node.attrs.id))?.pos,
          "src",
        )
      : undefined;
    return JSON.stringify([
      bindings,
      node.attrs.media,
      node.attrs.useFeaturedImage,
      bindings.src ? source?.read() : imageSource(node.attrs),
      source?.isCleared(),
    ]);
  };
  const editable =
    typeof id === "string" &&
    (!binding.src || control?.editable()) &&
    !binding.media &&
    canvas.view.editable &&
    props.can(commandFor(id, { kind: "reset" }));
  const host = useRef<HTMLDivElement>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  const urlInput = useRef<HTMLInputElement>(null);
  const sourceFieldId = useId();
  const editButton = useRef<HTMLDivElement>(null);
  const currentId = useRef(id);
  const openedSignature = useRef<string | undefined>(undefined);
  currentId.current = id;
  const fileTarget = useRef<{ id: string; signature: string; adding: boolean } | null>(null);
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
  const label =
    customLabel ??
    (adding
      ? __("ImageReplace.AddImage")
      : variant === "sidebar" && url
        ? imageFilename(url) || __("ImageReplace.Replace")
        : __("ImageReplace.Replace"));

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
    setDraft("");
  }, [id, bindingSignature]);
  useLayoutEffect(() => {
    if (editing) {
      urlInput.current?.focus();
      urlInput.current?.select();
    }
  }, [editing]);
  useLayoutEffect(() => {
    setResolved("");
    setLookupFailed(false);
    if ((!open && variant !== "sidebar") || source || typeof mediaId !== "number" || mediaId <= 0)
      return;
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
  }, [open, source, mediaId, id, media, attempt, variant]);

  const close = (focus = false) => {
    setOpen(false);
    setEditing(false);
    setBad(false);
    if (focus) host.current?.querySelector("button")?.focus();
  };
  const apply = (targetId: string, value: ImageReplacement) => {
    if (canvas.view.isDestroyed || !canvas.view.editable) return false;
    const command = commandFor(targetId, value);
    if (!props.can(command)) return false;
    props.run(command);
    return true;
  };
  const choose = async (
    targetId: string,
    file?: File,
    expected?: { signature: string; adding: boolean },
  ) => {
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
    const signature =
      expected?.signature ?? (original ? replacementSignature(original) : undefined);
    const startedEmpty = expected?.adding ?? (original ? emptyFor(original) : false);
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
          replacementSignature(live) === signature &&
          (!startedEmpty || emptyFor(live)) &&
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
    const live = findById(canvas.view.state.doc, id)?.node;
    if (
      !live ||
      bindingSignature !== openedSignature.current ||
      JSON.stringify(bindingsOf(live)) !== bindingSignature
    )
      return;
    if (adding && (!live || !emptyFor(live))) return;
    const value = draft.trim();
    if (!safeAddress(value)) {
      setBad(true);
      urlInput.current?.focus();
      return;
    }
    if (!apply(id, { kind: "url", url: value, size: media.defaultImageSize ?? "large" })) {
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

  if (binding.src && !editable) return null;
  const Trigger = variant === "sidebar" ? Button : ToolbarButton;
  return (
    <>
      <div ref={host} class="npe-wbt__menu">
        <Trigger
          class={variant === "sidebar" ? "npe-image-add-trigger" : undefined}
          label={label}
          aria-haspopup="dialog"
          aria-expanded={open}
          disabled={typeof id !== "string" || busy}
          onClick={() => {
            if (open) close();
            else {
              setError("");
              openedSignature.current = bindingSignature;
              setOpen(true);
            }
          }}
        >
          {variant === "sidebar" && !adding && url && safeAddress(url) ? (
            <img class="npe-image-add-trigger__thumbnail" src={url} alt="" />
          ) : variant === "sidebar" ? (
            <svg aria-hidden="true" width="20" height="20" viewBox="0 0 20 20" focusable="false">
              <rect width="20" height="20" fill="#f0f0f0" />
              <path d="M0 0L20 20" stroke="#c3c4c7" stroke-width="0.5" />
            </svg>
          ) : null}
          {variant === "sidebar" ? (
            <span class="npe-image-add-trigger__label">{label}</span>
          ) : (
            label
          )}
        </Trigger>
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
                    fileTarget.current = {
                      id,
                      signature: replacementSignature(props.target.node),
                      adding,
                    };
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
              {featuredToggle && (
                <Button
                  role="menuitemcheckbox"
                  aria-checked={featuredToggle.checked}
                  disabled={!editable || !props.can(featuredToggle.command)}
                  onClick={() => {
                    props.run(featuredToggle.command);
                    close();
                    canvas.view.focus();
                  }}
                >
                  {__("Cover.UseFeatured")}
                  <WpIcon name="post-featured-image" />
                </Button>
              )}
              {showReset && !adding && (
                <Button
                  role="menuitem"
                  disabled={
                    !editable ||
                    (!url && !mediaId && !featuredToggle?.checked) ||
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
            {showCurrentURL && adding && (
              <form
                class="npe-image-replace__add-url"
                onSubmit={(event) => {
                  event.preventDefault();
                  applyURL();
                }}
              >
                <label class="npe-image-replace__url-label" for={sourceFieldId}>
                  {__("ImageReplace.PasteOrTypeURL")}
                </label>
                <input
                  id={sourceFieldId}
                  type="text"
                  role="combobox"
                  aria-expanded="false"
                  placeholder={__("ImageReplace.PasteOrTypeURL")}
                  value={draft}
                  aria-invalid={bad || undefined}
                  onInput={(event) => {
                    setDraft(event.currentTarget.value);
                    setBad(false);
                  }}
                />
                <Button
                  type="submit"
                  label={__("ImageReplace.Submit")}
                  icon="keyboard-return"
                  disabled={!editable || !draft.trim()}
                />
                {bad && <p role="alert">{__("ImageReplace.InvalidURL")}</p>}
                {error && <p role="alert">{error}</p>}
              </form>
            )}
            {showCurrentURL && !adding && (
              <div class="npe-image-replace__current">
                <p>{__("ImageReplace.CurrentURL")}</p>
                {editing ? (
                  <form
                    onSubmit={(event) => {
                      event.preventDefault();
                      applyURL();
                    }}
                  >
                    <label class="npe-image-replace__url-label" for={sourceFieldId}>
                      {__("ImageReplace.PasteOrTypeURL")}
                    </label>
                    <input
                      id={sourceFieldId}
                      ref={urlInput}
                      type="text"
                      role="combobox"
                      aria-expanded="false"
                      placeholder={__("ImageReplace.PasteOrTypeURL")}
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
            {!showCurrentURL && error && <p role="alert">{error}</p>}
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
          if (file && targetId) void choose(targetId.id, file, targetId);
        }}
      />
    </>
  );
}

/** 侧栏媒体行使用实际来源文件名，绑定回退不能冒充当前图片。 */
function imageFilename(value: string): string {
  try {
    const name = new URL(value, window.location.href).pathname.split("/").at(-1) ?? "";
    try {
      return decodeURIComponent(name);
    } catch {
      return name;
    }
  } catch {
    return "";
  }
}
