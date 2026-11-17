import { options } from "preact";

// 保留 Preact 的帧后刷新顺序，由 jsdom 在关闭窗口时回收帧和定时器。
options.requestAnimationFrame = (flush) => {
  const view = window;
  view.requestAnimationFrame(() => view.setTimeout(flush, 0));
};

/**
 * vitest 的 jsdom 补丁：jsdom 没有布局，Range 没有 getClientRects / getBoundingClientRect，
 * 而 ProseMirror 滚到选区时要量坐标。补成全零矩形，测试里别依赖位置。
 */
const zero = () => ({
  x: 0,
  y: 0,
  top: 0,
  left: 0,
  right: 0,
  bottom: 0,
  width: 0,
  height: 0,
  toJSON: () => ({}),
});

if (typeof Range !== "undefined") {
  const proto = Range.prototype as unknown as Record<string, unknown>;
  if (typeof proto.getClientRects !== "function") {
    proto.getClientRects = () => {
      const list = [zero()] as unknown as DOMRectList;
      return list;
    };
  }
  if (typeof proto.getBoundingClientRect !== "function") {
    proto.getBoundingClientRect = zero;
  }
}

// jsdom 没有 elementFromPoint：ProseMirror 处理鼠标按下时要用它算位置，补成「没找到」
if (typeof document !== "undefined" && typeof document.elementFromPoint !== "function") {
  (document as unknown as { elementFromPoint: () => Element | null }).elementFromPoint = () => null;
}
