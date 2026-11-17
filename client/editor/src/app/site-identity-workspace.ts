import { __ } from "@netpress/editor-sdk";
import { siteWorkspace } from "../../../site-workspace";
import type { MountContext } from "../context";
import { createMediaService } from "../media/service";
import { workspaceSiteServices } from "./workspace-template-part";

/** 设计页沿用区块编辑器的站点标识草稿与分项保存。 */
export function mountSiteIdentity(root: HTMLElement, context: MountContext): () => void {
  const controller = new AbortController();
  const { signal } = controller;
  const store = workspaceSiteServices(context).siteIdentity;
  const media = createMediaService(context);
  const fields = root.querySelector<HTMLFieldSetElement>("[data-identity-fields]")!;
  const inputs = [...root.querySelectorAll<HTMLInputElement>("[data-identity-field]")];
  const form = root.querySelector<HTMLFormElement>("[data-identity-preview]")!;
  const workspace = siteWorkspace();
  const selectedStyles = () => workspace.stylePreviews.get(form.dataset.previewTheme ?? "")?.();
  let styleDraft = selectedStyles();
  const frame = root.querySelector<HTMLIFrameElement>("[data-identity-preview-frame]")!;
  const errors = root.querySelector<HTMLElement>("[data-identity-error]")!;
  const handle = root.querySelector<HTMLElement>("[data-identity-resize]")!;
  const mobile = window.matchMedia("(max-width: 782px)");
  const mediaLookups = new Map<HTMLInputElement, symbol>();
  let timer = 0;
  let previewRequest: AbortController | undefined;
  let loaded = false;

  const feedback = (node: HTMLElement, text: string) => {
    node.textContent = text;
    node.hidden = text === "";
  };
  const cancelPreview = () => {
    window.clearTimeout(timer);
    previewRequest?.abort();
    previewRequest = undefined;
  };

  const postPreview = async (request: AbortController) => {
    try {
      const action = form.getAttribute("action");
      if (request.signal.aborted || !action || form.method !== "post" || !form.isConnected) return;
      const endpoint = new URL(action, location.href);
      if (endpoint.protocol !== location.protocol || endpoint.origin !== location.origin) return;
      const body = new URLSearchParams();
      for (const [name, value] of styleDraft ?? []) body.append(name, value);
      body.delete("_handler");
      for (const [name, value] of new FormData(form)) {
        if (typeof value === "string") body.set(name, value);
      }
      const { name, description, logoId, iconId } = store.get();
      body.set("name", name);
      body.set("description", description);
      body.set("logoId", String(logoId));
      body.set("iconId", String(iconId));
      const response = await fetch(endpoint, { method: "POST", body, signal: request.signal, redirect: "error" });
      if (!response.ok || request.signal.aborted) return;
      const html = await response.text();
      const preview = frame.contentDocument;
      if (request.signal.aborted || !preview || !form.isConnected) return;
      const base = document.createElement("base");
      base.href = endpoint.href;
      // 更新沙箱里的文档，避免 iframe 的 POST 导航占用编辑器的浏览历史。
      preview.open();
      preview.write(html.replace(/<head(?:\s[^>]*)?>/i, (head) => head + base.outerHTML));
      preview.close();
    } catch {
      // 请求失败时保留上一帧预览。
    } finally {
      if (previewRequest === request) previewRequest = undefined;
    }
  };

  const schedulePreview = () => {
    cancelPreview();
    if (mobile.matches || !store.get().editable) return;
    const request = new AbortController();
    previewRequest = request;
    timer = window.setTimeout(() => {
      const show = () => { void postPreview(request); };
      if (frame.contentDocument?.URL === "about:blank" && frame.getAttribute("src")) {
        // 等初始首页导航完成，避免后到的首页盖住草稿。
        frame.addEventListener("load", show, { once: true, signal: request.signal });
      } else show();
    }, 250);
  };

  const syncMedia = (input: HTMLInputElement, id: number) => {
    if (Number(input.value) === id) return;
    const field = input.closest("[data-np-media-field]");
    if (!field) return;
    const hydrate = (detail: { id: number; name: string; url?: string } | null) => {
      field.dispatchEvent(new CustomEvent("np:media-field-hydrate", { bubbles: true, detail }));
    };
    mediaLookups.delete(input);
    hydrate(id === 0 ? null : { id, name: "" });
    if (id === 0) return;
    const lookup = Symbol();
    mediaLookups.set(input, lookup);
    void media.get(id).then(item => {
      if (signal.aborted || !field.isConnected || mediaLookups.get(input) !== lookup || Number(input.value) !== id) return;
      mediaLookups.delete(input);
      if (item) hydrate({ id, name: item.title, url: item.variants?.medium?.url ?? item.url });
    });
  };

  const draw = () => {
    const draft = store.get();
    if (!draft.loaded) return;
    for (const input of inputs) {
      const field = input.dataset.identityField;
      if (field === "logoId" || field === "iconId") syncMedia(input, draft[field]);
      else if ((field === "name" || field === "description") && input.value !== draft[field]) input.value = draft[field];
    }
    fields.disabled = !draft.editable;
    if (loaded || store.pending.length || styleDraft) schedulePreview();
    loaded = true;
  };

  const unsubscribe = store.subscribe(draw);
  workspace.events.addEventListener("change", () => {
    const styles = selectedStyles();
    if (styles === styleDraft) return;
    styleDraft = styles;
    if (loaded) schedulePreview();
  }, { signal });
  draw();
  void store.load().then(() => {
    if (!signal.aborted && mobile.matches) inputs[0]?.focus();
  }, () => {
    if (!signal.aborted) feedback(errors, __("Comments.NothingWasSaved"));
  });

  root.addEventListener("input", (event) => {
    const input = event.target;
    if (!(input instanceof HTMLInputElement) || !loaded) return;
    const field = input.dataset.identityField;
    if (field === "logoId" || field === "iconId") {
      mediaLookups.delete(input);
      store.edit(field, Number(input.value));
    } else if (field === "name" || field === "description") {
      store.edit(field, input.value);
    }
  }, { signal });

  const min = Number(handle.getAttribute("aria-valuemin"));
  const max = Number(handle.getAttribute("aria-valuemax"));
  let width = Number(handle.getAttribute("aria-valuenow"));
  const resize = (next: number) => {
    width = Math.round(Math.min(max, Math.max(min, next)));
    root.style.setProperty("--np-identity-width", `${width}px`);
    handle.setAttribute("aria-valuenow", String(width));
  };
  let drag: { id: number; start: number; width: number } | null = null;
  handle.addEventListener("pointerdown", (event) => {
    if (event.button !== 0) return;
    drag = { id: event.pointerId, start: event.clientX, width };
    handle.setPointerCapture(event.pointerId);
  }, { signal });
  handle.addEventListener("pointermove", (event) => {
    if (drag?.id === event.pointerId) resize(drag.width + event.clientX - drag.start);
  }, { signal });
  handle.addEventListener("lostpointercapture", () => { drag = null; }, { signal });
  handle.addEventListener("keydown", (event) => {
    const delta = event.shiftKey ? 40 : 10;
    const next = { ArrowLeft: width - delta, ArrowRight: width + delta, Home: min, End: max }[event.key];
    if (next === undefined) return;
    event.preventDefault();
    resize(next);
  }, { signal });

  mobile.addEventListener("change", schedulePreview, { signal });

  return () => {
    controller.abort();
    unsubscribe();
    cancelPreview();
  };
}
