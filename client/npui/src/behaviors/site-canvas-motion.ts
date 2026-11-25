const canvasMark = "data-np-canvas-motion-frame";
const sidebarMark = "data-np-canvas-motion-sidebar";
const directoryMark = "data-np-canvas-motion-directory";
let activeCanvas: { transition: ViewTransition; clear: () => void } | undefined;

export function siteCanvasMotionActive(): boolean {
  return activeCanvas !== undefined;
}

function canvasMode(url: URL): "preview" | "editor" | undefined {
  if (url.pathname === "/admin/site-editor/templates/edit" ||
    /^\/admin\/(?:pages|content\/page)\/\d+$/.test(url.pathname) && url.searchParams.get("editor") === "block") {
    return "editor";
  }
  if (/^\/admin\/site-editor(?:\/(?:pages|templates))?$/.test(url.pathname)) return "preview";
}

function visibleCanvas(mode: "preview" | "editor"): HTMLElement | undefined {
  const selector = mode === "editor" ? ".npe-app:has(.npe-app__content)" : "[data-site-page-canvas]:has(iframe)";
  const frame = document.querySelector<HTMLElement>(selector);
  if (frame?.getClientRects().length) return frame;
}

/** 用同页导航两端的实际画布几何，保留编辑器、预览和历史各自的路由。 */
export function animateSiteCanvas(from: URL, to: URL, navigate?: () => void, previewLink = false): boolean {
  const fromMode = canvasMode(from);
  const toMode = canvasMode(to);
  if (!fromMode || !toMode || fromMode === toMode || (fromMode === "preview" && navigate && !previewLink) ||
    typeof document.startViewTransition !== "function" ||
    !CSS.supports("selector(:active-view-transition-type(np-site-canvas))") ||
    !matchMedia("(min-width: 783px) and (prefers-reduced-motion: no-preference)").matches) return false;
  const source = visibleCanvas(fromMode);
  if (!source) return false;

  activeCanvas?.transition.skipTransition();
  activeCanvas?.clear();
  const marked = new Map<HTMLElement, string>();
  const mark = (frame: HTMLElement, mode: "preview" | "editor") => {
    marked.set(frame, canvasMark);
    if (mode === "preview") {
      const shell = frame.closest(".pg-site-editor");
      const sidebar = shell?.querySelector<HTMLElement>(".pg-site-editor__sidebar");
      const directory = shell?.querySelector<HTMLElement>(".pg-site-editor__pages, .pg-site-editor__directory");
      if (sidebar?.getClientRects().length) marked.set(sidebar, sidebarMark);
      if (directory?.getClientRects().length) marked.set(directory, directoryMark);
    }
    for (const [element, name] of marked) element.setAttribute(name, "");
  };
  const clear = () => {
    for (const [element, name] of marked) element.removeAttribute(name);
    marked.clear();
  };
  mark(source, fromMode);

  const transition = document.startViewTransition({
    types: ["np-site-canvas"],
    update: () => {
      clear();
      if (activeCanvas?.transition !== transition) return;
      return new Promise<void>((resolve) => {
        const observer = new MutationObserver(find);
        const timeout = window.setTimeout(() => {
          transition.skipTransition();
          done();
        }, 1400);
        function done() {
          observer.disconnect();
          document.removeEventListener("load", find, true);
          window.clearTimeout(timeout);
          resolve();
        }
        const destinationMode = toMode;
        function find() {
          if (activeCanvas?.transition !== transition) { done(); return; }
          if (location.pathname !== to.pathname) return;
          const destination = visibleCanvas(destinationMode);
          if (!destination) return;
          if (destinationMode === "preview") {
            const iframe = destination.querySelector("iframe");
            if (iframe?.contentDocument?.URL === "about:blank" || iframe?.contentDocument?.readyState !== "complete") return;
          }
          mark(destination, destinationMode);
          done();
        }
        observer.observe(document.body, { childList: true, subtree: true });
        document.addEventListener("load", find, true);
        navigate?.();
        find();
      });
    },
  });
  activeCanvas = { transition, clear };
  void transition.ready.catch(() => undefined);
  const finish = () => {
    clear();
    if (activeCanvas?.transition === transition) activeCanvas = undefined;
  };
  void transition.finished.then(finish, finish);
  return true;
}
