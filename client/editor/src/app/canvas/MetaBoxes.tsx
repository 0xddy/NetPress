/**
 * 底部元框共用开合与高度。后台渲染的声明字段表单随文章保存，任意字段在同一区域独立保存。
 */
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { useApp } from "../services";
import { readStorage, writeStorage } from "../storage";
import { sameFieldFormValues, type FieldsResult } from "../post";
import { bindingFormData, BindingSavedEvent, reconcileOmittedFields } from "../../bindings/field-edits";
import { useUi } from "../ui";
import { useViewportMatch } from "../components/useViewportMatch";
import { CustomFields } from "./CustomFields";

const PREFS_KEY = "npe.metaBoxes";
const CUSTOM_PREFS_KEY = "npe.customMetaBoxes";
const KEY_STEP = 17;
const retainedPanelForms = new WeakMap<ReturnType<typeof useApp>, HTMLFormElement>();

interface MetaPrefs {
  open?: boolean;
  height?: number;
}

function readPrefs(key: string): MetaPrefs {
  try {
    return (JSON.parse(readStorage(key) ?? "{}") as MetaPrefs | null) ?? {};
  } catch {
    return {};
  }
}

function writePrefs(key: string, prefs: MetaPrefs) {
  writeStorage(key, JSON.stringify(prefs));
}

/** 把元框表单交给后台解析。 */
export async function parseMetaBoxes(
  form: HTMLFormElement,
  url: string,
  signal?: AbortSignal,
  data = new FormData(form),
): Promise<FieldsResult> {
  const response = await fetch(url, {
    method: "POST",
    body: data,
    credentials: "same-origin",
    headers: { Accept: "application/json" },
    signal: signal ?? null,
  });
  if (!response.ok)
    throw new Error(sprintf(__("MetaBoxes.CouldNotParseFieldsHTTP"), response.status));
  return (await response.json()) as FieldsResult;
}

/** 把逐字段的错误标到表单上（下一次解析前清掉）。 */
export function markErrors(
  form: HTMLFormElement,
  errors: Readonly<Record<string, string>> | undefined,
) {
  for (const old of form.querySelectorAll(".npe-meta-error")) old.remove();
  for (const field of form.querySelectorAll("[aria-invalid='true'][data-npe-meta-invalid]")) {
    field.removeAttribute("aria-invalid");
    field.removeAttribute("data-npe-meta-invalid");
  }
  if (!errors) return;
  for (const [name, message] of Object.entries(errors)) {
    const field = form.querySelector<HTMLElement>(
      `[name="field.${CSS.escape(name)}"], [name^="field.${CSS.escape(name)}."]`,
    );
    if (!field) continue;
    field.setAttribute("aria-invalid", "true");
    field.setAttribute("data-npe-meta-invalid", "");
    const note = document.createElement("p");
    note.className = "np-field__error npe-meta-error";
    note.textContent = message;
    (field.closest(".np-field") ?? field.parentElement)?.appendChild(note);
  }
}

/** 元框区。 */
export function MetaBoxes() {
  const app = useApp();
  const meta = app.data.metaBoxes;
  const ui = useUi(app.ui);
  const supportsCustom = app.data.type.supports.includes("customFields") && Boolean(app.post.saveCustomFields);
  const compact = useViewportMatch("(max-width: 781px)");
  const short = useViewportMatch("(max-height: 549px)");
  const formSlot = useRef<HTMLDivElement>(null);
  const retainForm = app.workspace && Boolean(app.data.panels?.length);
  const [form] = useState(() =>
    (retainForm ? retainedPanelForms.get(app) : undefined) ??
      (meta ? document.querySelector<HTMLFormElement>(meta.selector) : null),
  );
  const [declaredVisible, setDeclaredVisible] = useState(Boolean(form));
  // 声明字段沿用原偏好；仅显示任意字段时按编辑器偏好范围单独记录。
  const scope = app.data.preferenceScope;
  const prefsKey = form ? PREFS_KEY : scope ? `${CUSTOM_PREFS_KEY}:${scope}` : CUSTOM_PREFS_KEY;
  const [prefs, setPrefs] = useState<MetaPrefs>(() => ({
    open: Boolean(form),
    ...readPrefs(prefsKey),
  }));
  const box = useRef<HTMLDivElement>(null);
  const visible = declaredVisible || (supportsCustom && ui.customFieldsEnabled);
  const [limit, setLimit] = useState(Infinity);
  const [dragHeight, setDragHeight] = useState<number | null>(null);
  const drag = useRef<{ id: number; y: number; height: number; moved: boolean } | null>(null);
  const suppressClick = useRef(false);

  // 用专用容器承接表单，任意字段的重渲染不会重排后台生成的 DOM。
  useLayoutEffect(() => {
    if (!form || !formSlot.current) return;
    if (retainForm && meta) {
      // 站点编辑器离开时保留草稿；重开时沿用原表单，保存与绑定都接同一份值。
      const replacement = document.querySelector(meta.selector);
      if (replacement !== form) replacement?.remove();
      retainedPanelForms.set(app, form);
    }
    formSlot.current.appendChild(form);
    form.hidden = false;
  }, [app, form, meta, retainForm]);

  useLayoutEffect(() => {
    const fields = app.data.panels?.length && form?.querySelector(".np-fields");
    if (!fields) return;
    const refresh = () => setDeclaredVisible(Array.from(fields.children).some(row => !row.hasAttribute("hidden")));
    refresh();
    const observer = new MutationObserver(refresh);
    observer.observe(fields, { attributes: true, attributeFilter: ["hidden"], childList: true, subtree: true });
    return () => observer.disconnect();
  }, [app, form]);

  useLayoutEffect(() => {
    const parent = box.current?.parentElement;
    if (!visible || !parent) return;
    const measure = () => {
      const notice = parent.querySelector<HTMLElement>(":scope > .npe-review-notice");
      const available = parent.clientHeight - (notice?.offsetHeight ?? 0);
      if (available > 0) setLimit(available - Math.min(120, Math.floor(available / 3)));
    };
    measure();
    if (typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(measure);
    observer.observe(parent);
    // 诊断提示条出现时画布尺寸也会变，重新计算元框上限。
    const canvas = parent.querySelector(":scope > .npe-app__canvas");
    if (canvas) observer.observe(canvas);
    return () => observer.disconnect();
  }, [visible]);

  useLayoutEffect(() => {
    if (visible && !short) return;
    drag.current = null;
    setDragHeight(null);
  }, [visible, short]);

  // 输入只同步合法字段供预览使用；逐字段报错仍由真正保存负责。
  useEffect(() => {
    if (!form || !meta) return;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let previewController: AbortController | undefined;
    let saveController: AbortController | undefined;
    let lastValues: [string, FormDataEntryValue][] | undefined;
    // 新文章首次保存后仍在同页。预览与保存都使用正式 ID 来解析其现有字段。
    const parse = (data: FormData, signal: AbortSignal) => {
      const id = app.post.get().record.id;
      if (id !== null) data.set("id", String(id));
      return parseMetaBoxes(form, meta.parseUrl, signal, data);
    };
    const cancelPreview = () => {
      clearTimeout(timer);
      previewController?.abort();
    };
    const preview = async () => {
      const controller = new AbortController();
      previewController = controller;
      try {
        const result = await parse(bindingFormData(form, true), controller.signal);
        // 即使请求端未响应取消，也不能让旧结果覆盖新的字段。
        if (
          !controller.signal.aborted &&
          result.fields &&
          (!result.errors || Object.keys(result.errors).length === 0)
        ) {
          app.post.edit({ fields: result.fields });
          app.autosave.current?.markChanged();
        }
      } catch {
        // 输入时的网络或解析失败保持当前预览，保存时再报告错误。
      }
    };
    const valuesOf = () => [...bindingFormData(form).entries()];
    let mounted = true;
    const schedulePreview = () => {
      if (!mounted) return;
      cancelPreview();
      timer = setTimeout(() => void preview(), 300);
    };
    const changed = (event: Event) => {
      if (event instanceof BindingSavedEvent) {
        lastValues = valuesOf();
        return;
      }
      const values = valuesOf();
      const dirty = app.post.markFieldsChanged(values);
      if (lastValues && sameFieldFormValues(values, lastValues)) return;
      lastValues = values;
      if (dirty) {
        app.autosave.current?.markChanged();
        schedulePreview();
      }
      else cancelPreview();
    };
    const submit = (event: Event) => event.preventDefault();
    form.addEventListener("input", changed);
    form.addEventListener("change", changed);
    form.addEventListener("submit", submit);
    app.post.setFieldsProvider(async () => {
      cancelPreview();
      const data = bindingFormData(form);
      const acceptSavedFields = reconcileOmittedFields(form);
      lastValues = [...data.entries()];
      saveController?.abort();
      const controller = new AbortController();
      saveController = controller;
      const result = await parse(data, controller.signal);
      controller.signal.throwIfAborted();
      markErrors(form, result.errors);
      if (mounted && result.errors && Object.keys(result.errors).length > 0) update({ open: true });
      return { ...result, refreshPreview: schedulePreview, acceptSavedFields };
    }, valuesOf);
    return () => {
      mounted = false;
      cancelPreview();
      if (!retainForm) saveController?.abort();
      form.removeEventListener("input", changed);
      form.removeEventListener("change", changed);
      form.removeEventListener("submit", submit);
      if (!retainForm) app.post.setFieldsProvider(null);
    };
  }, [form, meta, app, retainForm]);

  const update = (patch: MetaPrefs) => {
    setPrefs((current) => {
      const next = { ...current, ...patch };
      writePrefs(prefsKey, next);
      return next;
    });
  };

  if (!form && !supportsCustom) return null;
  const presenterHeight = compact ? 36 : 32;
  const defaultHeight = declaredVisible ? 240 : (compact ? 409 : 365) - presenterHeight;
  const maxHeight = Math.max(0, limit - presenterHeight);
  const clamp = (height: number) => Math.min(maxHeight, Math.max(0, height));
  const height = clamp(dragHeight ?? (prefs.open ? prefs.height ?? defaultHeight : 0));
  const open = dragHeight === null ? Boolean(prefs.open) : height > 0;
  const resize = (next: number) => {
    const height = clamp(next);
    update(height > 0 ? { open: true, height } : { open: false });
  };
  const startDrag = (event: PointerEvent) => {
    if (event.button !== 0 || drag.current || !(event.target instanceof Element)) return;
    const target = event.target.closest("button");
    if (!target) return;
    suppressClick.current = false;
    target.setPointerCapture(event.pointerId);
    drag.current = { id: event.pointerId, y: event.clientY, height, moved: false };
  };
  const moveDrag = (event: PointerEvent) => {
    const current = drag.current;
    if (!current || event.pointerId !== current.id) return;
    const delta = current.y - event.clientY;
    if (!current.moved && Math.abs(delta) < 4) return;
    current.moved = true;
    setDragHeight(clamp(current.height + delta));
  };
  const stopDrag = (event: PointerEvent) => {
    const current = drag.current;
    if (!current || event.pointerId !== current.id) return;
    drag.current = null;
    setDragHeight(null);
    if (event.target instanceof HTMLElement && event.target.hasPointerCapture(event.pointerId)) {
      event.target.releasePointerCapture(event.pointerId);
    }
    if (event.type === "pointerup" && current.moved) {
      suppressClick.current = true;
      resize(current.height + current.y - event.clientY);
    }
  };
  const onSeparatorKey = (event: KeyboardEvent) => {
    if (event.altKey || event.ctrlKey || event.metaKey) return;
    if (event.key === "ArrowUp") resize(height + KEY_STEP);
    else if (event.key === "ArrowDown") resize(height - KEY_STEP);
    else return;
    event.preventDefault();
  };
  const title = __("MetaBoxes.Title");
  return (
    <div
      class={`npe-meta-boxes${short ? "" : " is-resizable"}`}
      ref={box}
      role="region"
      aria-label={title}
      hidden={!visible}
      style={{
        height: short && open ? "auto" : `${presenterHeight + height}px`,
        maxHeight: Number.isFinite(limit) ? `${Math.max(limit, presenterHeight)}px` : undefined,
      }}
    >
      <div
        class="npe-meta-boxes__presenter"
        onPointerDown={short ? undefined : startDrag}
        onPointerMove={moveDrag}
        onPointerUp={stopDrag}
        onPointerCancel={stopDrag}
        onLostPointerCapture={stopDrag}
      >
        <button
          type="button"
          class="npe-meta-boxes__toggle"
          aria-expanded={open}
          aria-controls="npe-meta-boxes-liner"
          onClick={(event) => {
            if (!event.detail || !suppressClick.current) update({ open: !open });
            suppressClick.current = false;
          }}
        >
          {title}
          <WpIcon name={open ? "chevron-up" : "chevron-down"} />
        </button>
        {!short && (
          <button
            type="button"
            class="npe-meta-boxes__separator"
            role="separator"
            aria-label={__("MetaBoxes.DragToResize")}
            aria-controls="npe-meta-boxes-liner"
            aria-valuenow={height}
            aria-valuemin={0}
            aria-valuemax={Number.isFinite(maxHeight) ? maxHeight : Math.max(defaultHeight, height)}
            aria-orientation="horizontal"
            onKeyDown={onSeparatorKey}
          />
        )}
      </div>
      <div
        class="npe-meta-boxes__liner"
        id="npe-meta-boxes-liner"
        hidden={!open}
      >
        {form && <div class="npe-meta-boxes__declared" ref={formSlot} hidden={!declaredVisible} />}
        {supportsCustom && <CustomFields />}
      </div>
    </div>
  );
}
