/**
 * `@netpress/editor`：后台 JS 应用页的入口，默认导出 mount(el, ctx)。
 * 启动时从 GET {apiBase}/blocks 取区块定义（取不到就用内置的核心区块镜像），再起外壳（工具条 + 画布 + 浮层）；
 * 宿主把区块树放在 `data-np-body` 指向的 textarea 里，编辑器写回去并触发 input 事件（与第 3 周编辑器的契约相同）。
 */
import { __, createPreviewClient, sprintf, type BlockTree } from "@netpress/editor-sdk";
import { h, render } from "preact";
import { createCanvas, type Canvas } from "./canvas/create";
import type { MountContext } from "./context";
import { mountSiteIdentity } from "./app/site-identity-workspace";
import type { BlockDefinition } from "./schema/definitions";
import { loadCatalog } from "./schema/load";
import { createBindingModules } from "./plugins/binding-modules";
import { loadPalette } from "./inspector/palette";
import { createAutosave, interceptPreview, type Autosave } from "./autosave/autosave";
import type { PluginSupport } from "./canvas/views";
import { createMediaService, nullMediaService, type MediaService } from "./media/service";
import { createPatternService, nullPatternService, type PatternService } from "./patterns/service";
import { createModuleRegistry } from "./plugins/modules";
import { createAnnouncer } from "./ui/announce";
import { EditorShell } from "./ui/EditorShell";
import { createStore, type EditorStore } from "./ui/store";
import "./editor.css";
// 外壳的样式要排在画布老样式后面（同优先级时后面的赢）
import { readPageData } from "./app/data";
import { mountApp } from "./app/mount";

export type { MountContext } from "./context";

export { mountStyleColorPicker } from "./style-color-picker";

function readTree(textarea: HTMLTextAreaElement | null): BlockTree | null {
  if (!textarea || !textarea.value.trim()) return null;
  try {
    return JSON.parse(textarea.value) as BlockTree;
  } catch {
    return null;
  }
}

/** createEditor 的可选项。 */
export interface EditorOptions {
  /** 检查器放哪；没有就不画检查器。 */
  readonly inspectorHost?: HTMLElement | null | undefined;
  /** 媒体服务；不给就按上下文建（没有上下文用空服务）。测试里换成假的。 */
  readonly media?: MediaService | undefined;
  /** 正在编辑的内容（服务端预览的上下文）；新建时 id 为 null。 */
  readonly content?: { readonly id: number | null; readonly type: string | null } | undefined;
  /** 插件区块的依赖；不给就按上下文建（没有上下文就没有，插件区块画成静态占位）。测试里换成假的。 */
  readonly plugins?: PluginSupport | undefined;
  /** 样板服务；不给就按上下文建（没有上下文用空服务）。测试里换成假的。 */
  readonly patterns?: PatternService | undefined;
}

/** 按宿主上下文建插件区块的依赖。 */
export function createPluginSupport(
  context: MountContext,
  content: { readonly id: number | null; readonly type: string | null } = { id: null, type: null },
  bindingEditors: Readonly<Record<string, string>> = {},
): PluginSupport {
  return {
    bindingModules: createBindingModules(bindingEditors),
    preview: createPreviewClient({
      apiBase: context.apiBase,
      csrf: context.csrf,
      contentId: content.id,
      contentType: content.type,
    }),
    modules: createModuleRegistry(),
    host: {
      apiBase: context.apiBase,
      csrf: context.csrf,
      locale: context.locale,
      user: context.user,
      get contentId() { return content.id; },
      contentType: content.type,
    },
  };
}

/** 起好的编辑器：画布句柄 + 状态源。 */
export interface Editor extends Canvas {
  readonly store: EditorStore;
}

/** 在挂载点里起编辑器（外壳 + 画布），同步给的定义；供入口与测试用。 */
export function createEditor(
  element: HTMLElement,
  definitions: readonly BlockDefinition[],
  textarea: HTMLTextAreaElement | null,
  context: MountContext | null = null,
  options: EditorOptions = {},
): Editor {
  element.classList.add("npe-editor");
  const canvasHost = document.createElement("div");
  let store: EditorStore | null = null;
  // 播报区先建（画布里的上传 / 节点视图也要播报）；Preact 接管的是自己的容器，播报区放在它旁边
  const announcer = createAnnouncer(element);
  const media =
    options.media ??
    (context
      ? createMediaService(context, undefined, options.content?.id ?? null)
      : nullMediaService);
  const plugins =
    options.plugins ?? (context ? createPluginSupport(context, options.content) : undefined);
  const patterns =
    options.patterns ??
    (context
      ? createPatternService(context, {
          contentId: options.content?.id ?? null,
          contentType: options.content?.type ?? null,
        })
      : nullPatternService);
  const canvas = createCanvas(canvasHost, {
    definitions,
    tree: readTree(textarea),
    media,
    plugins,
    patterns,
    announce: announcer.announce,
    onChange(tree) {
      if (!textarea) return;
      textarea.value = JSON.stringify(tree);
      textarea.dispatchEvent(new Event("input", { bubbles: true }));
    },
    onTransaction(transaction) {
      store?.notify(transaction);
    },
  });
  store = createStore(canvas, context, media);
  // 自动保存与「预览先存后看」（第 9 周）：已存在的内容才有；冲突对话框开着时先把这版存上（给「对比两个版本」用）
  let autosave: Autosave | null = null;
  let unintercept = () => {};
  const form = textarea?.form ?? null;
  if (context && options.content?.id && options.content.type) {
    const saver = createAutosave({
      context,
      content: { id: options.content.id, type: options.content.type },
      getTree: () => canvas.getTree(),
      form,
      announce: announcer.announce,
    });
    autosave = saver;
    const unsubscribe = store.subscribe((transaction) => {
      if (transaction?.docChanged) saver.markChanged();
    });
    const stopPreview = form ? interceptPreview(form, saver) : () => {};
    unintercept = () => {
      unsubscribe();
      stopPreview();
    };
    if (document.getElementById("np-edit-conflict")) {
      saver.markChanged();
      void saver.flush();
    }
  }
  const shellHost = document.createElement("div");
  shellHost.className = "npe-shell";
  element.appendChild(shellHost);
  render(
    h(EditorShell, {
      store,
      canvasHost,
      root: element,
      announce: announcer.announce,
      inspectorHost: options.inspectorHost ?? null,
    }),
    shellHost,
  );
  if (context) void loadPalette(context.apiBase).then((palette) => store?.setPalette(palette));
  const setTree = canvas.setTree;
  return {
    ...canvas,
    store,
    setTree(tree) {
      setTree(tree);
      store?.notify();
    },
    destroy() {
      unintercept();
      autosave?.destroy();
      render(null, shellHost);
      canvas.destroy();
      announcer.destroy();
      canvasHost.remove();
      shellHost.remove();
      if (options.inspectorHost) render(null, options.inspectorHost);
      element.classList.remove("npe-editor");
    },
  };
}

/** 画布样式表（当前主题，选择器改写到 .npe-canvas 下）：挂一次，卸载时拿掉。 */
function ensureStylesheet(href: string): () => void {
  const existing = document.head.querySelector<HTMLLinkElement>(
    `link[data-npe-canvas][href="${href}"]`,
  );
  if (existing) return () => {};
  const link = document.createElement("link");
  link.rel = "stylesheet";
  link.href = href;
  link.setAttribute("data-npe-canvas", "");
  document.head.appendChild(link);
  return () => {
    if (link.hasAttribute("data-npe-canvas") && link.getAttribute("href") === href) link.remove();
  };
}

/** 挂载编辑器；返回卸载函数。定义是异步取的，卸载早于取回时画布不再创建。 */
export default function mount(element: HTMLElement, context: MountContext): () => void {
  if (element.hasAttribute("data-site-identity")) return mountSiteIdentity(element, context);
  // 区块编辑页（WordPress 式外壳，文章走 REST）：页面上带 script#np-editor-data
  const page = readPageData();
  if (page) {
    const canvasStyle = element.dataset.npCanvasStyle ?? "";
    const removeStylesheet = canvasStyle ? ensureStylesheet(canvasStyle) : () => {};
    const unmount = mountApp(element, context, page, loadCatalog);
    return () => {
      unmount();
      removeStylesheet();
    };
  }
  const selector = element.dataset.npBody ?? "";
  const textarea = selector ? document.querySelector<HTMLTextAreaElement>(selector) : null;
  const inspectorSelector = element.dataset.npInspector ?? "";
  const inspectorHost = inspectorSelector
    ? document.querySelector<HTMLElement>(inspectorSelector)
    : null;
  const canvasStyle = element.dataset.npCanvasStyle ?? "";
  const removeStylesheet = canvasStyle ? ensureStylesheet(canvasStyle) : () => {};
  // 正在编辑的内容：插件区块的服务端预览要知道它在哪篇内容里
  const contentId = Number(element.dataset.npContentId ?? "");
  const content = {
    id: Number.isFinite(contentId) && contentId > 0 ? contentId : null,
    type: element.dataset.npContentType || null,
  };
  let editor: Editor | null = null;
  let disposed = false;
  const load = () => {
    void loadCatalog(context.apiBase).then(
      (catalog) => {
        if (disposed || !element.isConnected) return;
        const plugins = createPluginSupport(context, content, catalog.bindingEditors);
        editor = createEditor(element, catalog.items, textarea, context, { inspectorHost, content, plugins });
      },
      (error: unknown) => {
        if (disposed || !element.isConnected) return;
        console.error("[editor] 打开编辑器失败", error); // i18n: ignore — 开发者诊断。
        const note = document.createElement("p");
        note.className = "np-banner np-banner--danger npe-app-error";
        note.setAttribute("role", "alert");
        note.textContent = sprintf(
          __("Mount.CouldNotOpenTheEditor"),
          error instanceof Error ? error.message : String(error),
        );
        const retry = document.createElement("button");
        retry.type = "button";
        retry.className = "np-btn np-btn--sm";
        retry.textContent = __("Preview.Retry");
        retry.addEventListener("click", () => {
          retry.disabled = true;
          load();
        });
        note.append(" ", retry);
        element.replaceChildren(note);
      },
    );
  };
  load();
  return () => {
    disposed = true;
    editor?.destroy();
    editor = null;
    removeStylesheet();
  };
}

export { createCanvas } from "./canvas/create";
export { loadDefinitions } from "./schema/load";
export { CORE_BLOCKS } from "./schema/definitions";
