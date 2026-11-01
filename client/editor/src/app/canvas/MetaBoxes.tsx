/**
 * 元框（照 WordPress 的 edit-post-meta-boxes-main）：内容类型声明的字段由后台用 Blazor 渲染成一张表单
 * （#np-meta-boxes，页面上先藏着），这里把它搬进画布下面一块可开合、可拖高的区域。
 * 顶上一条 36 高的标题栏（点它开合，中间一条拖动手柄改高度，←↑↓→ 也能改）；高度与开合记在偏好里。
 * 保存时把表单交给后台解析成字段 JSON（同经典编辑页的校验），一起随 REST 存。
 */
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { useApp } from "../services";
import type { FieldsResult } from "../post";

const PREFS_KEY = "npe.metaBoxes";
const MIN = 80;

interface MetaPrefs {
  open?: boolean;
  height?: number;
}

function readPrefs(): MetaPrefs {
  try {
    return JSON.parse(window.localStorage.getItem(PREFS_KEY) ?? "{}") as MetaPrefs;
  } catch {
    return {};
  }
}

function writePrefs(prefs: MetaPrefs) {
  try {
    window.localStorage.setItem(PREFS_KEY, JSON.stringify(prefs));
  } catch {
    // 记不住就算了
  }
}

/** 把元框表单交给后台解析。 */
export async function parseMetaBoxes(form: HTMLFormElement, url: string): Promise<FieldsResult> {
  const response = await fetch(url, {
    method: "POST",
    body: new FormData(form),
    credentials: "same-origin",
    headers: { Accept: "application/json" },
  });
  if (!response.ok) throw new Error(sprintf(__("字段解析失败（HTTP {0}）"), response.status));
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
  const liner = useRef<HTMLDivElement>(null);
  const [form] = useState(() =>
    meta ? document.querySelector<HTMLFormElement>(meta.selector) : null,
  );
  const [prefs, setPrefs] = useState<MetaPrefs>(() => ({
    open: true,
    height: 240,
    ...readPrefs(),
  }));
  const box = useRef<HTMLDivElement>(null);

  // 表单搬进来
  useLayoutEffect(() => {
    if (!form || !liner.current) return;
    liner.current.appendChild(form);
    form.hidden = false;
  }, [form]);

  // 改字段算有改动；保存时交给后台解析
  useEffect(() => {
    if (!form || !meta) return;
    const changed = () => app.post.markBodyChanged();
    form.addEventListener("input", changed);
    form.addEventListener("change", changed);
    form.addEventListener("submit", (event) => event.preventDefault());
    app.post.setFieldsProvider(async () => {
      const result = await parseMetaBoxes(form, meta.parseUrl);
      markErrors(form, result.errors);
      if (result.errors && Object.keys(result.errors).length > 0) update({ open: true });
      return result;
    });
    return () => {
      form.removeEventListener("input", changed);
      form.removeEventListener("change", changed);
      app.post.setFieldsProvider(null);
    };
  }, [form, meta, app]);

  const update = (patch: MetaPrefs) => {
    setPrefs((current) => {
      const next = { ...current, ...patch };
      writePrefs(next);
      return next;
    });
  };

  if (!form || !meta) return null;
  const max = () => Math.max(MIN, (box.current?.parentElement?.clientHeight ?? 600) - 120);
  const startDrag = (event: PointerEvent) => {
    event.preventDefault();
    const target = event.currentTarget as HTMLElement;
    target.setPointerCapture(event.pointerId);
    const startY = event.clientY;
    const startHeight = prefs.height ?? 240;
    const move = (e: PointerEvent) =>
      update({
        open: true,
        height: Math.min(max(), Math.max(MIN, startHeight + startY - e.clientY)),
      });
    const up = () => {
      target.removeEventListener("pointermove", move);
      target.removeEventListener("pointerup", up);
    };
    target.addEventListener("pointermove", move);
    target.addEventListener("pointerup", up);
  };
  const onSeparatorKey = (event: KeyboardEvent) => {
    const step = event.shiftKey ? 50 : 10;
    const height = prefs.height ?? 240;
    if (event.key === "ArrowUp") update({ open: true, height: Math.min(max(), height + step) });
    else if (event.key === "ArrowDown") update({ height: Math.max(MIN, height - step) });
    else return;
    event.preventDefault();
  };
  return (
    <div
      class="npe-meta-boxes"
      ref={box}
      style={{ height: prefs.open ? `${(prefs.height ?? 240) + 36}px` : "36px" }}
    >
      <div class="npe-meta-boxes__presenter">
        <button
          type="button"
          class="npe-meta-boxes__toggle"
          aria-expanded={prefs.open}
          aria-controls="npe-meta-boxes-liner"
          onClick={() => update({ open: !prefs.open })}
        >
          {meta.title}
          <WpIcon name={prefs.open ? "chevron-down" : "chevron-up"} />
        </button>
        {prefs.open && (
          <button
            type="button"
            class="npe-meta-boxes__separator"
            role="separator"
            aria-label={__("拖动以调整大小")}
            aria-valuenow={prefs.height}
            aria-valuemin={MIN}
            aria-orientation="horizontal"
            onPointerDown={startDrag}
            onKeyDown={onSeparatorKey}
          />
        )}
      </div>
      <div
        class="npe-meta-boxes__liner"
        id="npe-meta-boxes-liner"
        ref={liner}
        hidden={!prefs.open}
      />
    </div>
  );
}
