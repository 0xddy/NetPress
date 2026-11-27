import { __, type BlockTree } from "@netpress/editor-sdk";
import { useEffect, useRef, useState } from "preact/hooks";
import type { DocumentPanelInfo, TaxonomyInfo } from "../data";
import type { PostRecord } from "../post";
import { useApp } from "../services";
import { PanelBody } from "../components/PanelBody";
import { cleanForSlug, decodeSlug, permalinkPreview } from "./post/format";

type FieldValue = string | boolean | readonly string[];
type FieldControl = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;
type PanelState = Pick<PostRecord, "id" | "type" | "title" | "slug" | "excerpt" | "url" | "body" | "featuredMediaId" | "featuredImageUrl" | "featuredImageAlt" | "template" | "version" | "fields" | "terms"> & {
  readonly protected: boolean;
  readonly featuredMediaUrl: string | null;
  readonly mediaRevision: number;
  readonly persistedBody: BlockTree | null;
};

type PanelContext = {
  readonly locale: string;
  readonly site: { readonly name: string; readonly url: string };
  readonly data: unknown;
  readonly session: object;
  readonly taxonomies: readonly TaxonomyInfo[];
  get(): PanelState;
  subscribe(listener: () => void): () => void;
  setField(name: string, value: FieldValue): boolean;
  editSlug(value: string): void;
  openDocumentPanel(): void;
};

type Dispose = () => void;
type PanelModule = { readonly default?: (host: HTMLElement, context: PanelContext) => void | Dispose | Promise<void | Dispose> };
const panelSessions = new WeakMap<object, { key: object; mediaRevision: number; lastMediaChange?: Event }>();

function assetUrl(source: string, doc: Document): string {
  const url = new URL(source, doc.baseURI);
  if (!source.trim() || url.origin !== doc.location.origin || !["https:", "http:"].includes(url.protocol) || url.username || url.password) {
    throw new Error("文档面板资源地址必须与后台同源"); // i18n: ignore — 开发者诊断。
  }
  return url.href;
}

function ensureStyle(source: string, doc: Document): void {
  const url = assetUrl(source, doc);
  if ([...doc.querySelectorAll<HTMLLinkElement>('link[rel="stylesheet"]')].some((link) => link.href === url)) return;
  const link = doc.createElement("link");
  link.rel = "stylesheet";
  link.href = url;
  doc.head.append(link);
}

function findControls(form: HTMLFormElement | null, name: string): FieldControl[] {
  return Array.from(form?.elements ?? []).filter((control): control is FieldControl =>
    (control instanceof HTMLInputElement || control instanceof HTMLTextAreaElement || control instanceof HTMLSelectElement) &&
    control.name === `field.${name}`);
}

function isCheckbox(input: FieldControl): input is HTMLInputElement {
  return input instanceof HTMLInputElement && input.type === "checkbox";
}

function isFlag(checkboxes: readonly HTMLInputElement[]): boolean {
  const [input] = checkboxes;
  return checkboxes.length === 1 && input?.value === "true" && !input.closest(".np-choice-list");
}

function isScalar(input: FieldControl): input is HTMLInputElement | HTMLTextAreaElement {
  return input instanceof HTMLTextAreaElement || input instanceof HTMLInputElement && ["text", "url", "email", "color", "search", "tel", "number"].includes(input.type);
}

function readField(controls: readonly FieldControl[]): FieldValue | undefined {
  const [first] = controls;
  if (!first) return undefined;
  if (controls.every(isCheckbox)) return isFlag(controls) && isCheckbox(first) ? first.checked : controls.filter(input => input.checked).map(input => input.value);
  if (controls.length !== 1) return undefined;
  if (first instanceof HTMLSelectElement) return first.multiple ? Array.from(first.selectedOptions, option => option.value) : first.value || undefined;
  return isScalar(first) ? first.value : undefined;
}

function markEmptyChoice(form: HTMLFormElement, name: string, empty: boolean): void {
  const nameWithMarker = `field.${name}.present`;
  const existing = form.elements.namedItem(nameWithMarker);
  if (existing instanceof HTMLInputElement && existing.dataset.npPanelChoice === "true") {
    existing.disabled = !empty;
  } else if (empty && !existing) {
    const marker = form.ownerDocument.createElement("input");
    marker.type = "hidden";
    marker.name = nameWithMarker;
    marker.value = "1";
    marker.dataset.npPanelChoice = "true";
    form.append(marker);
  }
}

/** 验证整组后再改；沿用服务器生成的字段类型与可选项。 */
function writeField(form: HTMLFormElement, name: string, value: FieldValue, markEmpty: boolean): boolean {
  const controls = findControls(form, name);
  const [first] = controls;
  if (!first || controls.some(control => control.matches(":disabled"))) return false;
  if (controls.every(isCheckbox)) {
    if (isFlag(controls) && isCheckbox(first)) {
      if (typeof value !== "boolean") return false;
      first.checked = value;
    } else {
      if (!Array.isArray(value) || value.some(option => !controls.some(control => control.value === option))) return false;
      for (const control of controls) control.checked = value.includes(control.value);
      markEmptyChoice(form, name, markEmpty && value.length === 0);
    }
  } else if (controls.length === 1 && first instanceof HTMLSelectElement) {
    const choices = Array.from(first.options).filter(option => !option.matches(":disabled"));
    if (first.multiple) {
      if (!Array.isArray(value) || value.some(option => !choices.some(choice => choice.value === option))) return false;
      for (const option of first.options) option.selected = value.includes(option.value);
      markEmptyChoice(form, name, markEmpty && value.length === 0);
    } else {
      if (typeof value !== "string" || !choices.some(option => option.value === value)) return false;
      first.value = value;
    }
  } else {
    if (controls.length !== 1 || !isScalar(first) || first.readOnly || typeof value !== "string") return false;
    if (first.maxLength >= 0 && value.length > first.maxLength) return false;
    if (first instanceof HTMLInputElement && first.type === "number" && value !== "" && !Number.isFinite(Number(value))) return false;
    first.value = value;
  }
  first.dispatchEvent(new Event("input", { bubbles: true }));
  first.dispatchEvent(new Event("change", { bubbles: true }));
  return true;
}

const fieldRows = new WeakMap<HTMLElement, { readonly wasHidden: boolean; owners: number }>();
const formPanels = new WeakMap<HTMLFormElement, Map<string, Dispose>>();

function hidePanelFields(form: HTMLFormElement | null, fields: readonly string[]): Dispose {
  const rows = new Set<HTMLElement>();
  for (const name of fields) {
    const controls = findControls(form, name);
    if (readField(controls) === undefined && !(controls.length === 1 && controls[0] instanceof HTMLSelectElement)) continue;
    for (const control of controls) {
      const row = control.closest<HTMLElement>(".np-field") ?? control.closest<HTMLElement>("label.np-check");
      if (row && form?.contains(row)) rows.add(row);
    }
  }
  for (const row of rows) {
    const current = fieldRows.get(row) ?? { wasHidden: row.hidden, owners: 0 };
    fieldRows.set(row, current);
    current.owners++;
    row.hidden = true;
  }
  return () => {
    for (const row of rows) {
      const current = fieldRows.get(row);
      if (!current || --current.owners !== 0) continue;
      row.hidden = current.wasHidden;
      fieldRows.delete(row);
    }
  };
}

function showPanelFallback(form: HTMLFormElement | null, panel: DocumentPanelInfo, show: boolean): void {
  if (!form) return;
  const panels = formPanels.get(form) ?? new Map<string, Dispose>();
  formPanels.set(form, panels);
  const restore = panels.get(panel.id);
  if (show) {
    restore?.();
    panels.delete(panel.id);
  } else if (!restore) {
    panels.set(panel.id, hidePanelFields(form, panel.fields));
  }
}

/** 每个面板读取当前文档；关闭侧栏不会动用于保存的原生表单。 */
function DocumentPanel({ panel, prePublish = false }: {
  readonly panel: DocumentPanelInfo;
  readonly prePublish?: boolean;
}) {
  const app = useApp();
  const host = useRef<HTMLDivElement>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    const target = host.current;
    if (!target) return;
    const source = prePublish ? panel.prePublishModule : panel.module;
    if (!source) return;
    const doc = target.ownerDocument;
    const form = app.data.metaBoxes ? doc.querySelector<HTMLFormElement>(app.data.metaBoxes.selector) : null;
    const listeners = new Set<() => void>();
    const fields = [...new Set(panel.fields)];
    let active = true;
    let dispose: void | Dispose;
    let mediaId: number | null = null;
    let mediaUrl: string | null = null;
    let mediaRequest = 0;
    const session = panelSessions.get(app) ?? { key: {}, mediaRevision: 0 };
    panelSessions.set(app, session);
    let currentDocument = app.store.state.doc;
    let body: BlockTree = app.store.canvas.getTree();

    const report = (error: unknown) => {
      console.error(`[editor] 文档面板 ${panel.id} 加载或运行失败`, error); // i18n: ignore — 开发者诊断。
      if (!prePublish) showPanelFallback(form, panel, true);
      setFailed(true);
      stop();
    };
    const notify = () => {
      if (!active) return;
      try {
        for (const listener of listeners) listener();
      } catch (error) {
        report(error);
      }
    };
    const refreshMedia = (id: number | null) => {
      if (id !== mediaId) mediaUrl = null;
      mediaId = id;
      const request = ++mediaRequest;
      if (id === null) return;
      void app.store.media.get(id).then((item) => {
        if (!active || request !== mediaRequest) return;
        const url = item?.mimeType.startsWith("image/") ? item.url : null;
        if (url === mediaUrl) return;
        mediaUrl = url;
        notify();
      }).catch(() => {});
    };
    const onPost = () => {
      const nextId = app.post.current().featuredMediaId;
      if (nextId !== mediaId) refreshMedia(nextId);
      notify();
    };
    const onMedia = (event: Event) => {
      if (session.lastMediaChange !== event) {
        session.lastMediaChange = event;
        ++session.mediaRevision;
      }
      refreshMedia(mediaId);
      notify();
    };
    const offPost = app.post.subscribe(onPost);
    const offStore = app.store.subscribe(() => {
      const doc = app.store.state.doc;
      if (currentDocument === doc) return;
      currentDocument = doc;
      body = app.store.canvas.getTree();
      notify();
    });
    form?.addEventListener("input", notify);
    form?.addEventListener("change", notify);
    app.store.media.changes?.addEventListener("change", onMedia);
    refreshMedia(app.post.current().featuredMediaId);

    function stop() {
      if (!active) return;
      active = false;
      offPost();
      offStore();
      form?.removeEventListener("input", notify);
      form?.removeEventListener("change", notify);
      app.store.media.changes?.removeEventListener("change", onMedia);
      listeners.clear();
      try {
        dispose?.();
      } catch (error) {
        console.error(`[editor] 文档面板 ${panel.id} 卸载失败`, error); // i18n: ignore — 开发者诊断。
      }
      target?.replaceChildren();
    }

    const context: PanelContext = {
      locale: app.context.locale,
      site: { name: app.data.site.name, url: app.data.site.url },
      data: panel.data,
      session: session.key,
      taxonomies: app.data.taxonomies,
      get() {
        const { id, type, title, slug: currentSlug, excerpt, url, featuredMediaId, featuredImageUrl, featuredImageAlt, template, version, password, fields: savedFields, terms } = app.post.current();
        const { record, bodyDirty } = app.post.get();
        const savedSlug = record.slug;
        const effectiveSlug = currentSlug || savedSlug;
        const slug = decodeSlug(effectiveSlug);
        const sample = slug || cleanForSlug(title);
        const address = url && effectiveSlug === savedSlug
          ? url : (sample ? permalinkPreview(app.data.permalink, encodeURIComponent(sample)) : null) ?? url;
        const visibleFields = Object.fromEntries(fields.map(name => {
          const controls = findControls(form, name);
          return [name, controls.length ? readField(controls) : savedFields[name]];
        }));
        return {
          id, type, title, slug, excerpt, url: address, body, fields: visibleFields, terms,
          featuredMediaId, featuredImageUrl, featuredImageAlt, featuredMediaUrl: mediaUrl ?? featuredImageUrl, template, version, mediaRevision: session.mediaRevision, protected: password !== null,
          persistedBody: id !== null && !bodyDirty ? record.body : null,
        };
      },
      subscribe(listener) {
        if (active) listeners.add(listener);
        return () => { listeners.delete(listener); };
      },
      setField(name, value) {
        if (prePublish || !active || !form || !fields.includes(name)) return false;
        const { record, saving } = app.post.get();
        const before = record.fields[name];
        const markEmpty = saving !== null || Array.isArray(before) && before.length > 0;
        return writeField(form, name, value, markEmpty);
      },
      editSlug(value) {
        if (!prePublish && active && typeof value === "string") app.post.edit({ slug: cleanForSlug(value).slice(0, 200) });
      },
      openDocumentPanel() {
        if (!prePublish || !active) return;
        const shell = target.closest(".npe-app");
        app.ui.set({ publishPanel: null, sidebarOpen: true, sidebarTab: "post", notesArea: null });
        doc.defaultView?.requestAnimationFrame(() => {
          const details = Array.from(shell?.querySelectorAll<HTMLDetailsElement>("details[data-document-panel]") ?? [])
            .find((element) => element.dataset.documentPanel === panel.id);
          if (details) {
            details.open = true;
            details.querySelector("summary")?.focus();
          }
        });
      },
    };

    void (async () => {
      try {
        const url = assetUrl(source, doc);
        if (panel.style) ensureStyle(panel.style, doc);
        const module = await import(/* @vite-ignore */ url) as PanelModule;
        if (!active || !target.isConnected) return;
        if (typeof module.default !== "function") throw new Error("文档面板未导出挂载函数"); // i18n: ignore — 开发者诊断。
        const unmount = await module.default(target, context);
        if (!active || !target.isConnected) {
          unmount?.();
          return;
        }
        dispose = unmount;
        if (!prePublish) showPanelFallback(form, panel, false);
      } catch (error) {
        if (active && target.isConnected) report(error);
      }
    })();
    return stop;
  }, [app, panel, prePublish]);

  const content = <>
    {failed && <p role="alert" class="npe-sb-help">{__("Module.ThePageScriptDidNotLoad")}</p>}
    <div ref={host} />
  </>;
  if (prePublish) return <PanelBody title={panel.title}>{content}</PanelBody>;
  return <details class="npe-c-panel" data-document-panel={panel.id}>
    <summary class="npe-c-panel__toggle" style={{ display: "list-item", listStylePosition: "inside" }}>{panel.title}</summary>
    <div class="npe-c-panel__body">
      {content}
    </div>
  </details>;
}

export function DocumentPanels({ prePublish = false }: { readonly prePublish?: boolean } = {}) {
  const app = useApp();
  if (app.data.region || app.overlayRoot || app.sharedTemplatePart || app.sharedNavigation) return null;
  const panels = prePublish ? app.data.panels?.filter(panel => panel.prePublishModule) : app.data.panels;
  return <>{panels?.map(panel => <DocumentPanel key={panel.id} panel={panel} prePublish={prePublish} />)}</>;
}
