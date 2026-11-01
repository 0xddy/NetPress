// 编辑图片（照 WordPress wp-admin/includes/image-edit.php 与 wp-admin/js/image-edit.js）。
// 挂载：[data-np-image-edit="媒体 ID"]（后台 /admin/media/{id}/edit-image 那一页），里面
//   外层属性 data-np-imgedit-src / -width / -height / -max：原件地址、当前宽高、预览最长边；
//   预览 [data-np-imgedit-stage] > [data-np-imgedit-canvas] + [data-np-imgedit-sel]（拖出来的选区）；
//   工具条 [data-np-imgedit-crop]（开合裁剪面板，有选区才可用）、-scale（开合缩放面板）、-rotate-menu（弹出菜单）、
//          -rotate="90 | -90 | 180"、-flip="horizontal | vertical"、-undo、-redo、-save；
//   缩放面板 -scale-width / -scale-height（按比例联动）、-scale-apply、-scale-warn、-original；
//   裁剪面板 -ratio-width / -ratio-height、-sel-width / -sel-height、-start-x / -start-y、-crop-apply、-crop-clear；
//   还原 [data-np-imgedit-restore-group] 与里面的 form[data-np-imgedit-restore]。
// 预览全在客户端：把原件按累计的步骤（裁剪 / 旋转 / 翻转 / 缩放）折成一个仿射矩阵画到 canvas 上，不请求服务端（WordPress 走 imgedit-preview 流）。
// 「保存编辑」把步骤数组原样 POST 到 /api/v1/media/{id}/edit（target 固定 all，WordPress 7.1 缺省也不显示「将更改应用于」）；
// 「缩放」= 追加一步 scale 并立即保存（同 WordPress 的 do=scale）。
// 撤销 / 重做是 history 数组 + 已撤销步数（同 image-edit.js 的 undone：新步骤加入前先丢掉被撤销的）。
// 没有脚本时整条工具条与 canvas 都不出现（np-hide-if-no-js），只剩大图与「还原图片」表单。

import { __ } from "@netpress/i18n";

import { ApiError, apiJson } from "../api";
import { toast } from "./toast";

/** 一步编辑：四选一（和 REST 的 <c>operations</c> 同形）。 */
export type ImageStep =
  | { crop: { x: number; y: number; width: number; height: number } }
  | { rotate: number }
  | { flip: "horizontal" | "vertical" }
  | { scale: { width: number; height: number } };

/** 一个矩形（裁剪、选区都用它；单位是当前图的像素）。 */
export interface Rect {
  /** 左。 */
  x: number;

  /** 上。 */
  y: number;

  /** 宽。 */
  width: number;

  /** 高。 */
  height: number;
}

/** 2×3 仿射矩阵：x' = a·x + c·y + e，y' = b·x + d·y + f（和 canvas setTransform 同序）。 */
export interface Matrix {
  /** x 对 x' 的系数。 */
  a: number;

  /** x 对 y' 的系数。 */
  b: number;

  /** y 对 x' 的系数。 */
  c: number;

  /** y 对 y' 的系数。 */
  d: number;

  /** x' 的平移。 */
  e: number;

  /** y' 的平移。 */
  f: number;
}

/** 累计几步之后的图：当前宽高，以及把原件像素映射到当前图像素的矩阵。 */
export interface Geometry {
  /** 当前宽。 */
  width: number;

  /** 当前高。 */
  height: number;

  /** 原件像素 → 当前图像素。 */
  matrix: Matrix;
}

/** 编辑历史：按顺序的步骤 + 已撤销的步数（同 image-edit.js 的 history / undone）。 */
export interface EditHistory {
  /** 全部步骤（含被撤销的那几步，重做要用）。 */
  steps: readonly ImageStep[];

  /** 已撤销几步（从末尾算）。 */
  undone: number;
}

/** 空历史。 */
export const EMPTY: EditHistory = { steps: [], undone: 0 };

const IDENTITY: Matrix = { a: 1, b: 0, c: 0, d: 1, e: 0, f: 0 };

/** 最小选区（同 WordPress：小于 3 像素的拖动当成没选）。 */
const MIN_DRAG = 3;

/** 真正生效的几步（被撤销的不算）。 */
export function effective(history: EditHistory): readonly ImageStep[] {
  return history.steps.slice(0, Math.max(0, history.steps.length - history.undone));
}

/** 追加一步：同 image-edit.js 的 addStep，先把被撤销的几步丢掉，再把新步骤接上。 */
export function addStep(history: EditHistory, step: ImageStep): EditHistory {
  return { steps: [...effective(history), step], undone: 0 };
}

/** 撤销一步（没得撤销时原样返回）。 */
export function undo(history: EditHistory): EditHistory {
  return history.undone >= history.steps.length
    ? history
    : { steps: history.steps, undone: history.undone + 1 };
}

/** 重做一步（没得重做时原样返回）。 */
export function redo(history: EditHistory): EditHistory {
  return history.undone <= 0 ? history : { steps: history.steps, undone: history.undone - 1 };
}

/** 先 m 再 n（n ∘ m）。 */
function then(m: Matrix, n: Matrix): Matrix {
  return {
    a: n.a * m.a + n.c * m.b,
    b: n.b * m.a + n.d * m.b,
    c: n.a * m.c + n.c * m.d,
    d: n.b * m.c + n.d * m.d,
    e: n.a * m.e + n.c * m.f + n.e,
    f: n.b * m.e + n.d * m.f + n.f,
  };
}

/**
 * 把几步折成一个矩阵与当前宽高。每步都作用在上一步的结果上（和服务端 SkiaImageResizer.Transform 一致）：
 * rotate 的正角度是向左（逆时针，同 WordPress）、flip 按轴翻、crop 用当前图的像素坐标、scale 只缩小。
 * 不合法的步骤（裁剪越界、缩放放大）在这里夹住或跳过，免得预览画崩。
 */
export function geometry(width: number, height: number, steps: readonly ImageStep[]): Geometry {
  let w = Math.max(1, Math.round(width));
  let h = Math.max(1, Math.round(height));
  let matrix = IDENTITY;
  for (const step of steps) {
    if ("crop" in step) {
      const box = clamp(step.crop, w, h);
      matrix = then(matrix, { a: 1, b: 0, c: 0, d: 1, e: -box.x, f: -box.y });
      w = box.width;
      h = box.height;
    } else if ("rotate" in step) {
      const turn = ((Math.round(step.rotate) % 360) + 360) % 360;
      if (turn === 90) {
        // 向左：(x, y) → (y, w − x)
        matrix = then(matrix, { a: 0, b: -1, c: 1, d: 0, e: 0, f: w });
        [w, h] = [h, w];
      } else if (turn === 270) {
        // 向右：(x, y) → (h − y, x)
        matrix = then(matrix, { a: 0, b: 1, c: -1, d: 0, e: h, f: 0 });
        [w, h] = [h, w];
      } else if (turn === 180) {
        matrix = then(matrix, { a: -1, b: 0, c: 0, d: -1, e: w, f: h });
      }
    } else if ("flip" in step) {
      matrix =
        step.flip === "horizontal"
          ? then(matrix, { a: -1, b: 0, c: 0, d: 1, e: w, f: 0 })
          : then(matrix, { a: 1, b: 0, c: 0, d: -1, e: 0, f: h });
    } else {
      const sw = Math.round(step.scale.width);
      const sh = Math.round(step.scale.height);
      if (sw >= 1 && sh >= 1 && sw <= w && sh <= h) {
        matrix = then(matrix, { a: sw / w, b: 0, c: 0, d: sh / h, e: 0, f: 0 });
        w = sw;
        h = sh;
      }
    }
  }

  return { width: w, height: h, matrix };
}

/** 把矩形夹进 w × h 里（至少 1 像素）。 */
function clamp(box: Rect, w: number, h: number): Rect {
  const x = Math.min(Math.max(Math.round(box.x), 0), Math.max(0, w - 1));
  const y = Math.min(Math.max(Math.round(box.y), 0), Math.max(0, h - 1));
  return {
    x,
    y,
    width: Math.min(Math.max(Math.round(box.width), 1), w - x),
    height: Math.min(Math.max(Math.round(box.height), 1), h - y),
  };
}

/** 预览的缩放比（同 WordPress 的 sizer）：最长边超过 max 时缩到 max，否则 1。 */
export function sizerFor(width: number, height: number, max: number): number {
  const big = Math.max(width, height);
  return big > max ? max / big : 1;
}

/** 预览上拖出来的框（预览像素）换成当前图的像素，并夹进图里。 */
export function toCrop(box: Rect, sizer: number, width: number, height: number): Rect {
  const scale = sizer > 0 ? sizer : 1;
  return clamp(
    { x: box.x / scale, y: box.y / scale, width: box.width / scale, height: box.height / scale },
    width,
    height,
  );
}

/** 宽 / 高按比例联动（照 image-edit.js 的 scaleChanged）：改了宽算高、改了高算宽；空的或不合法给空串。 */
export function linked(
  value: string,
  axis: "width" | "height",
  width: number,
  height: number,
): string {
  const n = Number.parseInt(value, 10);
  if (value.trim().length === 0 || !Number.isFinite(n) || n <= 0 || width <= 0 || height <= 0) {
    return "";
  }

  const ratio = width / height;
  return String(Math.max(1, Math.round(axis === "width" ? n / ratio : n * ratio)));
}

/** 保存请求体（和 MediaEditRequest 同形：operations + target）。 */
export function saveBody(steps: readonly ImageStep[]): string {
  return JSON.stringify({ operations: steps, target: "all" });
}

/** 服务端回的媒体（只用得到这几项）。 */
interface MediaResponse {
  /** 原件地址。 */
  url: string;

  /** 宽。 */
  width: number | null;

  /** 高。 */
  height: number | null;

  /** 编辑过、能还原。 */
  canRestore: boolean;
}

interface Controller {
  readonly root: HTMLElement;
  readonly id: string;
  readonly canvas: HTMLCanvasElement;
  readonly stage: HTMLElement;
  readonly selBox: HTMLElement;
  image: HTMLImageElement;
  loaded: boolean;
  width: number;
  height: number;
  max: number;
  history: EditHistory;
  geo: Geometry;
  sizer: number;
  selection: Rect | null;
  busy: boolean;
}

/** 装上编辑图片（幂等：每个挂载点只装一次）。 */
export function init(): void {
  for (const root of document.querySelectorAll<HTMLElement>("[data-np-image-edit]")) {
    mount(root);
  }
}

function mount(root: HTMLElement): void {
  if (root.dataset["npImgeditReady"] === "1") {
    return;
  }

  const canvas = root.querySelector<HTMLCanvasElement>("[data-np-imgedit-canvas]");
  const stage = root.querySelector<HTMLElement>("[data-np-imgedit-stage]");
  const selBox = root.querySelector<HTMLElement>("[data-np-imgedit-sel]");
  if (canvas === null || stage === null || selBox === null) {
    return;
  }

  root.dataset["npImgeditReady"] = "1";
  const width = int(root.dataset["npImgeditWidth"], 1);
  const height = int(root.dataset["npImgeditHeight"], 1);
  const c: Controller = {
    root,
    id: root.dataset["npImageEdit"] ?? "",
    canvas,
    stage,
    selBox,
    image: new Image(),
    loaded: false,
    width,
    height,
    max: int(root.dataset["npImgeditMax"], 600),
    history: EMPTY,
    geo: geometry(width, height, []),
    sizer: 1,
    selection: null,
    busy: false,
  };

  load(c, root.dataset["npImgeditSrc"] ?? "");
  root.addEventListener("click", (event) => {
    onClick(c, event);
  });
  root.addEventListener("input", (event) => {
    onInput(c, event);
  });
  root.addEventListener("submit", (event) => {
    onSubmit(c, event);
  });
  canvas.addEventListener("pointerdown", (event) => {
    startDrag(c, event);
  });
  render(c);
  sync(c);
}

/** 换一张图（第一次挂载与每次保存 / 还原之后）：地址带时间戳防缓存。 */
function load(c: Controller, src: string): void {
  if (src.length === 0) {
    return;
  }

  const image = new Image();
  image.decoding = "sync";
  c.image = image;
  c.loaded = false;
  image.addEventListener("load", () => {
    if (c.image === image) {
      c.loaded = true;
      render(c);
    }
  });
  image.src = src;
}

// ── 工具条与面板 ──

function onClick(c: Controller, event: MouseEvent): void {
  const target = event.target;
  const button = target instanceof Element ? target.closest<HTMLElement>("button") : null;
  if (button === null || button.hasAttribute("disabled")) {
    return;
  }

  const d = button.dataset;
  if (d["npImgeditCrop"] !== undefined) {
    togglePanel(c, button, "crop");
  } else if (d["npImgeditScale"] !== undefined) {
    togglePanel(c, button, "scale");
  } else if (d["npImgeditRotateMenu"] !== undefined) {
    togglePopup(c, button);
  } else if (d["npImgeditRotate"] !== undefined) {
    closePopup(c);
    step(c, { rotate: int(d["npImgeditRotate"], 0) });
  } else if (d["npImgeditFlip"] !== undefined) {
    closePopup(c);
    step(c, { flip: d["npImgeditFlip"] === "vertical" ? "vertical" : "horizontal" });
  } else if (d["npImgeditUndo"] !== undefined) {
    c.history = undo(c.history);
    clearSelection(c);
    render(c);
    sync(c);
  } else if (d["npImgeditRedo"] !== undefined) {
    c.history = redo(c.history);
    clearSelection(c);
    render(c);
    sync(c);
  } else if (d["npImgeditSave"] !== undefined) {
    void save(c, effective(c.history));
  } else if (d["npImgeditScaleApply"] !== undefined) {
    applyScale(c);
  } else if (d["npImgeditCropApply"] !== undefined) {
    applyCrop(c);
  } else if (d["npImgeditCropClear"] !== undefined) {
    clearSelection(c);
    sync(c);
  }
}

/** 开合「裁剪」/「缩放」面板（同 WordPress 的 .imgedit-panel-active + aria-expanded）。 */
function togglePanel(c: Controller, button: HTMLElement, group: string): void {
  const panel = c.root.querySelector<HTMLElement>(`[data-np-imgedit-group="${group}"]`);
  if (panel === null) {
    return;
  }

  const open = button.getAttribute("aria-expanded") !== "true";
  button.setAttribute("aria-expanded", open ? "true" : "false");
  panel.classList.toggle("is-active", open);
  if (open) {
    panel.querySelector<HTMLElement>("[tabindex='-1']")?.focus();
  }
}

function togglePopup(c: Controller, button: HTMLElement): void {
  const popup = c.root.querySelector<HTMLElement>(".pg-imgedit__popup");
  if (popup === null) {
    return;
  }

  const open = button.getAttribute("aria-expanded") !== "true";
  button.setAttribute("aria-expanded", open ? "true" : "false");
  popup.hidden = !open;
}

function closePopup(c: Controller): void {
  const popup = c.root.querySelector<HTMLElement>(".pg-imgedit__popup");
  if (popup !== null) {
    popup.hidden = true;
  }

  c.root
    .querySelector<HTMLElement>("[data-np-imgedit-rotate-menu]")
    ?.setAttribute("aria-expanded", "false");
}

/** 追加一步：旋转 / 翻转之后清掉选区（同 image-edit.js）。 */
function step(c: Controller, next: ImageStep): void {
  c.history = addStep(c.history, next);
  clearSelection(c);
  render(c);
  sync(c);
}

function applyScale(c: Controller): void {
  const w = int(field(c, "[data-np-imgedit-scale-width]")?.value, 0);
  const h = int(field(c, "[data-np-imgedit-scale-height]")?.value, 0);
  if (w < 1 || h < 1 || w > c.geo.width || h > c.geo.height) {
    return;
  }

  // 同 WordPress 的 do=scale：点「缩放」就落盘
  void save(c, [...effective(c.history), { scale: { width: w, height: h } }]);
}

function applyCrop(c: Controller): void {
  if (c.selection === null) {
    return;
  }

  step(c, { crop: { ...c.selection } });
}

// ── 选区 ──

function onInput(c: Controller, event: Event): void {
  const target = event.target;
  if (!(target instanceof HTMLInputElement)) {
    return;
  }

  const d = target.dataset;
  if (d["npImgeditScaleWidth"] !== undefined || d["npImgeditScaleHeight"] !== undefined) {
    const axis = d["npImgeditScaleWidth"] !== undefined ? "width" : "height";
    const other = field(
      c,
      axis === "width" ? "[data-np-imgedit-scale-height]" : "[data-np-imgedit-scale-width]",
    );
    if (other !== null) {
      other.value = linked(target.value, axis, c.geo.width, c.geo.height);
    }

    warnScale(c);
    return;
  }

  if (
    d["npImgeditSelWidth"] !== undefined ||
    d["npImgeditSelHeight"] !== undefined ||
    d["npImgeditStartX"] !== undefined ||
    d["npImgeditStartY"] !== undefined
  ) {
    readSelection(c);
    return;
  }

  if (d["npImgeditRatioWidth"] !== undefined || d["npImgeditRatioHeight"] !== undefined) {
    // 长宽比改了：已有选区按新比例重算（同 image-edit.js 的 setRatioSelection）
    if (c.selection !== null) {
      setSelection(c, { ...c.selection }, true);
    }
  }
}

/** 「图片无法缩放至大于原始尺寸。」：超过当前尺寸时显出来并禁掉「缩放」。 */
function warnScale(c: Controller): void {
  const w = int(field(c, "[data-np-imgedit-scale-width]")?.value, 0);
  const h = int(field(c, "[data-np-imgedit-scale-height]")?.value, 0);
  const over = w > c.geo.width || h > c.geo.height;
  c.root
    .querySelector<HTMLElement>("[data-np-imgedit-scale-warn]")
    ?.classList.toggle("is-shown", over);
  const apply = c.root.querySelector<HTMLButtonElement>("[data-np-imgedit-scale-apply]");
  if (apply !== null) {
    apply.disabled = over || w < 1 || h < 1;
  }
}

/** 从「选区：」「起始坐标：」四个框读出选区（同 image-edit.js 的 setNumSelection）。 */
function readSelection(c: Controller): void {
  const w = int(field(c, "[data-np-imgedit-sel-width]")?.value, 0);
  const h = int(field(c, "[data-np-imgedit-sel-height]")?.value, 0);
  if (w < 1 || h < 1) {
    // 只清选区，不回写四个框（正在手敲，另一个框还空着）
    clearSelection(c, false);
    sync(c);
    return;
  }

  setSelection(
    c,
    {
      x: int(field(c, "[data-np-imgedit-start-x]")?.value, 0),
      y: int(field(c, "[data-np-imgedit-start-y]")?.value, 0),
      width: w,
      height: h,
    },
    true,
  );
}

function startDrag(c: Controller, event: PointerEvent): void {
  if (event.button !== 0) {
    return;
  }

  event.preventDefault();
  const rect = c.canvas.getBoundingClientRect();
  const x0 = event.clientX - rect.left;
  const y0 = event.clientY - rect.top;
  const move = (e: PointerEvent): void => {
    const x1 = e.clientX - rect.left;
    const y1 = e.clientY - rect.top;
    const box = {
      x: Math.min(x0, x1),
      y: Math.min(y0, y1),
      width: Math.abs(x1 - x0),
      height: Math.abs(y1 - y0),
    };
    if (box.width < MIN_DRAG && box.height < MIN_DRAG) {
      clearSelection(c);
      sync(c);
      return;
    }

    setSelection(c, toCrop(box, c.sizer, c.geo.width, c.geo.height), true);
  };
  const up = (): void => {
    window.removeEventListener("pointermove", move);
    window.removeEventListener("pointerup", up);
    window.removeEventListener("pointercancel", up);
  };
  window.addEventListener("pointermove", move);
  window.addEventListener("pointerup", up);
  window.addEventListener("pointercancel", up);
}

/** 记下选区（当前图的像素）：按「长宽比：」约束、夹进图里，再画框、回填四个框。 */
function setSelection(c: Controller, box: Rect, writeFields: boolean): void {
  const ratioW = int(field(c, "[data-np-imgedit-ratio-width]")?.value, 0);
  const ratioH = int(field(c, "[data-np-imgedit-ratio-height]")?.value, 0);
  let wanted = box;
  if (ratioW > 0 && ratioH > 0) {
    wanted = { ...box, height: Math.max(1, Math.round((box.width * ratioH) / ratioW)) };
  }

  const kept = clamp(wanted, c.geo.width, c.geo.height);
  c.selection = kept;
  if (writeFields) {
    set(c, "[data-np-imgedit-sel-width]", String(kept.width));
    set(c, "[data-np-imgedit-sel-height]", String(kept.height));
    set(c, "[data-np-imgedit-start-x]", String(kept.x));
    set(c, "[data-np-imgedit-start-y]", String(kept.y));
  }

  paintSelection(c);
  sync(c);
}

/** 清掉选区；<paramref name="writeFields"/> 为真时连「选区：」「起始坐标：」四个框一起清空。 */
function clearSelection(c: Controller, writeFields = true): void {
  c.selection = null;
  if (writeFields) {
    set(c, "[data-np-imgedit-sel-width]", "");
    set(c, "[data-np-imgedit-sel-height]", "");
    set(c, "[data-np-imgedit-start-x]", "0");
    set(c, "[data-np-imgedit-start-y]", "0");
  }

  paintSelection(c);
}

function paintSelection(c: Controller): void {
  const box = c.selection;
  if (box === null) {
    c.selBox.hidden = true;
    return;
  }

  c.selBox.hidden = false;
  c.selBox.style.left = `${String(Math.round(box.x * c.sizer))}px`;
  c.selBox.style.top = `${String(Math.round(box.y * c.sizer))}px`;
  c.selBox.style.width = `${String(Math.max(1, Math.round(box.width * c.sizer)))}px`;
  c.selBox.style.height = `${String(Math.max(1, Math.round(box.height * c.sizer)))}px`;
}

// ── 画预览 ──

function render(c: Controller): void {
  const geo = geometry(c.width, c.height, effective(c.history));
  const sizer = sizerFor(geo.width, geo.height, c.max);
  const cw = Math.max(1, Math.round(geo.width * sizer));
  const ch = Math.max(1, Math.round(geo.height * sizer));
  c.geo = geo;
  c.sizer = cw / geo.width;
  if (c.canvas.width !== cw) {
    c.canvas.width = cw;
  }

  if (c.canvas.height !== ch) {
    c.canvas.height = ch;
  }

  paintSelection(c);
  if (!c.loaded) {
    return;
  }

  const ctx = context(c.canvas);
  if (ctx === null) {
    return;
  }

  ctx.setTransform(1, 0, 0, 1, 0, 0);
  ctx.clearRect(0, 0, cw, ch);
  const sx = cw / geo.width;
  const sy = ch / geo.height;
  const m = geo.matrix;
  ctx.imageSmoothingEnabled = true;
  ctx.imageSmoothingQuality = "high";
  ctx.setTransform(sx * m.a, sy * m.b, sx * m.c, sy * m.d, sx * m.e, sy * m.f);
  ctx.drawImage(c.image, 0, 0);
  ctx.setTransform(1, 0, 0, 1, 0, 0);
}

function context(canvas: HTMLCanvasElement): CanvasRenderingContext2D | null {
  try {
    return canvas.getContext("2d");
  } catch {
    // jsdom 之类没有 canvas 的环境：只走逻辑，不画
    return null;
  }
}

/** 把按钮的可用状态与「原始尺寸」那一行对齐。 */
function sync(c: Controller): void {
  const steps = effective(c.history);
  disable(c, "[data-np-imgedit-undo]", steps.length === 0);
  disable(c, "[data-np-imgedit-redo]", c.history.undone === 0);
  disable(c, "[data-np-imgedit-save]", steps.length === 0 || c.busy);
  disable(c, "[data-np-imgedit-crop]", c.selection === null);
  disable(c, "[data-np-imgedit-crop-apply]", c.selection === null);
  disable(c, "[data-np-imgedit-crop-clear]", c.selection === null);
  const original = c.root.querySelector<HTMLElement>("[data-np-imgedit-original]");
  if (original !== null) {
    original.textContent = `${String(c.geo.width)} × ${String(c.geo.height)}`;
  }

  const w = field(c, "[data-np-imgedit-scale-width]");
  const h = field(c, "[data-np-imgedit-scale-height]");
  if (w !== null) {
    w.max = String(c.geo.width);
  }

  if (h !== null) {
    h.max = String(c.geo.height);
  }
}

// ── 保存与还原 ──

async function save(c: Controller, steps: readonly ImageStep[]): Promise<void> {
  if (c.busy || steps.length === 0) {
    return;
  }

  c.busy = true;
  sync(c);
  try {
    const saved = await apiJson<MediaResponse>(`/api/v1/media/${c.id}/edit`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: saveBody(steps),
    });
    settle(c, saved);
    toast({ tone: "success", text: __("Imageedit.ImageSaved") });
  } catch (error) {
    toast({
      tone: "error",
      text: error instanceof ApiError ? error.message : __("Imageedit.SavingFailedTryAgainLater"),
    });
  } finally {
    c.busy = false;
    sync(c);
  }
}

function onSubmit(c: Controller, event: Event): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement) || !form.hasAttribute("data-np-imgedit-restore")) {
    return;
  }

  // 有脚本时不整页提交：走 REST，就地换图（没有脚本时这张表单照常 POST 到本页）
  event.preventDefault();
  void restore(c);
}

async function restore(c: Controller): Promise<void> {
  if (c.busy) {
    return;
  }

  c.busy = true;
  sync(c);
  try {
    const restored = await apiJson<MediaResponse>(`/api/v1/media/${c.id}/restore`, {
      method: "POST",
    });
    settle(c, restored);
    toast({ tone: "success", text: __("Imageedit.TheImageWasRestoredSuccessfully") });
  } catch (error) {
    toast({
      tone: "error",
      text: error instanceof ApiError ? error.message : __("Imageedit.RestoreFailedTryAgainLater"),
    });
  } finally {
    c.busy = false;
    sync(c);
  }
}

/** 落盘之后：换预览、更新原始尺寸、清空撤销 / 重做，按 canRestore 显隐「恢复原始图片」。 */
function settle(c: Controller, media: MediaResponse): void {
  c.width = media.width ?? c.width;
  c.height = media.height ?? c.height;
  c.history = EMPTY;
  clearSelection(c);
  render(c);
  // 地址加时间戳：原件路径可能没变（只换缩略图那种），不加就还是旧图
  load(c, `${media.url}${media.url.includes("?") ? "&" : "?"}t=${String(Date.now())}`);
  const group = c.root.querySelector<HTMLElement>("[data-np-imgedit-restore-group]");
  if (group !== null) {
    group.hidden = !media.canRestore;
  }

  set(c, "[data-np-imgedit-scale-width]", String(c.width));
  set(c, "[data-np-imgedit-scale-height]", String(c.height));
  c.root.querySelector<HTMLElement>("[data-np-imgedit-scale-warn]")?.classList.remove("is-shown");
  sync(c);
}

// ── 小工具 ──

function field(c: Controller, selector: string): HTMLInputElement | null {
  return c.root.querySelector<HTMLInputElement>(selector);
}

function set(c: Controller, selector: string, value: string): void {
  const input = field(c, selector);
  if (input !== null) {
    input.value = value;
  }
}

function disable(c: Controller, selector: string, off: boolean): void {
  const button = c.root.querySelector<HTMLButtonElement>(selector);
  if (button !== null) {
    button.disabled = off;
    button.classList.toggle("disabled", off);
  }
}

function int(value: string | undefined, fallback: number): number {
  const parsed = Number.parseInt(value ?? "", 10);
  return Number.isFinite(parsed) ? parsed : fallback;
}
