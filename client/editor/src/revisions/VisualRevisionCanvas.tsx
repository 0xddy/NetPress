import { __, sprintf, type Block, type PreviewClient } from "@netpress/editor-sdk";
import { DOMSerializer, type DOMOutputSpec, type Node as ProseMirrorNode } from "prosemirror-model";
import { useLayoutEffect, useRef } from "preact/hooks";
import { treeToDoc } from "../serialize/json";
import type { BlockRow, TextSegment } from "./diff";
import type { VisualRevisionCanvasProps, VisualRevisionSnapshot } from "./visual-model";
import { revisionPreviewClient } from "./revision-preview";
import { revisionFormats, type RevisionFormatRange } from "./revision-formats";

const POLICY =
  "default-src 'none'; script-src 'none'; style-src 'self' 'unsafe-inline'; img-src http: https: data: blob:; media-src http: https: blob:; font-src 'self' data:; connect-src 'none'; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";
const SHELL = `<!doctype html><html><head><meta http-equiv="Content-Security-Policy" content="${POLICY}"></head><body></body></html>`;
const STYLE = `
html,body{margin:0;min-height:100%;background:#fff;color:#1e1e1e}
body{overflow-wrap:anywhere}.npe-canvas{padding:56px 32px 100px;box-sizing:border-box;min-height:100vh;color:var(--npa-wp-canvas-text,#111);font-family:var(--npa-wp-canvas-font,Manrope,sans-serif);font-weight:var(--npa-wp-canvas-font-weight,300);letter-spacing:var(--npa-wp-canvas-letter-spacing,-.1px)}
.npe-doc,.npe-revision-title{max-width:var(--npa-wp-canvas-content-width,645px);margin-left:auto;margin-right:auto}
.npe-canvas > h1.npe-revision-title{font-family:inherit;font-size:var(--npa-wp-canvas-title-size,48px);font-weight:var(--npa-wp-canvas-font-weight,300);line-height:var(--npa-wp-canvas-title-line-height,1.125);margin-top:0;margin-bottom:42px}
.npe-doc{font-family:inherit;font-size:var(--npa-wp-canvas-font-size,22px);line-height:var(--npa-wp-canvas-line-height,1.4)}.npe-doc p{margin:0 0 var(--npa-wp-canvas-block-gap,19.2px)}
.npe-canvas.npe-revision-content {
  --npe-revision-inset: var(--np-spacing-50, var(--npe-root-padding, 50px));
  --npe-revision-gap: var(--np-style-block-gap, var(--npa-wp-canvas-block-gap, 1.2rem));
  display: flow-root;
  padding: 4rem var(--npe-revision-inset) 40vh;
  border: 0;
  border-radius: 0;
  font-size: var(--np-font-size-large, var(--npa-wp-canvas-font-size, 22px));
  line-height: var(--npa-wp-canvas-line-height, 1.4);
}
.npe-revision-content > h1.npe-revision-title {
  max-width: var(--np-layout-content, var(--npa-wp-canvas-content-width, 645px));
  font-size: var(--np-font-size-xx-large, var(--npa-wp-canvas-title-size, 48px));
  margin-block: 0 .67em;
}
.npe-revision-content > .npe-doc {
  max-width: none;
  min-height: 0;
  padding: 0;
  font: inherit;
  white-space: normal;
}
.npe-revision-content > .npe-doc > * {
  max-width: var(--np-layout-content, var(--npa-wp-canvas-content-width, 645px));
  margin-block: 0;
  margin-inline: auto;
}
.npe-revision-content > .npe-doc > * + * { margin-block-start: var(--npe-revision-gap); }
.npe-revision-content > .npe-doc > .alignwide { max-width: var(--np-layout-wide, 1340px); }
.npe-revision-content > .npe-doc > .alignfull { max-width: none; margin-inline: calc(-1 * var(--npe-revision-inset)); }
.npe-revision-content > .npe-doc > .alignleft { margin-inline-start: 0; }
.npe-revision-content > .npe-doc > .alignright { margin-inline-end: 0; }
.npe-canvas.npe-revision-design {
  --npe-revision-gap: var(--np-style-block-gap, var(--npa-wp-canvas-block-gap, 1.2rem));
  min-height: 0;
  padding: 0;
  border: 0;
  border-radius: 0;
  font-size: var(--np-font-size-large, var(--npa-wp-canvas-font-size, 22px));
  line-height: var(--npa-wp-canvas-line-height, 1.4);
}
body:has(.npe-revision-design.is-centered) {
  display: flex;
  flex-direction: column;
  justify-content: safe center;
  min-height: 100vh;
}
.npe-revision-design > .npe-doc { max-width: none; min-height: 0; padding: 0; font: inherit; white-space: normal; }
.npe-revision-design > .npe-doc > * { margin-block: 0; }
.npe-revision-design > .npe-doc > * + * { margin-block-start: var(--npe-revision-gap); }
.npe-revision-design.is-navigation > .npe-doc {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: var(--npe-revision-gap);
  font-size: var(--np-font-size-medium, 18px);
}
.npe-revision-design.is-navigation > .npe-doc > * { margin: 0; }
.npe-revision-design .npe-navigation-link { color: inherit; text-decoration: none; }
img,video{max-width:100%;height:auto}table{border-collapse:collapse;width:100%}td,th{border:1px solid #ccc;padding:8px}
.npe-columns{display:flex;gap:24px}.npe-column{flex:1;min-width:0}.npe-gallery__grid{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:12px}
[data-revision-block]{position:relative;cursor:pointer;scroll-margin:40px;outline-offset:5px}
[data-revision-block]:focus-visible,[data-revision-block].is-selected{outline:2px solid #3858e9}
body.show-changes [data-revision-change=changed],body.show-changes [data-revision-change=moved]{outline:3px dotted #9a7000;outline-offset:2px}
body.show-changes [data-revision-change=added]{outline:3px solid #00a32a;outline-offset:2px;box-shadow:inset 0 0 0 9999px color-mix(in srgb,currentColor 5%,#00a32a 15%)}
body.show-changes [data-revision-change=removed]{outline:3px dashed #d63638;outline-offset:2px;text-decoration:line-through}body.show-changes hr[data-revision-change=removed]{min-block-size:24px}
body.show-changes [data-revision-block].is-selected:focus-visible{outline-color:var(--npa-wp-accent,#3858e9)}
ins{background:color-mix(in srgb,currentColor 5%,#00a32a 15%);text-decoration:none}del{color:#a4282a;text-decoration:line-through}
[data-revision-format] {
  color: inherit;
  background: transparent;
  text-decoration: underline wavy var(--npe-revision-format-color);
  text-decoration-thickness: 2px;
}
[data-revision-format=added] { --npe-revision-format-color: #008a20; }
[data-revision-format=removed] { --npe-revision-format-color: #d63638; }
[data-revision-format=changed] { --npe-revision-format-color: #9a7000; }
.npe-revision-unavailable{font:14px/1.5 system-ui;padding:16px;border:1px dashed #757575;background:#f6f7f7}
@media(max-width:600px){.npe-canvas:not(.npe-revision-content,.npe-revision-design){padding:32px 24px}.npe-canvas:not(.npe-revision-content) > h1.npe-revision-title{font-size:32px}.npe-columns{display:block}}
`;

function changeTarget(row: BlockRow): string {
  switch (row.kind) {
    case "added": return sprintf(__("VisualCanvas.GoToAddedBlock"), row.title);
    case "removed": return sprintf(__("VisualCanvas.GoToRemovedBlock"), row.title);
    default: return sprintf(__("VisualCanvas.GoToBlock"), row.title);
  }
}

function changeDescription(row: BlockRow): string {
  switch (row.kind) {
    case "added": return sprintf(__("VisualCanvas.AddedBlock"), row.title);
    case "removed": return sprintf(__("VisualCanvas.RemovedBlock"), row.title);
    default: return sprintf(__("VisualCanvas.ModifiedBlock"), row.title);
  }
}

/** 按整份文档的真实区块坐标测量画布旁的改动轨标。 */
function createChangeRail(doc: Document, rail: HTMLElement, rows: readonly BlockRow[], onSelect: (id: string) => void): () => void {
  const view = doc.defaultView;
  if (!view) return () => {};
  const blocks = new Map(
    Array.from(doc.querySelectorAll<HTMLElement>("[data-revision-block]")).map((block) => [
      block.dataset.revisionBlock,
      block,
    ]),
  );
  const markers: { block: HTMLElement; marker: HTMLButtonElement }[] = [];
  for (const row of rows) {
    const block = blocks.get(row.id);
    if (row.kind === "same" || !block) continue;
    const marker = rail.ownerDocument.createElement("button");
    marker.type = "button";
    marker.dataset.revisionRailBlock = row.id;
    marker.dataset.revisionChange = row.kind;
    marker.title = changeTarget(row);
    marker.setAttribute("aria-label", marker.title);
    marker.addEventListener("click", () => {
      block.focus();
      onSelect(row.id);
    });
    rail.append(marker);
    markers.push({ block, marker });
  }
  let active = true;
  let pending: number | null = null;
  const measure = () => {
    pending = null;
    if (!active) return;
    const height = doc.documentElement.clientHeight || view.innerHeight;
    const total = Math.max(height, doc.documentElement.scrollHeight, doc.body.scrollHeight);
    const scrollTop = view.scrollY || doc.documentElement.scrollTop;
    for (const { block, marker } of markers) {
      const rect = block.getBoundingClientRect();
      const top = Math.max(0, ((rect.top + scrollTop) / total) * 100);
      marker.style.top = `${Math.min(99.5, top)}%`;
      marker.style.height = `${Math.max(0.5, (rect.height / total) * 100)}%`;
    }
  };
  const schedule = () => {
    if (!active || pending !== null) return;
    if (typeof view.requestAnimationFrame === "function")
      pending = view.requestAnimationFrame(measure);
    else measure();
  };
  const Observer = view.ResizeObserver ?? globalThis.ResizeObserver;
  const observer = typeof Observer === "function" ? new Observer(schedule) : null;
  observer?.observe(doc.documentElement);
  observer?.observe(doc.body);
  for (const { block } of markers) observer?.observe(block);
  view.addEventListener("resize", schedule);
  view.addEventListener("scroll", schedule, { passive: true });
  doc.addEventListener("load", schedule, true);
  doc.addEventListener("loadedmetadata", schedule, true);
  void doc.fonts?.ready.then(schedule);
  measure();
  return () => {
    active = false;
    if (pending !== null) view.cancelAnimationFrame(pending);
    observer?.disconnect();
    view.removeEventListener("resize", schedule);
    view.removeEventListener("scroll", schedule);
    doc.removeEventListener("load", schedule, true);
    doc.removeEventListener("loadedmetadata", schedule, true);
    rail.replaceChildren();
  };
}

/** 把删除的区块放回原来的同级位置，删除的容器只恢复一次。 */
function withRemoved(
  current: readonly Block[],
  previous: readonly Block[],
  removed: ReadonlySet<string>,
  currentIds?: ReadonlySet<string>,
): Block[] {
  if (!currentIds) {
    const ids = new Set<string>();
    const collect = (blocks: readonly Block[]) => {
      for (const block of blocks) {
        ids.add(block.id);
        collect(block.children ?? []);
      }
    };
    collect(current);
    currentIds = ids;
  }
  // 从已删除容器移到别处的子块只显示当前位置，不能随旧容器复制一份。
  const restore = (block: Block): Block => ({
    ...block,
    children: (block.children ?? []).filter((child) => !currentIds.has(child.id)).map(restore),
  });
  const old = new Map(previous.map((block) => [block.id, block]));
  const result: Block[] = current.map((block) => {
    const children = withRemoved(
      block.children ?? [],
      old.get(block.id)?.children ?? [],
      removed,
      currentIds,
    );
    return children.length > 0 || block.children ? { ...block, children } : block;
  });
  let anchor = 0;
  for (const block of previous) {
    const index = result.findIndex((candidate) => candidate.id === block.id);
    if (index >= 0) anchor = index + 1;
    else if (removed.has(block.id)) result.splice(anchor++, 0, restore(block));
  }
  return result;
}

/** 历史内容先在惰性文档中清洗，再进入沙箱；链接仅保留显示语义。 */
function sanitize(root: HTMLElement): void {
  const forbidden = new Set([
    "script",
    "style",
    "link",
    "meta",
    "base",
    "iframe",
    "frame",
    "frameset",
    "object",
    "embed",
    "portal",
    "template",
    "svg",
    "math",
  ]);
  for (const element of Array.from(root.querySelectorAll("*"))) {
    if (
      element.namespaceURI !== "http://www.w3.org/1999/xhtml" ||
      forbidden.has(element.localName.toLowerCase())
    ) {
      element.remove();
      continue;
    }
    for (const attribute of Array.from(element.attributes)) {
      const name = attribute.name.toLowerCase();
      if (
        name.startsWith("on") ||
        [
          "href",
          "xlink:href",
          "target",
          "download",
          "ping",
          "action",
          "formaction",
          "form",
          "srcdoc",
          "srcset",
          "autofocus",
          "contenteditable",
          "autoplay",
          "controls",
          "name",
        ].includes(name)
      )
        element.removeAttribute(attribute.name);
      if (["src", "poster", "background"].includes(name)) {
        // 媒体地址只接受明确的网络地址、同源相对地址和位图数据。
        const value = attribute.value.trim();
        let safe = false;
        try {
          const url = new URL(value, document.baseURI);
          safe =
            !!value &&
            (["http:", "https:", "blob:"].includes(url.protocol) ||
              /^data:image\/(?:png|gif|jpe?g|webp);base64,/i.test(value));
        } catch {
          /* 无效媒体地址留空。 */
        }
        if (!safe) element.removeAttribute(attribute.name);
      }
      if (name === "style") {
        for (const property of Array.from((element as HTMLElement).style ?? [])) {
          const value = (element as HTMLElement).style.getPropertyValue(property);
          if (
            /url\s*\(|expression|@import|javascript:|position|behavior|-moz-binding|user-modify/i.test(
              `${property}:${value}`,
            )
          )
            (element as HTMLElement).style.removeProperty(property);
        }
      }
    }
    if (["INPUT", "BUTTON", "SELECT", "TEXTAREA"].includes(element.tagName))
      element.setAttribute("disabled", "");
    if (element.tagName === "VIDEO" || element.tagName === "AUDIO")
      element.setAttribute("preload", "none");
    element.removeAttribute("tabindex");
  }
}

/** 插件结果与历史 HTML 都不能携带画布自己的定位属性或导轨类名。 */
function cleanFragment(source: Document, html: string): HTMLElement {
  const host = source.createElement("div");
  const template = source.createElement("template");
  template.innerHTML = html;
  host.append(template.content);
  for (const child of host.querySelectorAll("*")) {
    for (const attr of Array.from(child.attributes)) {
      if (attr.name.startsWith("data-revision-")) child.removeAttribute(attr.name);
    }
    for (const name of Array.from(child.classList)) {
      if (/^npe-(revision|visual)-/.test(name) || name === "is-selected")
        child.classList.remove(name);
    }
  }
  sanitize(host);
  return host;
}

function appendWithFormats(fragment: DocumentFragment, text: string, start: number, formats: readonly RevisionFormatRange[]): void {
  let offset = start;
  const end = start + text.length;
  for (const format of formats) {
    if (format.end <= offset) continue;
    if (format.start >= end) break;
    const from = Math.max(offset, format.start);
    const to = Math.min(end, format.end);
    fragment.append(text.slice(offset - start, from - start));
    const mark = fragment.ownerDocument.createElement("mark");
    mark.dataset.revisionFormat = format.kind;
    mark.setAttribute("aria-describedby", `npe-revision-format-${format.kind}`);
    mark.textContent = text.slice(from - start, to - start);
    fragment.append(mark);
    offset = to;
  }
  fragment.append(text.slice(offset - start));
}

/** 用新文字的位置插入差异标记，保留原来的链接、强调等可信内联结构。 */
function markText(element: HTMLElement, segments: readonly TextSegment[], formats: readonly RevisionFormatRange[]): void {
  if (segments.length > 0 && segments.every((segment) => segment.kind === "del")) {
    const walker = element.ownerDocument.createTreeWalker(element, 4);
    const nodes: Text[] = [];
    while (walker.nextNode()) nodes.push(walker.currentNode as Text);
    for (const node of nodes) {
      const mark = element.ownerDocument.createElement("del");
      mark.textContent = node.textContent;
      node.replaceWith(mark);
    }
    return;
  }
  const after = segments
    .filter((segment) => segment.kind !== "del")
    .map((segment) => segment.text)
    .join("");
  if (element.textContent !== after) return;
  const doc = element.ownerDocument;
  const walker = doc.createTreeWalker(element, 4);
  const nodes: Text[] = [];
  while (walker.nextNode()) nodes.push(walker.currentNode as Text);
  if (nodes.length === 0) {
    element.append(doc.createTextNode(""));
    nodes.push(element.lastChild as Text);
  }
  let offset = 0;
  const edits = segments.map((segment) => {
    const start = offset;
    if (segment.kind !== "del") offset += segment.text.length;
    return { ...segment, start, end: offset };
  });
  let base = 0;
  for (let index = 0; index < nodes.length; index++) {
    const node = nodes[index]!;
    const end = base + node.length;
    const fragment = doc.createDocumentFragment();
    for (const edit of edits) {
      if (edit.kind === "del") {
        if (
          edit.start >= base &&
          (edit.start < end || (index === nodes.length - 1 && edit.start === end))
        ) {
          const mark = doc.createElement("del");
          mark.textContent = edit.text;
          fragment.append(mark);
        }
      } else {
        const start = Math.max(base, edit.start),
          finish = Math.min(end, edit.end);
        if (finish <= start) continue;
        const text = edit.text.slice(start - edit.start, finish - edit.start);
        if (edit.kind === "ins") {
          const mark = doc.createElement("ins");
          mark.textContent = text;
          fragment.append(mark);
        } else appendWithFormats(fragment, text, start, formats);
      }
    }
    node.replaceWith(fragment);
    base = end;
  }
}

/** 真实区块的只读修订画布；父页只控制选择，不创建可编辑视图或执行插件。 */
export function VisualRevisionCanvas(props: VisualRevisionCanvasProps) {
  const frame = useRef<HTMLIFrameElement>(null);
  const rail = useRef<HTMLElement>(null);
  const latest = useRef(props);
  latest.current = props;
  const cleanup = useRef<(() => void) | null>(null);
  const painted = useRef<{ doc: Document; snapshot: VisualRevisionSnapshot; showChanges: boolean } | null>(null);
  const previewCache = useRef<{
    app: VisualRevisionCanvasProps["app"];
    clients: WeakMap<VisualRevisionSnapshot, PreviewClient>;
  } | null>(null);

  const select = () => {
    const doc = frame.current?.contentDocument;
    if (!doc) return;
    for (const block of doc.querySelectorAll<HTMLElement>("[data-revision-block]")) {
      const selected = block.dataset.revisionBlock === latest.current.selectedBlockId;
      block.classList.toggle("is-selected", selected);
    }
    for (const marker of rail.current?.querySelectorAll<HTMLElement>("[data-revision-rail-block]") ?? []) {
      if (marker.dataset.revisionRailBlock === latest.current.selectedBlockId)
        marker.setAttribute("aria-current", "true");
      else marker.removeAttribute("aria-current");
    }
  };

  const populate = () => {
    cleanup.current?.();
    const doc = frame.current?.contentDocument;
    const changeRail = rail.current;
    if (!doc?.head || !doc.body || !changeRail) return;
    const { app, snapshot, previous, rows, showChanges, contentTitle, design, centerDesign } = latest.current;
    const old = painted.current;
    const scrolling = doc.documentElement;
    const previousScroll = scrolling.scrollTop;
    // 显隐标记会重排长文，用第一条还在视窗内的区块保持阅读位置。
    const keepPosition = old?.doc === doc && old.snapshot === snapshot && old.showChanges !== showChanges && previousScroll > 0;
    const anchor = keepPosition ? Array.from(doc.querySelectorAll<HTMLElement>("[data-revision-block]")).find(block =>
      block.dataset.revisionChange !== "removed" && block.getBoundingClientRect().bottom > 0,
    ) : undefined;
    const anchorTop = anchor?.getBoundingClientRect().top;
    changeRail.hidden = !showChanges;
    painted.current = { doc, snapshot, showChanges };
    const codec = app.store.canvas.codec;
    const source = document.implementation.createHTMLDocument("");
    const canvas = source.createElement("main");
    canvas.className = contentTitle === undefined ? "npe-canvas" : "npe-canvas npe-revision-content";
    if (design) {
      canvas.classList.add("npe-revision-design");
      if (centerDesign) canvas.classList.add("is-centered");
      if (design === "navigation") canvas.classList.add("is-navigation");
    } else {
      const title = source.createElement("h1");
      title.className = "npe-revision-title";
      title.textContent = contentTitle ?? snapshot.title;
      canvas.append(title);
    }
    const body = source.createElement(design === "navigation" ? "nav" : "div");
    if (design === "navigation" && snapshot.title) body.setAttribute("aria-label", snapshot.title);
    body.className = "npe-doc";
    canvas.append(body);
    const rowById = new Map(rows.map((row) => [row.id, row]));
    const blocks = showChanges
      ? withRemoved(
          snapshot.body.blocks,
          previous?.body.blocks ?? [],
          new Set(rows.filter((row) => row.kind === "removed").map((row) => row.id)),
        )
      : snapshot.body.blocks;
    const serializer = DOMSerializer.fromSchema(codec.schema);
    const renderedNodes = new Map<string, ProseMirrorNode>();
    const nodes = Object.fromEntries(
      Object.entries(serializer.nodes).map(([name, render]) => [
        name,
        (node: Parameters<typeof render>[0]): DOMOutputSpec => {
          const rendered = DOMSerializer.renderSpec(source, render(node));
          let element =
            rendered.dom.nodeType === 1
              ? (rendered.dom as HTMLElement)
              : source.createElement("div");
          let { contentDOM } = rendered;
          if (design === "navigation" && element.matches("span.npe-navigation-link")) {
            const link = source.createElement("a");
            for (const attribute of element.attributes) link.setAttribute(attribute.name, attribute.value);
            if (contentDOM === element) contentDOM = link;
            element = link;
          }
          if (node.attrs.id) {
            renderedNodes.set(String(node.attrs.id), node);
            element.dataset.revisionBlock = String(node.attrs.id);
            element.dataset.revisionBlockId = String(node.attrs.id);
          }
          return contentDOM ? { dom: element, contentDOM } : element;
        },
      ]),
    );
    try {
      body.append(
        new DOMSerializer(nodes, serializer.marks).serializeFragment(
          treeToDoc(codec, { ...snapshot.body, blocks }).content,
          { document: source },
        ),
      );
    } catch {
      const fallback = source.createElement("p");
      fallback.className = "npe-revision-unavailable";
      fallback.textContent = __("VisualCanvas.Unavailable");
      body.append(fallback);
    }
    const all = new Map<string, Block>();
    const collect = (items: readonly Block[]) => {
      for (const block of items) {
        all.set(block.id, block);
        collect(block.children ?? []);
      }
    };
    collect(blocks);
    let previousNodes: Map<string, ProseMirrorNode> | undefined;
    const readPrevious = (id: string) => {
      if (!previousNodes) {
        const nodes = new Map<string, ProseMirrorNode>();
        previousNodes = nodes;
        try {
          if (previous) treeToDoc(codec, previous.body).descendants(node => {
            if (node.attrs.id) nodes.set(String(node.attrs.id), node);
          });
        } catch {
          // 旧版区块无法反序列化时仍可显示当前画布和字级对比。
        }
      }
      return previousNodes.get(id);
    };
    for (const element of body.querySelectorAll<HTMLElement>("[data-revision-block]")) {
      const id = element.dataset.revisionBlock!;
      const block = all.get(id),
        row = rowById.get(id);
      element.dataset.revisionChange = row?.kind ?? "same";
      element.setAttribute("aria-label", showChanges && row && row.kind !== "same" ? changeDescription(row) : row?.title ?? block?.type ?? "");
      if (block && ["core/html", "core/freeform"].includes(block.type)) {
        element.replaceChildren(
          ...cleanFragment(source, String(block.attrs?.html ?? "")).childNodes,
        );
      }
      if (block?.type === "core/gallery") {
        const grid = element.querySelector(".npe-gallery__grid");
        for (const item of Array.isArray(block.attrs?.items) ? block.attrs.items : []) {
          if (!item || typeof item !== "object") continue;
          const media = item as Record<string, unknown>;
          const img = source.createElement("img");
          img.src = String(media.url ?? media.src ?? "");
          img.alt = String(media.alt ?? "");
          grid?.append(img);
        }
      }
      if (
        block &&
        (!codec.definitions.has(block.type) ||
          !block.type.startsWith("core/") ||
          ["core/embed"].includes(block.type))
      ) {
        const notice = source.createElement("p");
        notice.className = "npe-revision-unavailable";
        notice.textContent = __("VisualCanvas.Unavailable");
        element.append(notice);
      }
      if (showChanges && row?.kind === "changed" && row.text &&
          !element.matches("a.npe-navigation-link") && !element.querySelector("[data-revision-block]")) {
        const caption = element.querySelector<HTMLElement>("figcaption");
        const formats = revisionFormats(readPrevious(id), renderedNodes.get(id), row.text);
        markText(caption ?? element, row.text, formats);
      }
    }
    sanitize(canvas);
    // 清洗后才给区块加可访问选择入口，避免历史 tabindex 进入键盘顺序。
    for (const element of canvas.querySelectorAll<HTMLElement>("[data-revision-block]"))
      element.tabIndex = 0;
    doc.head.replaceChildren();
    const csp = doc.createElement("meta");
    csp.httpEquiv = "Content-Security-Policy";
    csp.content = POLICY;
    doc.head.append(csp);
    doc.documentElement.lang = app.context.locale;
    doc.documentElement.dir = document.documentElement.dir || "ltr";
    // 外壳上定义的令牌不会跨 iframe 继承，复制当前可信主题的实际值。
    const inherited = frame.current ? getComputedStyle(frame.current) : null;
    for (const token of [
      "--npa-wp-canvas-text",
      "--npa-wp-canvas-font",
      "--npa-wp-canvas-font-weight",
      "--npa-wp-canvas-letter-spacing",
      "--npa-wp-canvas-content-width",
      "--npa-wp-canvas-title-size",
      "--npa-wp-canvas-title-line-height",
      "--npa-wp-canvas-font-size",
      "--npa-wp-canvas-line-height",
      "--npa-wp-canvas-block-gap",
      "--npa-wp-revision-changed",
      "--npa-wp-revision-added-text",
      "--npa-wp-danger",
      "--npa-wp-accent",
    ]) {
      const value = inherited?.getPropertyValue(token).trim();
      if (value) doc.documentElement.style.setProperty(token, value);
    }
    for (const sheet of document.querySelectorAll<HTMLLinkElement>('link[rel="stylesheet"]')) {
      if (new URL(sheet.href, document.baseURI).origin !== location.origin) continue;
      const link = doc.createElement("link");
      link.rel = "stylesheet";
      link.href = sheet.href;
      doc.head.append(link);
    }
    for (const sheet of document.querySelectorAll("style")) {
      const style = doc.createElement("style");
      style.textContent = sheet.textContent;
      doc.head.append(style);
    }
    const style = doc.createElement("style");
    style.textContent = STYLE;
    doc.head.append(style);
    doc.body.className = showChanges ? "show-changes" : "";
    doc.body.replaceChildren(doc.importNode(canvas, true));
    if (doc.body.querySelector("[data-revision-format]")) {
      const formatLabels = {
        added: __("VisualCanvas.FormatAdded"),
        removed: __("VisualCanvas.FormatRemoved"),
        changed: __("VisualCanvas.FormatChanged"),
      };
      for (const [format, label] of Object.entries(formatLabels)) {
        const description = doc.createElement("span");
        description.id = `npe-revision-format-${format}`;
        description.textContent = label;
        description.hidden = true;
        doc.body.prepend(description);
      }
    }
    if (keepPosition) {
      const target = anchor && Array.from(doc.querySelectorAll<HTMLElement>("[data-revision-block]")).find(block =>
        block.dataset.revisionBlock === anchor.dataset.revisionBlock,
      );
      scrolling.scrollTop = target && anchorTop !== undefined
        ? scrolling.scrollTop + target.getBoundingClientRect().top - anchorTop : previousScroll;
    }
    const disposeRail = showChanges ? createChangeRail(doc, changeRail, rows, id => latest.current.onSelectBlock(id)) : () => {};
    if (previewCache.current?.app !== app) previewCache.current = { app, clients: new WeakMap() };
    const clients = previewCache.current.clients;
    const clientFor = (revision: VisualRevisionSnapshot) => {
      let client = clients.get(revision);
      if (!client) {
        client = revisionPreviewClient(app, revision);
        clients.set(revision, client);
      }
      return client;
    };
    const pending = new Map<HTMLElement, AbortController>();
    const completed = new Set<HTMLElement>();
    let active = true;
    const renderPlugin = (element: HTMLElement) => {
      if (!active || pending.has(element) || completed.has(element)) return;
      const id = element.dataset.revisionBlock!;
      const revision = rowById.get(id)?.kind === "removed" ? previous : snapshot;
      if (!revision) return;
      // 对比树会插入旧子块；请求始终使用对应快照原始区块，不能把两版混进渲染器。
      const find = (blocks: readonly Block[]): Block | undefined => {
        for (const candidate of blocks) {
          if (candidate.id === id) return candidate;
          const child = find(candidate.children ?? []);
          if (child) return child;
        }
        return undefined;
      };
      const block = find(revision.body.blocks);
      if (!block) return;
      const controller = new AbortController();
      pending.set(element, controller);
      element.setAttribute("aria-busy", "true");
      const unavailable = () => {
        if (element.querySelector(".npe-revision-unavailable")) return;
        const notice = doc.createElement("p");
        notice.className = "npe-revision-unavailable";
        notice.textContent = __("VisualCanvas.Unavailable");
        element.append(notice);
      };
      void clientFor(revision)
        .render(block, controller.signal)
        .then(
          (result) => {
            if (!active || controller.signal.aborted || !element.isConnected) return;
            const fragment = cleanFragment(source, result.html);
            if (
              !fragment.textContent?.trim() &&
              !fragment.querySelector("img,video,audio,hr,table")
            ) {
              unavailable();
              return;
            }
            // 只导入清洗后的内容，保留由画布生成的外层 ID、选择状态和定位入口。
            element.replaceChildren(
              ...Array.from(fragment.childNodes).map((node) => doc.importNode(node, true)),
            );
            element.classList.remove("npe-atom", "npe-unknown");
            completed.add(element);
            doc.defaultView?.dispatchEvent(new Event("resize"));
          },
          () => {
            if (active && !controller.signal.aborted) unavailable();
          },
        )
        .catch(() => {
          if (active && !controller.signal.aborted) unavailable();
        })
        .finally(() => {
          if (pending.get(element) !== controller) return;
          pending.delete(element);
          if (active && !controller.signal.aborted) element.removeAttribute("aria-busy");
        });
    };
    const Observer = doc.defaultView?.IntersectionObserver ?? globalThis.IntersectionObserver;
    const visibility =
      typeof Observer === "function"
        ? new Observer((entries) => {
            for (const entry of entries) {
              const element = entry.target as HTMLElement;
              if (entry.isIntersecting) renderPlugin(element);
              else {
                pending.get(element)?.abort();
                pending.delete(element);
                element.removeAttribute("aria-busy");
              }
            }
          })
        : null;
    for (const element of doc.querySelectorAll<HTMLElement>("[data-revision-block]")) {
      const block = all.get(element.dataset.revisionBlock!);
      const definition = block ? codec.definitions.get(block.type) : null;
      if (
        !block ||
        block.type.startsWith("core/") ||
        !["renderer", "liquid"].includes(definition?.render ?? "none")
      )
        continue;
      if (visibility) visibility.observe(element);
      else renderPlugin(element);
    }
    const handle = (event: Event) => {
      const target = event.target as Element | null;
      if (event.type === "keydown" && !["Enter", " "].includes((event as KeyboardEvent).key))
        return;
      event.preventDefault();
      const block = target?.closest<HTMLElement>("[data-revision-block]");
      if (block?.dataset.revisionBlock) {
        block.focus();
        latest.current.onSelectBlock(block.dataset.revisionBlock);
      }
    };
    const prevent = (event: Event) => event.preventDefault();
    doc.addEventListener("click", handle, true);
    doc.addEventListener("keydown", handle, true);
    doc.addEventListener("submit", prevent, true);
    doc.addEventListener("auxclick", prevent, true);
    doc.addEventListener("dragstart", prevent, true);
    cleanup.current = () => {
      active = false;
      visibility?.disconnect();
      for (const controller of pending.values()) controller.abort();
      pending.clear();
      disposeRail();
      doc.removeEventListener("click", handle, true);
      doc.removeEventListener("keydown", handle, true);
      doc.removeEventListener("submit", prevent, true);
      doc.removeEventListener("auxclick", prevent, true);
      doc.removeEventListener("dragstart", prevent, true);
    };
    select();
  };

  useLayoutEffect(() => {
    populate();
    return () => cleanup.current?.();
  }, [props.app, props.snapshot, props.previous, props.rows, props.showChanges, props.contentTitle, props.design, props.centerDesign]);
  useLayoutEffect(select, [props.selectedBlockId]);
  return (
    <>
      <iframe
        ref={frame}
        class="npe-visual-revision-canvas"
        title={__("VisualCanvas.Title")}
        sandbox="allow-same-origin"
        referrerPolicy="no-referrer"
        srcDoc={SHELL}
        onLoad={populate}
        style={{
          display: "block",
          flex: "1 1 0%",
          width: "100%",
          minWidth: "0",
          height: "100%",
          minHeight: "400px",
          border: "0",
          borderRadius: "0",
          boxShadow: "none",
          outline: "none",
          background: "#fff",
        }}
      />
      <nav ref={rail} class="npe-revision-rail" aria-label={__("VisualCanvas.Changes")} hidden />
    </>
  );
}
