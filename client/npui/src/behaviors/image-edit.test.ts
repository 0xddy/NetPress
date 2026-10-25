import { beforeEach, describe, expect, it, vi } from "vitest";

import { EMPTY, addStep, effective, geometry, init, linked, redo, saveBody, sizerFor, toCrop, undo } from "./image-edit";
import type { ImageStep } from "./image-edit";

interface Call {
  path: string;
  init: RequestInit;
}

const calls: Call[] = [];

/** 1200 × 800 的图，预览最长边 600（sizer = 0.5）。 */
const PAGE = `
<div class="pg-imgedit" data-np-image-edit="7" data-np-imgedit-src="/media/yunhai.png"
     data-np-imgedit-width="1200" data-np-imgedit-height="800" data-np-imgedit-max="600">
  <button type="button" disabled aria-expanded="false" data-np-imgedit-crop="">裁剪</button>
  <button type="button" aria-expanded="false" data-np-imgedit-scale="">缩放</button>
  <div class="pg-imgedit__rotate">
    <button type="button" aria-expanded="false" data-np-imgedit-rotate-menu="">图像旋转</button>
    <div class="pg-imgedit__popup" hidden>
      <button type="button" data-np-imgedit-rotate="90">向左旋转 90°</button>
      <button type="button" data-np-imgedit-flip="horizontal">水平翻转</button>
    </div>
  </div>
  <button type="button" disabled data-np-imgedit-undo="">撤销</button>
  <button type="button" disabled data-np-imgedit-redo="">重做</button>
  <button type="button" disabled data-np-imgedit-save="">保存编辑</button>
  <div class="pg-imgedit__stage" data-np-imgedit-stage="">
    <canvas data-np-imgedit-canvas="" width="600" height="400"></canvas>
    <div class="pg-imgedit__sel" hidden data-np-imgedit-sel=""></div>
  </div>
  <div class="pg-imgedit__group" data-np-imgedit-group="scale">
    <div class="pg-imgedit__controls" tabindex="-1">
      <span data-np-imgedit-original="">1200 × 800</span>
      <input type="number" value="1200" max="1200" data-np-imgedit-scale-width="">
      <input type="number" value="800" max="800" data-np-imgedit-scale-height="">
      <button type="button" data-np-imgedit-scale-apply="">缩放</button>
      <span data-np-imgedit-scale-warn="">图片无法缩放至大于原始尺寸。</span>
    </div>
  </div>
  <div class="pg-imgedit__group" hidden data-np-imgedit-restore-group="">
    <form data-np-imgedit-restore=""><button type="submit">还原图片</button></form>
  </div>
  <div class="pg-imgedit__group" data-np-imgedit-group="crop">
    <div class="pg-imgedit__controls" tabindex="-1">
      <input type="number" data-np-imgedit-ratio-width="">
      <input type="number" data-np-imgedit-ratio-height="">
      <input type="number" data-np-imgedit-sel-width="">
      <input type="number" data-np-imgedit-sel-height="">
      <input type="number" value="0" data-np-imgedit-start-x="">
      <input type="number" value="0" data-np-imgedit-start-y="">
      <button type="button" disabled data-np-imgedit-crop-apply="">应用裁剪</button>
      <button type="button" disabled data-np-imgedit-crop-clear="">清除裁剪</button>
    </div>
  </div>
</div>`;

function button(selector: string): HTMLButtonElement {
  return document.querySelector<HTMLButtonElement>(selector)!;
}

function input(selector: string): HTMLInputElement {
  return document.querySelector<HTMLInputElement>(selector)!;
}

function type(selector: string, value: string): void {
  const element = input(selector);
  element.value = value;
  element.dispatchEvent(new Event("input", { bubbles: true }));
}

/** 在预览上拖一个框（预览像素）。 */
function drag(from: [number, number], to: [number, number]): void {
  const canvas = document.querySelector<HTMLCanvasElement>("[data-np-imgedit-canvas]")!;
  canvas.dispatchEvent(new MouseEvent("pointerdown", { bubbles: true, clientX: from[0], clientY: from[1] }));
  window.dispatchEvent(new MouseEvent("pointermove", { clientX: to[0], clientY: to[1] }));
  window.dispatchEvent(new MouseEvent("pointerup", { clientX: to[0], clientY: to[1] }));
}

/** 等 await 走完。 */
function settle(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

function stubFetch(body: unknown, status = 200): void {
  globalThis.fetch = vi.fn((target: RequestInfo | URL, init?: RequestInit) => {
    calls.push({ path: String(target), init: init ?? {} });
    return Promise.resolve(new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } }));
  }) as unknown as typeof fetch;
}

beforeEach(() => {
  calls.length = 0;
  document.head.innerHTML = '<meta name="np-csrf" content="tok-1">';
  document.body.innerHTML = PAGE;
  // jsdom 的 getBoundingClientRect 全是 0：给预览一个 600 × 400 的位置
  HTMLCanvasElement.prototype.getBoundingClientRect = () =>
    ({ x: 0, y: 0, left: 0, top: 0, right: 600, bottom: 400, width: 600, height: 400, toJSON: () => ({}) }) as DOMRect;
  stubFetch({ url: "/media/yunhai-e1.png", width: 600, height: 400, canRestore: true });
  init();
});

describe("编辑历史（照 image-edit.js 的 history / undone）", () => {
  const rotate: ImageStep = { rotate: 90 };
  const flip: ImageStep = { flip: "horizontal" };

  it("撤销只改已撤销步数，重做再退回来", () => {
    let history = addStep(addStep(EMPTY, rotate), flip);
    expect(effective(history)).toEqual([rotate, flip]);
    history = undo(history);
    expect(effective(history)).toEqual([rotate]);
    history = undo(history);
    expect(effective(history)).toEqual([]);
    // 撤销到底了就不再退
    expect(undo(history)).toBe(history);
    history = redo(history);
    expect(effective(history)).toEqual([rotate]);
    history = redo(history);
    expect(effective(history)).toEqual([rotate, flip]);
    expect(redo(history)).toBe(history);
  });

  it("撤销之后加新步骤：被撤销的那几步丢掉（同 addStep）", () => {
    const history = addStep(undo(addStep(addStep(EMPTY, rotate), flip)), { rotate: 180 });
    expect(history.undone).toBe(0);
    expect(effective(history)).toEqual([rotate, { rotate: 180 }]);
  });
});

describe("几何（每步作用在上一步的结果上，和服务端一致）", () => {
  it("向左旋转 90° 换宽高，角点跟着转", () => {
    const geo = geometry(1200, 800, [{ rotate: 90 }]);
    expect([geo.width, geo.height]).toEqual([800, 1200]);
    // (x, y) → (y, w − x)：原图右上角 (1200, 0) 落到左上角
    expect(geo.matrix).toEqual({ a: 0, b: -1, c: 1, d: 0, e: 0, f: 1200 });
  });

  it("向右旋转 90° 与旋转 180°", () => {
    expect(geometry(1200, 800, [{ rotate: -90 }]).matrix).toEqual({ a: 0, b: 1, c: -1, d: 0, e: 800, f: 0 });
    expect(geometry(1200, 800, [{ rotate: 180 }]).matrix).toEqual({ a: -1, b: 0, c: 0, d: -1, e: 1200, f: 800 });
  });

  it("裁剪改宽高并平移；旋转之后的裁剪按旋转后的尺寸算", () => {
    const geo = geometry(1200, 800, [{ rotate: 90 }, { crop: { x: 10, y: 20, width: 300, height: 200 } }]);
    expect([geo.width, geo.height]).toEqual([300, 200]);
  });

  it("缩放只缩小：放大的那一步跳过", () => {
    expect(geometry(1200, 800, [{ scale: { width: 400, height: 300 } }]).width).toBe(400);
    expect(geometry(1200, 800, [{ scale: { width: 2400, height: 1600 } }]).width).toBe(1200);
  });

  it("裁剪越界时夹进图里，预览不崩", () => {
    const geo = geometry(100, 100, [{ crop: { x: 90, y: 90, width: 50, height: 50 } }]);
    expect([geo.width, geo.height]).toEqual([10, 10]);
  });
});

describe("预览比例与坐标换算", () => {
  it("最长边超过上限才缩", () => {
    expect(sizerFor(1200, 800, 600)).toBe(0.5);
    expect(sizerFor(400, 300, 600)).toBe(1);
  });

  it("拖出来的框（预览像素）换成当前图的像素", () => {
    expect(toCrop({ x: 5, y: 10, width: 150, height: 100 }, 0.5, 1200, 800))
      .toEqual({ x: 10, y: 20, width: 300, height: 200 });
  });

  it("框超出图时夹住", () => {
    expect(toCrop({ x: 580, y: 0, width: 100, height: 50 }, 0.5, 1200, 800))
      .toEqual({ x: 1160, y: 0, width: 40, height: 100 });
  });
});

describe("缩放两框按比例联动（照 scaleChanged）", () => {
  it("改宽算高、改高算宽，空的给空", () => {
    expect(linked("600", "width", 1200, 800)).toBe("400");
    expect(linked("400", "height", 1200, 800)).toBe("600");
    expect(linked("", "width", 1200, 800)).toBe("");
    expect(linked("0", "width", 1200, 800)).toBe("");
  });

  it("页面上改宽，高跟着变；超过原始尺寸时警告显出来并禁掉「缩放」", () => {
    type("[data-np-imgedit-scale-width]", "600");
    expect(input("[data-np-imgedit-scale-height]").value).toBe("400");
    expect(document.querySelector("[data-np-imgedit-scale-warn]")?.classList.contains("is-shown")).toBe(false);
    expect(button("[data-np-imgedit-scale-apply]").disabled).toBe(false);

    type("[data-np-imgedit-scale-width]", "2400");
    expect(document.querySelector("[data-np-imgedit-scale-warn]")?.classList.contains("is-shown")).toBe(true);
    expect(button("[data-np-imgedit-scale-apply]").disabled).toBe(true);
  });
});

describe("[data-np-image-edit]", () => {
  it("初始：撤销 / 重做 / 保存编辑 / 裁剪都禁用", () => {
    expect(button("[data-np-imgedit-undo]").disabled).toBe(true);
    expect(button("[data-np-imgedit-redo]").disabled).toBe(true);
    expect(button("[data-np-imgedit-save]").disabled).toBe(true);
    expect(button("[data-np-imgedit-crop]").disabled).toBe(true);
  });

  it("「缩放」开合面板，「图像旋转」开合弹出菜单", () => {
    button("[data-np-imgedit-scale]").click();
    expect(button("[data-np-imgedit-scale]").getAttribute("aria-expanded")).toBe("true");
    expect(document.querySelector("[data-np-imgedit-group='scale']")?.classList.contains("is-active")).toBe(true);
    button("[data-np-imgedit-scale]").click();
    expect(document.querySelector("[data-np-imgedit-group='scale']")?.classList.contains("is-active")).toBe(false);

    const popup = document.querySelector<HTMLElement>(".pg-imgedit__popup")!;
    expect(popup.hidden).toBe(true);
    button("[data-np-imgedit-rotate-menu]").click();
    expect(popup.hidden).toBe(false);
  });

  it("旋转一步：预览换宽高、撤销可用、保存可用；撤销后回到原样", () => {
    button("[data-np-imgedit-rotate='90']").click();
    expect(document.querySelector("[data-np-imgedit-original]")?.textContent).toBe("800 × 1200");
    const canvas = document.querySelector<HTMLCanvasElement>("[data-np-imgedit-canvas]")!;
    expect([canvas.width, canvas.height]).toEqual([400, 600]);
    expect(button("[data-np-imgedit-undo]").disabled).toBe(false);
    expect(button("[data-np-imgedit-save]").disabled).toBe(false);
    expect(document.querySelector<HTMLElement>(".pg-imgedit__popup")?.hidden).toBe(true);

    button("[data-np-imgedit-undo]").click();
    expect(document.querySelector("[data-np-imgedit-original]")?.textContent).toBe("1200 × 800");
    expect(button("[data-np-imgedit-undo]").disabled).toBe(true);
    expect(button("[data-np-imgedit-redo]").disabled).toBe(false);
  });

  it("在预览上拖框：选区与起始坐标按原图像素填上，「裁剪」与「应用裁剪」可用", () => {
    drag([5, 10], [155, 110]);
    expect(input("[data-np-imgedit-sel-width]").value).toBe("300");
    expect(input("[data-np-imgedit-sel-height]").value).toBe("200");
    expect(input("[data-np-imgedit-start-x]").value).toBe("10");
    expect(input("[data-np-imgedit-start-y]").value).toBe("20");
    expect(button("[data-np-imgedit-crop]").disabled).toBe(false);
    expect(button("[data-np-imgedit-crop-apply]").disabled).toBe(false);
    const sel = document.querySelector<HTMLElement>("[data-np-imgedit-sel]")!;
    expect(sel.hidden).toBe(false);
    expect([sel.style.left, sel.style.top, sel.style.width, sel.style.height]).toEqual(["5px", "10px", "150px", "100px"]);

    button("[data-np-imgedit-crop-clear]").click();
    expect(sel.hidden).toBe(true);
    expect(input("[data-np-imgedit-sel-width]").value).toBe("");
    expect(button("[data-np-imgedit-crop-apply]").disabled).toBe(true);
  });

  it("「长宽比：」给了就约束拖出来的框", () => {
    type("[data-np-imgedit-ratio-width]", "1");
    type("[data-np-imgedit-ratio-height]", "1");
    drag([0, 0], [150, 50]);
    expect(input("[data-np-imgedit-sel-width]").value).toBe("300");
    expect(input("[data-np-imgedit-sel-height]").value).toBe("300");
  });

  it("「选区：」「起始坐标：」手填也能定出选区", () => {
    type("[data-np-imgedit-sel-width]", "300");
    type("[data-np-imgedit-sel-height]", "200");
    type("[data-np-imgedit-start-x]", "10");
    type("[data-np-imgedit-start-y]", "20");
    expect(button("[data-np-imgedit-crop-apply]").disabled).toBe(false);
  });

  it("「应用裁剪」+「保存编辑」：按顺序 POST operations，target 固定 all，带防伪头", async () => {
    button("[data-np-imgedit-rotate='90']").click();
    drag([5, 10], [105, 160]);
    button("[data-np-imgedit-crop-apply]").click();
    button("[data-np-imgedit-save]").click();
    await settle();

    const call = calls[0];
    expect(call?.path).toBe("/api/v1/media/7/edit");
    expect(call?.init.method).toBe("POST");
    expect(new Headers(call?.init.headers).get("X-CSRF-Token")).toBe("tok-1");
    expect(JSON.parse(String(call?.init.body))).toEqual({
      operations: [{ rotate: 90 }, { crop: { x: 10, y: 20, width: 200, height: 300 } }],
      target: "all",
    });

    // 存好了：撤销 / 重做 / 保存清空，原始尺寸换成回来的那个，「恢复原始图片」显出来
    expect(button("[data-np-imgedit-save]").disabled).toBe(true);
    expect(button("[data-np-imgedit-undo]").disabled).toBe(true);
    expect(document.querySelector("[data-np-imgedit-original]")?.textContent).toBe("600 × 400");
    expect(document.querySelector<HTMLElement>("[data-np-imgedit-restore-group]")?.hidden).toBe(false);
  });

  it("「缩放」= 追加一步 scale 并立即保存（同 WordPress 的 do=scale）", async () => {
    type("[data-np-imgedit-scale-width]", "600");
    button("[data-np-imgedit-scale-apply]").click();
    await settle();
    expect(JSON.parse(String(calls[0]?.init.body))).toEqual({
      operations: [{ scale: { width: 600, height: 400 } }],
      target: "all",
    });
  });

  it("「还原图片」表单不整页提交，走 restore 端点", async () => {
    document.querySelector<HTMLFormElement>("form[data-np-imgedit-restore]")!
      .dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    await settle();
    expect(calls[0]?.path).toBe("/api/v1/media/7/restore");
    expect(calls[0]?.init.method).toBe("POST");
  });

  it("保存失败：不清空历史，还能再按一次", async () => {
    stubFetch({ detail: "图片解不开" }, 400);
    button("[data-np-imgedit-rotate='90']").click();
    button("[data-np-imgedit-save]").click();
    await settle();
    expect(calls).toHaveLength(1);
    expect(button("[data-np-imgedit-save]").disabled).toBe(false);
  });

  it("请求体就是步骤数组加 target", () => {
    expect(saveBody([{ flip: "vertical" }])).toBe('{"operations":[{"flip":"vertical"}],"target":"all"}');
  });
});
