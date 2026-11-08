/**
 * 缩放预览（代替 WordPress 的 BlockPreview iframe）：把一段 HTML 放进主题样式的作用域（.npe-canvas），
 * 按 viewport 宽排版，再整体缩到容器宽；容器高度跟着内容走（不小于 minHeight，内容矮时上下居中）。
 * 只看不点：aria-hidden + inert，里面的链接不进 Tab 顺序。
 */
import { DOMSerializer } from "prosemirror-model";
import type { BlockTree } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { treeToDoc, type Codec } from "../serialize/json";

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
  const [size, setSize] = useState<{ width: number; height: number } | null>(null);

  useLayoutEffect(() => {
    const outer = box.current;
    const content = inner.current;
    if (!outer || !content) return;
    const measure = () => {
      const w = outer.clientWidth || width;
      setSize((old) =>
        old && old.width === w && old.height === content.offsetHeight
          ? old
          : { width: w, height: content.offsetHeight },
      );
    };
    measure();
    if (typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(measure);
    observer.observe(content);
    observer.observe(outer);
    return () => observer.disconnect();
  }, [html, width]);

  const scale = (size?.width ?? width) / viewport;
  const height = Math.max(minHeight, (size?.height ?? 0) * scale);
  return (
    <div
      ref={box}
      class={`npe-ins-frame ${className ?? ""}`}
      style={{ height: `${height}px` }}
      aria-hidden="true"
      inert
    >
      <div
        ref={inner}
        class="npe-canvas npe-ins-frame__content"
        style={{
          width: `${viewport}px`,
          container: "npe-canvas-width / inline-size",
          "--npe-preview-viewport-unit": `${viewport / 100}px`,
          minHeight: minHeight > 0 ? `${minHeight / scale}px` : undefined,
          padding: padding > 0 ? `${padding}px` : undefined,
          transform: `scale(${scale})`,
        }}
        // 服务端清洗并渲染过的 HTML，或本地序列化的文档
        dangerouslySetInnerHTML={{ __html: html }}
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
