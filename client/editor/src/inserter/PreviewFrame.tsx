/**
 * 缩放预览（沙箱 iframe）：把一段 HTML 放进禁用脚本的 srcdoc iframe 内按 viewport 宽排版，
 * 再整体缩到容器宽；容器高度跟着内容走（不小于 minHeight）。
 */
import { DOMSerializer } from "prosemirror-model";
import type { BlockTree } from "@netpress/editor-sdk";
import { useLayoutEffect, useMemo, useRef } from "preact/hooks";
import { treeToDoc, type Codec } from "../serialize/json";
import { canvasViewportCss } from "../schema/canvas-css";

const MAX_PREVIEW_HEIGHT = 2000;
const INITIAL_VIEWPORT_HEIGHT = 150;
const VIEWPORT_HEIGHT_UNIT = "--npe-preview-viewport-height-unit";
const FORBIDDEN_PREVIEW_TAGS = new Set([
  "script",
  "iframe",
  "frame",
  "frameset",
  "object",
  "embed",
  "portal",
  "base",
  "meta",
  "link",
  "form",
  "foreignobject",
  "animate",
  "set",
]);
const URL_ATTRS = new Set(["href", "src", "xlink:href", "poster", "data"]);
const SAFE_DATA_IMAGE = /^data:image\/(?:png|jpeg|jpg|gif|webp|avif);base64,/i;

export interface PreviewFrameProps {
  /** 要显示的 HTML（服务端渲染的，或 localHtml 本地序列化的）。 */
  readonly html: string;
  /** 排版宽度（WP：区块样例 500、样板 1200）。 */
  readonly viewport: number;
  /** 量不到容器宽时（jsdom）按这个宽缩放。 */
  readonly width: number;
  /** 最小高度（缩放后的像素；区块预览 144）。 */
  readonly minHeight?: number | undefined;
  /** 内容的内边距（未缩放；WP 的区块预览给 body 加了 24）。 */
  readonly padding?: number | undefined;
  readonly class?: string | undefined;
  /** 外层包裹类（用于匹配样板部件或导航浮层预览样式选择器）。 */
  readonly wrapperClass?: string | undefined;
}

function escapeAttr(value: string): string {
  return value
    .replaceAll("&", "&amp;")
    .replaceAll('"', "&quot;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;");
}

function isSafePreviewUrl(raw: string, allowDataImage: boolean): boolean {
  const value = raw.trim();
  if (value === "" || value.startsWith("#") || value.startsWith("/")) return true;
  if (allowDataImage && SAFE_DATA_IMAGE.test(value)) return true;
  if (/^[a-zA-Z][a-zA-Z\d+.-]*:/.test(value)) {
    return /^(?:https?|mailto|tel|blob):/i.test(value);
  }
  return true;
}

function sanitizePreviewHtml(html: string): string {
  const doc = document.implementation.createHTMLDocument("");
  doc.body.innerHTML = html;
  for (const style of doc.body.querySelectorAll("style")) {
    const css = /v[wh]/i.test(style.textContent ?? "")
      ? canvasViewportCss(style.textContent ?? "", true)
      : (style.textContent ?? "");
    style.textContent = css.replace(/<\/style/gi, "<\\/style");
  }
  for (const element of Array.from(doc.body.querySelectorAll("*"))) {
    const tag = element.localName.toLowerCase();
    const ns = element.namespaceURI;
    if (
      FORBIDDEN_PREVIEW_TAGS.has(tag) ||
      (ns !== "http://www.w3.org/1999/xhtml" && ns !== "http://www.w3.org/2000/svg")
    ) {
      element.remove();
      continue;
    }
    if (element.hasAttribute("style")) {
      const inline = element.getAttribute("style")!;
      if (/v[wh]/i.test(inline)) element.setAttribute("style", canvasViewportCss(inline, true));
    }
    for (const attribute of Array.from(element.attributes)) {
      const name = attribute.name.toLowerCase();
      if (name.startsWith("on") || name === "srcdoc" || name === "action" || name === "formaction") {
        element.removeAttribute(attribute.name);
        continue;
      }
      if (URL_ATTRS.has(name)) {
        const allowDataImage = name !== "href" && name !== "xlink:href";
        if (!isSafePreviewUrl(attribute.value, allowDataImage)) {
          element.removeAttribute(attribute.name);
        }
      }
    }
  }
  return doc.body.innerHTML;
}

function collectParentStyles(): string {
  const parts: string[] = [];
  for (const node of document.querySelectorAll('link[rel="stylesheet"], style')) {
    if (node instanceof HTMLLinkElement && node.href) {
      parts.push(`<link rel="stylesheet" href="${escapeAttr(node.href)}">`);
    } else if (node instanceof HTMLStyleElement) {
      parts.push(`<style>${(node.textContent ?? "").replace(/<\/style/gi, "<\\/style")}</style>`);
    }
  }
  return parts.join("\n");
}

/** 缩放预览。 */
export function PreviewFrame({
  html,
  viewport,
  width,
  minHeight = 0,
  padding = 0,
  class: className,
  wrapperClass,
}: PreviewFrameProps) {
  const box = useRef<HTMLDivElement>(null);
  const frameRef = useRef<HTMLIFrameElement>(null);
  const sanitizedHtml = useMemo(() => sanitizePreviewHtml(html), [html]);
  const srcDoc = useMemo(() => {
    const inlineStyle = [
      `width:${viewport}px`,
      "container:npe-canvas-width / inline-size",
      `--npe-preview-viewport-unit:${viewport / 100}px`,
      ...(padding > 0 ? [`padding:${padding}px`] : []),
    ].join(";");
    const frameClass = className ? `npe-ins-frame ${escapeAttr(className)}` : "npe-ins-frame";
    const inner = `<div class="${frameClass}"><div class="npe-canvas npe-ins-frame__content" style="${escapeAttr(inlineStyle)}">${sanitizedHtml}</div></div>`;
    const wrapped = wrapperClass ? `<div class="${escapeAttr(wrapperClass)}">${inner}</div>` : inner;
    return `<!doctype html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'self' data: blob: https: http:; style-src 'self' 'unsafe-inline' https: http:; script-src 'none'; object-src 'none'; base-uri 'none'">${collectParentStyles()}<style>html,body{margin:0;padding:0;background:transparent;overflow:hidden;}</style></head><body><div class="npe-app">${wrapped}</div></body></html>`;
  }, [sanitizedHtml, viewport, padding, className, wrapperClass]);

  useLayoutEffect(() => {
    const outer = box.current;
    const frame = frameRef.current;
    if (!outer || !frame) return;
    const usesViewportHeight = sanitizedHtml.includes(VIEWPORT_HEIGHT_UNIT);
    let stopDoc: (() => void) | undefined;
    let currentContent: HTMLElement | null = null;
    let raf: number | undefined;
    const measure = () => {
      if (!currentContent) return;
      const scale = (outer.clientWidth || width) / viewport;
      const contentMinHeight = minHeight / scale;
      currentContent.style.minHeight = minHeight > 0 ? `${contentMinHeight}px` : "";

      // 含 vh 的样板从初始视口测自然高度。最终视口只用自然高度计算，避免 100vh 加边框等样式逐帧撑高自己。
      if (usesViewportHeight) {
        const initialHeight = Math.max(contentMinHeight, INITIAL_VIEWPORT_HEIGHT);
        currentContent.style.setProperty(VIEWPORT_HEIGHT_UNIT, `${initialHeight / 100}px`);
      }
      const naturalHeight = currentContent.offsetHeight;
      const viewportHeight = Math.max(
        contentMinHeight,
        Math.min(naturalHeight, MAX_PREVIEW_HEIGHT),
      );
      currentContent.style.setProperty(VIEWPORT_HEIGHT_UNIT, `${viewportHeight / 100}px`);

      const layoutHeight = usesViewportHeight ? currentContent.offsetHeight : naturalHeight;
      currentContent.style.transform = `scale(${scale})`;
      outer.style.height = `${Math.max(minHeight, Math.min(layoutHeight, MAX_PREVIEW_HEIGHT) * scale)}px`;
    };
    const scheduleMeasure = () => {
      if (raf !== undefined) return;
      raf = requestAnimationFrame(() => {
        raf = undefined;
        measure();
      });
    };
    const outerObserver =
      typeof ResizeObserver === "undefined" ? undefined : new ResizeObserver(scheduleMeasure);
    outerObserver?.observe(outer);

    const bindFrameDocument = () => {
      stopDoc?.();
      stopDoc = undefined;
      const doc = frame.contentDocument;
      const content = doc?.querySelector<HTMLElement>(".npe-ins-frame__content") ?? null;
      currentContent = content;
      if (!doc || !content) return;
      measure();

      const contentObserver =
        typeof ResizeObserver === "undefined" ? undefined : new ResizeObserver(scheduleMeasure);
      contentObserver?.observe(content);
      const fonts = usesViewportHeight ? doc.fonts : undefined;
      if (usesViewportHeight) {
        content.addEventListener("load", scheduleMeasure, true);
        content.addEventListener("error", scheduleMeasure, true);
        fonts?.addEventListener("loadingdone", scheduleMeasure);
        fonts?.addEventListener("loadingerror", scheduleMeasure);
      }
      stopDoc = () => {
        contentObserver?.disconnect();
        if (usesViewportHeight) {
          content.removeEventListener("load", scheduleMeasure, true);
          content.removeEventListener("error", scheduleMeasure, true);
          fonts?.removeEventListener("loadingdone", scheduleMeasure);
          fonts?.removeEventListener("loadingerror", scheduleMeasure);
        }
        currentContent = null;
      };
    };

    frame.addEventListener("load", bindFrameDocument);
    if (frame.contentDocument?.querySelector(".npe-ins-frame__content")) bindFrameDocument();
    return () => {
      frame.removeEventListener("load", bindFrameDocument);
      outerObserver?.disconnect();
      if (raf !== undefined) cancelAnimationFrame(raf);
      stopDoc?.();
    };
  }, [srcDoc, sanitizedHtml, width, viewport, minHeight, padding, className]);

  return (
    <div ref={box} class={`npe-ins-frame ${className ?? ""}`} aria-hidden="true" inert>
      <iframe
        ref={frameRef}
        class="npe-ins-frame__sandbox"
        sandbox="allow-same-origin"
        referrerPolicy="no-referrer"
        tabIndex={-1}
        aria-hidden="true"
        srcDoc={srcDoc}
      />
    </div>
  );
}

/** 本地把区块树序列化成 HTML（没有服务端预览时的退路：画布节点的 toDOM，主题样式照样套得上）。 */
export function localHtml(codec: Codec, tree: BlockTree): string {
  try {
    const doc = treeToDoc(codec, tree);
    const host = document.createElement("div");
    host.className = "npe-doc";
    host.appendChild(DOMSerializer.fromSchema(codec.schema).serializeFragment(doc.content));
    return host.outerHTML;
  } catch {
    return "";
  }
}
