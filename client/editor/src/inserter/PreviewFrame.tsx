/**
 * 缩放预览（代替 WordPress 的 BlockPreview iframe）：把一段 HTML 放进主题样式的作用域（.npe-canvas），
 * 按 viewport 宽排版，再整体缩到容器宽；容器高度跟着内容走（不小于 minHeight，内容矮时上下居中）。
 * 只看不点：aria-hidden + inert，里面的链接不进 Tab 顺序。
 */
import { DOMSerializer } from "prosemirror-model";
import type { BlockTree } from "@netpress/editor-sdk";
import { useLayoutEffect, useMemo, useRef } from "preact/hooks";
import { treeToDoc, type Codec } from "../serialize/json";
import { canvasViewportCss } from "../schema/canvas-css";

const MAX_PREVIEW_HEIGHT = 2000;
const INITIAL_VIEWPORT_HEIGHT = 150;
const VIEWPORT_HEIGHT_UNIT = "--npe-preview-viewport-height-unit";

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
}

/** 缩放预览。 */
export function PreviewFrame({
  html,
  viewport,
  width,
  minHeight = 0,
  padding = 0,
  class: className,
}: PreviewFrameProps) {
  const box = useRef<HTMLDivElement>(null);
  const inner = useRef<HTMLDivElement>(null);
  const previewHtml = useMemo(() => {
    if (!/v[wh]/i.test(html)) return html;
    const template = document.createElement("template");
    template.innerHTML = html;
    for (const style of template.content.querySelectorAll("style"))
      style.textContent = canvasViewportCss(style.textContent ?? "", true);
    for (const element of template.content.querySelectorAll("[style]"))
      element.setAttribute("style", canvasViewportCss(element.getAttribute("style")!, true));
    return template.innerHTML;
  }, [html]);

  useLayoutEffect(() => {
    const outer = box.current;
    const content = inner.current;
    if (!outer || !content) return;
    const usesViewportHeight = previewHtml.includes(VIEWPORT_HEIGHT_UNIT);
    const measure = () => {
      const scale = (outer.clientWidth || width) / viewport;
      const contentMinHeight = minHeight / scale;
      content.style.minHeight = minHeight > 0 ? `${contentMinHeight}px` : "";

      // 含 vh 的样板从初始视口测自然高度。最终视口只用自然高度计算，避免 100vh 加边框等样式逐帧撑高自己。
      if (usesViewportHeight) {
        const initialHeight = Math.max(contentMinHeight, INITIAL_VIEWPORT_HEIGHT);
        content.style.setProperty(VIEWPORT_HEIGHT_UNIT, `${initialHeight / 100}px`);
      }
      const naturalHeight = content.offsetHeight;
      const viewportHeight = Math.max(
        contentMinHeight,
        Math.min(naturalHeight, MAX_PREVIEW_HEIGHT),
      );
      content.style.setProperty(VIEWPORT_HEIGHT_UNIT, `${viewportHeight / 100}px`);

      const layoutHeight = usesViewportHeight ? content.offsetHeight : naturalHeight;
      content.style.transform = `scale(${scale})`;
      outer.style.height = `${Math.max(minHeight, Math.min(layoutHeight, MAX_PREVIEW_HEIGHT) * scale)}px`;
    };
    measure();

    // 观察回调只排队，等下一帧再读写两个盒子，避免在通知栈内改变观察目标的尺寸。
    let frame: number | undefined;
    const scheduleMeasure = () => {
      if (frame !== undefined) return;
      frame = requestAnimationFrame(() => {
        frame = undefined;
        measure();
      });
    };
    const observer =
      typeof ResizeObserver === "undefined" ? undefined : new ResizeObserver(scheduleMeasure);
    observer?.observe(content);
    observer?.observe(outer);

    // 当最终视口的 vh 最小高度遮住图片或字体带来的内容缩小，盒尺寸可能不变。
    const fonts = usesViewportHeight ? content.ownerDocument.fonts : undefined;
    if (usesViewportHeight) {
      content.addEventListener("load", scheduleMeasure, true);
      content.addEventListener("error", scheduleMeasure, true);
      fonts?.addEventListener("loadingdone", scheduleMeasure);
      fonts?.addEventListener("loadingerror", scheduleMeasure);
    }
    return () => {
      observer?.disconnect();
      if (frame !== undefined) cancelAnimationFrame(frame);
      if (usesViewportHeight) {
        content.removeEventListener("load", scheduleMeasure, true);
        content.removeEventListener("error", scheduleMeasure, true);
        fonts?.removeEventListener("loadingdone", scheduleMeasure);
        fonts?.removeEventListener("loadingerror", scheduleMeasure);
      }
    };
  }, [previewHtml, width, viewport, minHeight, padding, className]);

  return (
    <div ref={box} class={`npe-ins-frame ${className ?? ""}`} aria-hidden="true" inert>
      <div
        ref={inner}
        class="npe-canvas npe-ins-frame__content"
        style={{
          width: `${viewport}px`,
          container: "npe-canvas-width / inline-size",
          "--npe-preview-viewport-unit": `${viewport / 100}px`,
          padding: padding > 0 ? `${padding}px` : undefined,
        }}
        // 服务端清洗并渲染过的 HTML，或本地序列化的文档
        dangerouslySetInnerHTML={{ __html: previewHtml }}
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
