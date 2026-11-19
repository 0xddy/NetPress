/**
 * 面板挂载后在绘制前启动 CSS 过渡，关闭时保留节点直到退场结束。
 */
import type { RefObject } from "preact";
import { useLayoutEffect, useState } from "preact/hooks";

/** 减少动态效果。 */
export function prefersReducedMotion(): boolean {
  return (
    typeof window !== "undefined" &&
    window.matchMedia?.("(prefers-reduced-motion: reduce)").matches === true
  );
}

/** 初次进入建立一次过渡起点，退场中重开时交给 CSS 反转过渡。 */
export function usePresence(
  open: boolean,
  duration: number,
  element: RefObject<HTMLElement | null>,
): { readonly mounted: boolean; readonly isOpen: boolean } {
  const [retained, setRetained] = useState(open);
  useLayoutEffect(() => {
    if (open === retained) return;
    if (duration === 0 || prefersReducedMotion()) {
      setRetained(open);
      return;
    }
    if (open) {
      // 读取已挂载面板的布局，提交起点样式，再让 CSS 过渡到打开状态。
      void element.current?.offsetWidth;
      setRetained(true);
      return;
    }
    const timer = window.setTimeout(() => setRetained(false), duration);
    return () => window.clearTimeout(timer);
  }, [open, retained, duration, element]);
  return duration === 0
    ? { mounted: open, isOpen: open }
    : { mounted: open || retained, isOpen: open && retained };
}
