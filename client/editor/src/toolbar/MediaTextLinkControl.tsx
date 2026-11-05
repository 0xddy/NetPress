/** 媒体和文本沿用原生 ImageURLInputUI：地址、媒体目标、预览及即时链接设置。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { TextControl, ToggleControl } from "../app/sidebar/controls/controls";
import { useViewportMatch } from "../app/components/useViewportMatch";
import { bindingsOf } from "../bindings/service";
import { setMediaTextAttrs } from "../canvas/media-text";
import { normalizeHref } from "../canvas/marks";
import { useContentSearch } from "../content-search";
import type { MediaInfo } from "../media/service";
import type { SegmentProps } from "./segments";
import { ToolbarButton } from "./ToolbarParts";
import "./ImageLinkControl.css";

export function MediaTextLinkControl({ props }: { readonly props: SegmentProps }) {
  const { store } = props;
  const node = props.target.node;
  const attrs = node.attrs;
  const id = String(attrs.id);
  const host = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  const [open, setOpen] = useState(false);
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState<string | null>(null);
  const [settings, setSettings] = useState(false);
  const [bad, setBad] = useState(false);
  const [active, setActive] = useState(-1);
  const [media, setMedia] = useState<MediaInfo | null>(null);
  const listId = useId();
  const relationId = useId();
  const mobile = useViewportMatch("(max-width: 781px)");
  const current = typeof attrs.href === "string" ? attrs.href : "";
  const value = draft ?? current;
  const showEditor = !current || editing;
  const hits = useContentSearch(store.context, open && showEditor ? value.trim() : "");
  const command = (patch: Readonly<Record<string, unknown>>) => setMediaTextAttrs(id, patch, node);
  const can = (patch: Readonly<Record<string, unknown>>) =>
    store.canvas.view.editable && command(patch)(store.state);
  const change = (patch: Readonly<Record<string, unknown>>) => {
    const view = store.canvas.view;
    return command(patch)(view.state, view.dispatch, view);
  };
  const disabled = !can({ href: "", linkDestination: "none" });
  const bindings = bindingsOf(node);
  const boundSource = !!bindings.mediaId || !!bindings.mediaUrl;
  const mediaUrl = media && media.id === attrs.mediaId ? media.url : attrs.mediaUrl;
  const mediaLink = media && media.id === attrs.mediaId ? media.attachmentUrl : attrs.mediaLink;
  const destinations = [
    { value: "media", title: __("ImageLink.ToImage"), url: mediaUrl, icon: "image" },
    ...(mediaLink
      ? [{ value: "attachment", title: __("ImageLink.ToAttachment"), url: mediaLink, icon: "page" }]
      : []),
  ];
  useLayoutEffect(() => {
    let cancelled = false;
    setMedia(null);
    if (typeof attrs.mediaId === "number" && attrs.mediaId > 0)
      void store.media
        .get(attrs.mediaId)
        .then((item) => {
          if (!cancelled) setMedia(item);
        })
        .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [store, attrs.mediaId]);
  useLayoutEffect(() => {
    if (!open) return;
    if (showEditor) {
      input.current?.focus();
      input.current?.select();
    } else
      panel.current
        ?.querySelector<HTMLElement>(".npe-image-link__summary a, .npe-image-link__summary button")
        ?.focus();
  }, [open, showEditor]);
  useLayoutEffect(() => {
    if (disabled) setOpen(false);
  }, [disabled]);
  const close = () => {
    setOpen(false);
    setEditing(false);
    setDraft(null);
  };
  const apply = (url = value) => {
    if (!url) {
      setDraft(null);
      setEditing(false);
      setBad(false);
      setActive(-1);
      return;
    }
    const normalized = normalizeHref(url);
    if (!normalized) {
      setBad(true);
      input.current?.focus();
      return;
    }
    const destination = destinations.find((item) => item.url === normalized)?.value ?? "custom";
    if (!change({ href: normalized, linkDestination: destination })) return;
    setDraft(null);
    setEditing(false);
    setBad(false);
    setActive(-1);
  };
  const toggleNewTab = (enabled: boolean) => {
    const tokens = (typeof attrs.rel === "string" ? attrs.rel : "")
      .split(/\s+/)
      .filter(Boolean)
      .filter((token) => token.toLowerCase() !== (enabled ? "opener" : "noopener"));
    if (enabled && !tokens.some((token) => token.toLowerCase() === "noopener"))
      tokens.push("noopener");
    change({ linkTarget: enabled ? "_blank" : null, rel: tokens.join(" ") || null });
  };
  const relationHelp = __("ImageLink.RelationHelp").split(/<a>(.*?)<\/a>/);
  const summaryLabel =
    destinations.find((item) => item.value === attrs.linkDestination)?.title ?? current;
  const safeHref = normalizeHref(current);
  return (
    <div ref={host} class="npe-wbt__menu">
      <ToolbarButton
        label={__("Common.Link")}
        icon="link"
        pressed={!!current}
        disabled={disabled}
        aria-haspopup="dialog"
        aria-expanded={open}
        onClick={() => {
          setOpen(!open);
          setDraft(null);
          setEditing(false);
          setSettings(false);
          setBad(false);
          setActive(-1);
        }}
      />
      {open && !disabled && (
        <Popover
          anchor={host.current?.querySelector("button") ?? null}
          role="dialog"
          label={__("Segments.ImageLink")}
          class="npe-image-link npe-media-text-link"
          width={showEditor ? 392 : 367}
          offset={13}
          placement="bottom"
          focusOnMount={false}
          onClose={close}
        >
          <div ref={panel}>
            {showEditor ? (
              <>
                <div class="npe-image-link__row">
                  <div class="npe-image-link__field">
                    <input
                      ref={input}
                      aria-label={__("Linkoptions.URL")}
                      class="npe-wlink__input"
                      type="text"
                      placeholder={__("WpLinkPopover.SearchOrTypeURL")}
                      value={value}
                      autoComplete="off"
                      role="combobox"
                      aria-autocomplete="list"
                      aria-expanded={hits.length > 0}
                      aria-controls={hits.length ? listId : undefined}
                      aria-activedescendant={hits[active] ? `${listId}-${active}` : undefined}
                      aria-invalid={bad ? "true" : undefined}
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
                          apply(hits[active]?.url ?? value);
                        } else if (["ArrowDown", "ArrowUp"].includes(event.key) && hits.length) {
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
                      onClick={() => apply()}
                    />
                  </div>
                  <Button
                    icon="chevron-down"
                    label={__("ImageLink.Settings")}
                    size="compact"
                    aria-expanded={settings}
                    onClick={() => setSettings(!settings)}
                  />
                </div>
                {bad && <p role="alert">{__("ImageReplace.InvalidURL")}</p>}
                {hits.length > 0 && (
                  <div
                    id={listId}
                    role="listbox"
                    class="npe-wlink-search__list"
                    aria-label={__("WpLinkPopover.SiteContent")}
                  >
                    {hits.map((hit, index) => (
                      <button
                        id={`${listId}-${index}`}
                        key={hit.url}
                        type="button"
                        role="option"
                        aria-selected={active === index}
                        class="npe-wlink-search__item"
                        tabIndex={-1}
                        onMouseDown={(event) => event.preventDefault()}
                        onMouseEnter={() => setActive(index)}
                        onClick={() => apply(hit.url)}
                      >
                        <WpIcon name="page" size={24} />
                        <span class="npe-wlink-search__text">
                          <span class="npe-wlink-search__title">{hit.title}</span>
                          <span class="npe-wlink-search__url">{hit.url}</span>
                        </span>
                      </button>
                    ))}
                  </div>
                )}
                {!value && (
                  <div class="npe-image-link__options" role="menu" aria-label={__("Common.Link")}>
                    {destinations.map((item) => (
                      <Button
                        key={item.value}
                        role="menuitem"
                        icon={item.icon}
                        disabled={
                          boundSource ||
                          typeof item.url !== "string" ||
                          !item.url ||
                          !can({ href: item.url, linkDestination: item.value })
                        }
                        onClick={() => apply(String(item.url))}
                      >
                        {item.title}
                      </Button>
                    ))}
                  </div>
                )}
              </>
            ) : (
              <div class="npe-image-link__row npe-image-link__summary">
                <WpIcon name="link" size={24} />
                {safeHref ? (
                  <a href={safeHref} target="_blank" rel="noopener noreferrer">
                    {summaryLabel}
                  </a>
                ) : (
                  <span>{summaryLabel}</span>
                )}
                <Button
                  icon="pencil"
                  label={__("Common.Edit")}
                  size="compact"
                  onClick={() => {
                    setDraft(
                      ["media", "attachment"].includes(String(attrs.linkDestination)) ? "" : null,
                    );
                    setEditing(true);
                    setBad(false);
                  }}
                />
                <Button
                  icon="link-off"
                  label={__("Linktoolbar.RemoveLink")}
                  size="compact"
                  onClick={() => {
                    if (change({ href: "", linkDestination: "none" })) {
                      setDraft(null);
                      setEditing(false);
                    }
                  }}
                />
                <Button
                  icon="chevron-down"
                  label={__("ImageLink.Settings")}
                  size="compact"
                  aria-expanded={settings}
                  onClick={() => setSettings(!settings)}
                />
              </div>
            )}
            {settings && (
              <div
                class={`npe-image-link__options npe-image-link__settings ${mobile ? "is-mobile" : ""}`}
              >
                <ToggleControl
                  label={__("ImageLink.OpenInNewWindow")}
                  checked={attrs.linkTarget === "_blank"}
                  disabled={!can({ linkTarget: null, rel: null })}
                  onChange={toggleNewTab}
                />
                <fieldset disabled={!can({ rel: null })}>
                  <label class="npe-sb-label" for={relationId}>
                    {__("ImageLink.Relation")}
                  </label>
                  <input
                    id={relationId}
                    class="npe-sb-input"
                    type="text"
                    aria-describedby={`${relationId}-help`}
                    value={typeof attrs.rel === "string" ? attrs.rel : ""}
                    onInput={(event) => {
                      change({ rel: event.currentTarget.value || null });
                    }}
                  />
                  <p class="npe-sb-help" id={`${relationId}-help`}>
                    {relationHelp[0]}
                    <a
                      href="https://developer.mozilla.org/docs/Web/HTML/Attributes/rel"
                      target="_blank"
                      rel="noopener noreferrer"
                    >
                      {relationHelp[1] ?? __("ImageLink.Relation")}
                      <WpIcon name="external" size={12} />
                    </a>
                    {relationHelp[2]}
                  </p>
                </fieldset>
                <fieldset disabled={!can({ linkClass: null })}>
                  <TextControl
                    label={__("ImageLink.LinkClass")}
                    value={typeof attrs.linkClass === "string" ? attrs.linkClass : ""}
                    onChange={(value) => change({ linkClass: value || null })}
                  />
                </fieldset>
              </div>
            )}
          </div>
        </Popover>
      )}
    </div>
  );
}
