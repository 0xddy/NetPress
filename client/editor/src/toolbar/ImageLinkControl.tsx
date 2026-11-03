/** 图片链接与灯箱共用弹层；状态变化按稳定 ID 原子写入，编辑画布只负责选中图片。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import type { Command } from "prosemirror-state";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockMarkup } from "../canvas/blocks";
import { normalizeHref } from "../canvas/marks";
import { useContentSearch } from "../content-search";
import { imageSource } from "../schema/schema";
import { findById } from "../serialize/ids";
import type { SegmentProps } from "./segments";
import { ToolbarButton } from "./ToolbarParts";
import "./ImageLinkControl.css";

export function ImageLinkControl({ props }: { readonly props: SegmentProps }) {
  const { store } = props;
  const attrs = props.target.node.attrs;
  const id: unknown = attrs.id;
  const currentId = useRef(id);
  currentId.current = id;
  const host = useRef<HTMLDivElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const [open, setOpen] = useState(false);
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState("");
  const [bad, setBad] = useState(false);
  const [active, setActive] = useState(-1);
  const listId = useId();
  const link = typeof attrs.link === "string" ? attrs.link : "";
  const setting = store.palette.imageLightboxEnabled === true;
  const allow = store.palette.canEditImageLightbox !== false;
  const override = attrs.lightbox as { enabled?: boolean } | null;
  const enabled = override ? override.enabled === true : setting;
  const showLightbox = allow || (!!override && override.enabled !== setting);
  const summary = enabled && showLightbox && !link && !editing;
  const editor = !summary && (!link || editing);
  const hits = useContentSearch(store.context, open && editor ? draft.trim() : "");
  const [mediaURL, setMediaURL] = useState("");
  const [attachmentURL, setAttachmentURL] = useState("");
  const source = mediaURL || imageSource(attrs);
  useLayoutEffect(() => {
    setOpen(false);
    setEditing(false);
    setDraft("");
  }, [id]);
  useLayoutEffect(() => {
    setMediaURL("");
    setAttachmentURL("");
    if (typeof attrs.media !== "number") return;
    let cancelled = false;
    void store.media
      .get(attrs.media)
      .then((info) => {
        if (!cancelled) {
          setMediaURL(info?.url ?? "");
          setAttachmentURL(info?.attachmentUrl ?? "");
        }
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [id, attrs.media, store.media]);
  const command =
    (values: Record<string, unknown>): Command =>
    (state, dispatch) => {
      if (typeof id !== "string" || currentId.current !== id || !store.canvas.view.editable)
        return false;
      if (blockTarget(state)?.node.attrs.id !== id) return false;
      const found = findById(state.doc, id);
      if (!found || found.node.type.name !== "core_image" || found.node.attrs.isDecorative)
        return false;
      if (
        found.node.attrs.media !== attrs.media ||
        imageSource(found.node.attrs) !== imageSource(attrs)
      )
        return false;
      const bindings = bindingsOf(found.node);
      if (Object.keys(values).some((key) => bindings[key])) return false;
      if (dispatch)
        dispatch(
          setBlockMarkup(closeHistory(state.tr), found.pos, { ...found.node.attrs, ...values }),
        );
      return true;
    };
  const disabled = !props.can(command({ link: "", lightbox: null, linkDestination: "none" }));
  useLayoutEffect(() => {
    if (disabled || attrs.isDecorative) setOpen(false);
  }, [disabled, attrs.isDecorative]);
  useLayoutEffect(() => {
    if (!open) return;
    if (editor) {
      input.current?.focus();
      input.current?.select();
    } else panel.current?.querySelector<HTMLElement>("a, button")?.focus();
  }, [open, editor, enabled, link]);
  const change = (values: Record<string, unknown>) => {
    const update = command(values);
    if (!props.can(update)) return;
    props.run(update);
    setEditing(false);
    setDraft("");
    setBad(false);
    setActive(-1);
  };
  const apply = (url = draft, preset: "media" | "attachment" | false = false) => {
    const href = normalizeHref(url);
    if (!href) {
      setBad(true);
      input.current?.focus();
      return;
    }
    // WP 的内置目标沿用已禁用状态；输入自定义网址时显式关闭灯箱。
    const values = { link: href, linkDestination: preset || "custom" };
    change(preset && !enabled ? values : { ...values, lightbox: { enabled: false } });
  };
  const enlarge = (value: boolean) => {
    if (
      store.palette.canEditImageLightbox === false &&
      value !== (store.palette.imageLightboxEnabled === true)
    )
      return;
    // 与 WP onSetLightbox 一致：同于主题值时移除覆盖，异于主题值时显式保存。
    const lightbox = value === setting ? null : { enabled: value };
    change(
      value
        ? { link: "", lightbox, linkDestination: "none", isDecorative: false }
        : { lightbox, linkDestination: "none" },
    );
  };
  if (attrs.isDecorative === true) return null;
  return (
    <div ref={host} class="npe-wbt__menu">
      <ToolbarButton
        label={__("Common.Link")}
        icon="link"
        pressed={!!link || (enabled && showLightbox)}
        disabled={disabled}
        aria-haspopup="dialog"
        aria-expanded={open}
        onClick={() => {
          setDraft("");
          setEditing(false);
          setOpen(!open);
        }}
      />
      {open && !disabled && (
        <Popover
          anchor={host.current?.querySelector("button") ?? null}
          role="dialog"
          label={__("Segments.ImageLink")}
          class="npe-image-link"
          width={summary ? 367 : 392}
          placement="bottom"
          offset={13}
          focusOnMount={false}
          onClose={() => setOpen(false)}
        >
          <div ref={panel}>
            {summary ? (
              <div class="npe-image-link__preview">
                <WpIcon name="fullscreen" />
                <span class="npe-image-link__text">
                  {__("ImageLink.Enlarge")}
                  <small>{__("ImageLink.Description")}</small>
                </span>
                <Button
                  icon="link-off"
                  size="compact"
                  label={__("ImageLink.DisableEnlarge")}
                  onClick={() => enlarge(false)}
                />
              </div>
            ) : editor ? (
              <>
                <div class="npe-image-link__field">
                  <input
                    ref={input}
                    class="np-input"
                    aria-label={__("Common.URL")}
                    placeholder={__("ImageLink.Placeholder")}
                    role="combobox"
                    aria-autocomplete="list"
                    aria-expanded={hits.length > 0}
                    aria-controls={hits.length ? listId : undefined}
                    aria-activedescendant={hits[active] ? `${listId}-${active}` : undefined}
                    aria-invalid={bad || undefined}
                    value={draft}
                    onInput={(event) => {
                      setDraft(event.currentTarget.value);
                      setBad(false);
                      setActive(-1);
                    }}
                    onKeyDown={(event) => {
                      if (event.isComposing) return;
                      if (event.key === "Enter") {
                        event.preventDefault();
                        event.stopPropagation();
                        apply(hits[active]?.url ?? draft);
                      } else if (
                        (event.key === "ArrowDown" || event.key === "ArrowUp") &&
                        hits.length
                      ) {
                        event.preventDefault();
                        event.stopPropagation();
                        setActive(
                          (active + (event.key === "ArrowDown" ? 1 : -1) + hits.length) %
                            hits.length,
                        );
                      }
                    }}
                  />
                  <Button
                    icon="keyboard-return"
                    label={__("Linktoolbar.Apply")}
                    size="compact"
                    disabled={!draft.trim()}
                    onClick={() => apply()}
                  />
                </div>
                {bad && <p role="alert">{__("LinkPopover.InvalidURL")}</p>}
                {!!hits.length && (
                  <div id={listId} role="listbox" aria-label={__("WpLinkPopover.SiteContent")}>
                    {hits.map((hit, index) => (
                      <button
                        type="button"
                        role="option"
                        id={`${listId}-${index}`}
                        key={hit.url}
                        aria-selected={active === index}
                        class="npe-image-link__option"
                        onMouseDown={(event) => event.preventDefault()}
                        onClick={() => apply(hit.url)}
                      >
                        {hit.title}
                      </button>
                    ))}
                  </div>
                )}
                <div
                  class="npe-image-link__options"
                  onKeyDown={(event) => {
                    if (!["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key)) return;
                    const buttons = [
                      ...event.currentTarget.querySelectorAll<HTMLButtonElement>(
                        "button:not(:disabled)",
                      ),
                    ];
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
                  {source && (
                    <button
                      type="button"
                      class="npe-image-link__option"
                      onClick={() => apply(source, "media")}
                    >
                      <WpIcon name="image" />
                      {__("ImageLink.ToImage")}
                    </button>
                  )}
                  {attachmentURL && (
                    <button
                      type="button"
                      class="npe-image-link__option"
                      onClick={() => apply(attachmentURL, "attachment")}
                    >
                      <WpIcon name="page" />
                      {__("ImageLink.ToAttachment")}
                    </button>
                  )}
                  {showLightbox && (
                    <button
                      type="button"
                      class="npe-image-link__option"
                      onClick={() => enlarge(true)}
                    >
                      <WpIcon name="fullscreen" />
                      <span>
                        {__("ImageLink.Enlarge")}
                        <small>{__("ImageLink.DescriptionHelp")}</small>
                      </span>
                    </button>
                  )}
                </div>
              </>
            ) : (
              <div class="npe-image-link__preview">
                <WpIcon name="image" />
                <a href={link} target="_blank" rel="noopener noreferrer">
                  {link === source
                    ? __("ImageLink.ToImage")
                    : link === attachmentURL
                      ? __("ImageLink.ToAttachment")
                      : link}
                </a>
                <Button
                  icon="pencil"
                  label={__("Common.Edit")}
                  size="compact"
                  onClick={() => {
                    setDraft(link === source || link === attachmentURL ? "" : link);
                    setEditing(true);
                  }}
                />
                <Button
                  icon="link-off"
                  label={__("WpLinkPopover.Unlink")}
                  size="compact"
                  onClick={() =>
                    change({
                      link: "",
                      linkDestination: "none",
                      lightbox: setting && allow ? { enabled: false } : null,
                    })
                  }
                />
              </div>
            )}
          </div>
        </Popover>
      )}
    </div>
  );
}
