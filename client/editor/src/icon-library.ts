import { apiFetch, type BlockEditContext } from "@netpress/editor-sdk";
import type { EditorView } from "prosemirror-view";

export interface LibraryIcon {
  readonly name: string;
  readonly label: string;
  readonly content: string;
  readonly collection: string;
}
export interface IconCollection {
  readonly slug: string;
  readonly label: string;
  readonly description: string;
}
/** 每个画布共享目录及在途请求；搜索只在已取回的集合内进行。 */
export class IconLibrary {
  private readonly requests = new Map<string, Promise<unknown>>();
  constructor(private readonly context?: Pick<BlockEditContext, "apiBase" | "csrf">) {}
  private get<T>(path: string): Promise<T> {
    let request = this.requests.get(path);
    if (!request) {
      const context = this.context ?? {
        apiBase: "/api/v1",
        csrf: { header: "X-CSRF-TOKEN", token: "" },
      };
      request = apiFetch<T>(context, `${context.apiBase}${path}`).catch((error: unknown) => {
        this.requests.delete(path);
        throw error;
      });
      this.requests.set(path, request);
    }
    return request as Promise<T>;
  }
  collections() {
    return this.get<readonly IconCollection[]>("/icon-collections");
  }
  icons(collection: string) {
    return this.get<readonly LibraryIcon[]>(
      `/icons${collection ? `?collection=${encodeURIComponent(collection)}` : ""}`,
    );
  }
  icon(name: string) {
    const parts = name.split("/");
    if (
      parts.length !== 2 ||
      parts.some((part) => part.length > 100 || !/^[a-z0-9](?:[a-z0-9_-]*[a-z0-9])?$/.test(part))
    )
      return Promise.resolve(null);
    return this.get<LibraryIcon>(
      `/icons/${parts.map((part) => encodeURIComponent(part)).join("/")}`,
    );
  }
}
const libraries = new WeakMap<EditorView, IconLibrary>();
export function iconLibrary(
  view: EditorView,
  context?: Pick<BlockEditContext, "apiBase" | "csrf">,
): IconLibrary {
  let library = libraries.get(view);
  if (!library) {
    library = new IconLibrary(context);
    libraries.set(view, library);
  }
  return library;
}
/** 仅将目录中的惰性 SVG 图形节点导入文档，不提供 HTML 执行入口。 */
export function iconSvg(content: string): SVGSVGElement | null {
  const parsed = new DOMParser().parseFromString(content, "image/svg+xml");
  const root = parsed.documentElement;
  const tags = new Set([
    "svg",
    "g",
    "path",
    "rect",
    "circle",
    "ellipse",
    "line",
    "polyline",
    "polygon",
    "title",
    "desc",
    "defs",
    "clipPath",
    "mask",
    "linearGradient",
    "radialGradient",
    "stop",
  ]);
  if (root.localName !== "svg" || parsed.querySelector("parsererror")) return null;
  for (const node of [root, ...root.querySelectorAll("*")]) {
    if (node.namespaceURI !== "http://www.w3.org/2000/svg" || !tags.has(node.localName))
      return null;
    for (const attr of [...node.attributes]) {
      if (
        /^on/i.test(attr.name) ||
        /href/i.test(attr.name) ||
        attr.name === "style" ||
        /(?:url\s*\(|javascript:|data:)/i.test(attr.value)
      )
        return null;
    }
  }
  return document.importNode(root, true) as unknown as SVGSVGElement;
}
