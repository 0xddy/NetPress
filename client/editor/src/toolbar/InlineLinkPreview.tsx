import { __, apiFetch, WpIcon } from "@netpress/editor-sdk";
import type { ComponentChildren, RefObject } from "preact";
import { useEffect, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { safeAddress } from "../canvas/figure-html";
import type { MountContext } from "../context";
import type { InlineLinkEntity } from "../schema/link-entity";
import "./inline-link-preview.css";

interface ContentDetails {
  readonly id: number;
  readonly type: string;
  readonly url: string | null;
  readonly title: string;
  readonly status: string;
}

interface RemoteDetails {
  readonly title?: string;
  readonly icon?: string;
}

function httpAddress(value: string): URL | null {
  if (!["http:", "https:"].includes(window.location.protocol) || !safeAddress(value)) return null;
  const address = new URL(value, window.location.href);
  return !address.username && !address.password ? address : null;
}

function localAddress(value: string): URL | null {
  const address = httpAddress(value);
  return address?.origin === window.location.origin ? address : null;
}

/** 正文链接按原地址跳转，站内实体与站外网页信息只用于预览。 */
export function InlineLinkPreview({ href, text, entity, context, previewRef, announce, children }: {
  readonly href: string;
  readonly text: string;
  readonly entity?: InlineLinkEntity | undefined;
  readonly context: MountContext | null;
  readonly previewRef: RefObject<HTMLAnchorElement | null>;
  readonly announce?: ((text: string) => void) | undefined;
  readonly children: ComponentChildren;
}) {
  const id = entity?.id;
  const type = entity?.type;
  const [details, setDetails] = useState<{ href: string; context: MountContext; content: ContentDetails }>();
  const [remote, setRemote] = useState<{ href: string; context: MountContext; details: RemoteDetails }>();
  const [brokenIcon, setBrokenIcon] = useState<string>();
  const [copyNotice, setCopyNotice] = useState<{ href: string; text: string }>();
  const content = details && details.href === href && details.context === context &&
    details.content.id === id && details.content.type === type ? details.content : undefined;
  const external = remote?.href === href && remote.context === context ? remote.details : undefined;
  const icon = external?.icon;
  const showIcon = icon && icon !== brokenIcon && icon.length < 33_000 &&
    /^data:image\/(?:x-icon|png|jpeg|gif|webp);base64,[a-z0-9+/]+=*$/i.test(icon);
  const navigable = safeAddress(href, true);

  useEffect(() => {
    if (!context || !id || !type || !localAddress(context.apiBase)) return;
    const address = localAddress(href);
    if (!address) return;
    const controller = new AbortController();
    void apiFetch<ContentDetails>(context, `${context.apiBase}/content/${encodeURIComponent(type)}/${id}`, {
      signal: controller.signal,
      fetcher: (url, init) => fetch(url, { ...init, mode: "same-origin" }),
    }).then((record) => {
      if (controller.signal.aborted || record?.id !== id || record.type !== type || typeof record.url !== "string") return;
      const permalink = localAddress(record.url);
      if (permalink?.pathname === address.pathname && permalink.search === address.search) {
        setDetails({ href, context, content: record });
      }
    }).catch(() => { /* 预览信息不可用时沿用链接文字。 */ });
    return () => controller.abort();
  }, [context, href, id, type]);

  useEffect(() => {
    if (!context || !localAddress(context.apiBase)) return;
    const address = httpAddress(href);
    if (!address || address.origin === window.location.origin) return;
    address.hash = "";
    const controller = new AbortController();
    void apiFetch<RemoteDetails>(context, `${context.apiBase}/link-preview`, {
      body: { url: address.href },
      signal: controller.signal,
      fetcher: (url, init) => fetch(url, { ...init, mode: "same-origin" }),
    }).then((record) => {
      if (!controller.signal.aborted && record) setRemote({ href, context, details: record });
    }).catch(() => { /* 远端信息不可用时沿用作者的链接文字。 */ });
    return () => controller.abort();
  }, [context, href]);

  const copy = async () => {
    let message: string;
    try {
      const address = href.startsWith("/") && !href.startsWith("//")
        ? new URL(href, window.location.origin).href
        : href;
      await navigator.clipboard.writeText(address);
      message = __("ImageReplace.Copied");
    } catch {
      message = __("ImageReplace.CopyFailed");
    }
    setCopyNotice({ href, text: message });
    announce?.(message);
  };

  return (
    <div class="npe-wlink__preview npe-inline-link-preview">
      <span class="npe-wlink__icon" aria-hidden="true">
        {showIcon ? <img class="npe-inline-link-preview__favicon" src={icon} alt="" onError={() => setBrokenIcon(icon)} />
          : <WpIcon name={content ? "page" : "globe"} size={24} />}
      </span>
      <div class="npe-inline-link-preview__details">
        <a ref={previewRef} class="npe-wlink__url" title={href}
          {...(navigable ? { href, target: "_blank", rel: "noopener noreferrer" } : { tabIndex: 0 })}>
          {content?.title || external?.title || text || href}
        </a>
        <span class="npe-inline-link-preview__address" title={href}>{href}</span>
        {content?.status === "draft" && (
          <span class="npe-inline-link-preview__draft">{__("Format.Draft")}</span>
        )}
      </div>
      {children}
      <Button icon="copy" label={__("ImageReplace.CopyURL")} size="compact" disabled={!navigable}
        onClick={() => void copy()} />
      {copyNotice?.href === href && (
        <span class="npe-inline-link-preview__notice" role={announce ? undefined : "status"}>
          {copyNotice.text}
        </span>
      )}
    </div>
  );
}
