import { closeHistory, undo, undoDepth } from "prosemirror-history";
import { expect, it, vi } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { createCanvas, type Canvas } from "./create";
import { fittedFontSize } from "./fit-text";

it("同一测量器支持访客迁移释放与画布临时字号，测量不写正文或历史", async () => {
  const frames = new Map<number, FrameRequestCallback>();
  let sequence = 0;
  const observers: FakeResizeObserver[] = [];
  class FakeResizeObserver {
    readonly targets = new Set<Element>();
    constructor(readonly callback: ResizeObserverCallback) {
      observers.push(this);
    }
    observe(element: Element) {
      this.targets.add(element);
    }
    unobserve(element: Element) {
      this.targets.delete(element);
    }
    disconnect() {
      this.targets.clear();
    }
    fire() {
      this.callback([], this as unknown as ResizeObserver);
    }
  }
  vi.stubGlobal("ResizeObserver", FakeResizeObserver);
  vi.stubGlobal("requestAnimationFrame", (callback: FrameRequestCallback) => {
    frames.set(++sequence, callback);
    return sequence;
  });
  vi.stubGlobal("cancelAnimationFrame", (id: number) => frames.delete(id));
  const size = (element: Element) => parseFloat((element as HTMLElement).style.fontSize) || 10;
  vi.spyOn(Range.prototype, "getBoundingClientRect").mockImplementation(function (this: Range) {
    const element =
      this.commonAncestorContainer.nodeType === 1
        ? (this.commonAncestorContainer as Element)
        : this.commonAncestorContainer.parentElement!;
    return {
      x: 0,
      y: 0,
      top: 0,
      left: 0,
      right: 0,
      bottom: 0,
      width: (element.textContent?.length ?? 0) * size(element),
      height: size(element),
      toJSON: () => ({}),
    };
  });
  const layout = (element: HTMLElement, width: () => number) => {
    Object.defineProperties(element, {
      clientWidth: { configurable: true, get: width },
      clientHeight: { configurable: true, get: () => size(element) },
      scrollWidth: {
        configurable: true,
        get: () => (element.textContent?.length ?? 0) * size(element),
      },
      scrollHeight: { configurable: true, get: () => size(element) },
    });
    element.getClientRects = () =>
      [{ width: width(), height: size(element) }] as unknown as DOMRectList;
  };
  const settle = async () => {
    await Promise.resolve();
    let loops = 0;
    while (frames.size) {
      expect(++loops).toBeLessThan(25);
      const callbacks = [...frames.values()];
      frames.clear();
      for (const callback of callbacks) callback(performance.now());
      await Promise.resolve();
    }
  };
  let canvas: Canvas | null = null;
  try {
    let width = 100;
    const parent = document.createElement("div");
    const visitor = document.createElement("p");
    visitor.textContent = "abcde";
    visitor.className = "has-fit-text";
    visitor.style.setProperty("font-size", "11px", "important");
    visitor.style.setProperty("white-space", "pre-wrap", "important");
    layout(visitor, () => width);
    parent.append(visitor);
    document.body.append(parent);
    await settle();
    expect(visitor.style.fontSize).toBe("20px");
    expect(visitor.style.whiteSpace).toBe("pre-wrap");
    expect(visitor.style.getPropertyPriority("white-space")).toBe("important");
    const visitorObserver = observers.find((observer) => observer.targets.has(visitor))!;
    expect(visitorObserver.targets.has(parent)).toBe(true);
    width = 60;
    visitorObserver.fire();
    await settle();
    expect(visitor.style.fontSize).toBe("12px");
    const moved = document.createElement("section");
    document.body.append(moved);
    moved.append(visitor);
    await settle();
    expect(visitorObserver.targets.has(parent)).toBe(false);
    expect(visitorObserver.targets.has(moved)).toBe(true);
    visitor.classList.remove("has-fit-text");
    await settle();
    expect(visitor.style.fontSize).toBe("11px");
    expect(visitor.style.getPropertyPriority("font-size")).toBe("important");
    expect(visitorObserver.targets.size).toBe(0);

    const host = document.createElement("div");
    document.body.append(host);
    canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1,
        blocks: [
          {
            id: "fit-a",
            type: "core/paragraph",
            attrs: {
              text: "abcdefghij",
              fitText: true,
              textIndent: "2ch",
              textColumns: 2,
              writingMode: "horizontal-tb",
            },
          },
          { id: "fit-b", type: "core/paragraph", attrs: { text: "abcde", fitText: true } },
        ],
      },
    });
    const view = canvas.view;
    let first = view.nodeDOM(0) as HTMLElement;
    const layoutCanvas = () => {
      first = view.nodeDOM(0) as HTMLElement;
      layout(first, () => 100);
      layout(view.nodeDOM(view.state.doc.child(0).nodeSize) as HTMLElement, () => 100);
    };
    layoutCanvas();
    const saved = JSON.stringify(canvas.getTree());
    await settle();
    // 再让 ProseMirror 的 DOM 观察器处理测量中的临时 style 记录。
    await new Promise((resolve) => setTimeout(resolve, 25));
    await settle();
    expect([fittedFontSize(view.state, "fit-a"), fittedFontSize(view.state, "fit-b")]).toEqual([
      10, 20,
    ]);
    expect(first.style.fontSize).toBe("10px");
    expect(first.style.getPropertyPriority("font-size")).toBe("important");
    observers.find((observer) => observer.targets.has(first))!.fire();
    expect(frames.size).toBe(0);
    expect(first.style.textIndent).toBe("2ch");
    expect(first.style.columnCount).toBe("2");
    expect(JSON.stringify(canvas.getTree())).toBe(saved);
    expect(undoDepth(view.state)).toBe(0);
    view.dispatch(view.state.tr.insertText("more", 1));
    expect((view.nodeDOM(0) as HTMLElement).style.fontSize).toBe("10px");
    layoutCanvas();
    await settle();
    expect(fittedFontSize(view.state, "fit-a")).toBe(7);
    expect(undoDepth(view.state)).toBe(1);
    expect(canvas.getTree().blocks[0]?.attrs?.text).toBe("moreabcdefghij");
    expect(
      canvas.getTree().blocks.every((block) => !("customFontSize" in (block.attrs ?? {}))),
    ).toBe(true);
    view.dispatch(
      closeHistory(view.state.tr).setNodeMarkup(0, undefined, {
        ...view.state.doc.child(0).attrs,
        fitText: null,
      }),
    );
    layoutCanvas();
    await settle();
    expect(fittedFontSize(view.state, "fit-a")).toBeNull();
    expect(first.style.fontSize).toBe("");
    expect(undo(view.state, (tr) => view.dispatch(tr))).toBe(true);
    layoutCanvas();
    await settle();
    expect(fittedFontSize(view.state, "fit-a")).toBe(7);
    expect(fittedFontSize(view.state, "fit-b")).toBe(20);
    canvas.destroy();
    canvas = null;
    document.body.replaceChildren();
    await settle();
    expect(observers.every((observer) => observer.targets.size === 0)).toBe(true);
    for (const observer of observers) observer.fire();
    await settle();
    expect(frames.size).toBe(0);
  } finally {
    canvas?.destroy();
    document.body.replaceChildren();
    await settle();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  }
});
