/**
 * 进出场（代替 WP 的 framer-motion AnimatePresence）：要显示时先挂上、下一帧加 is-open 让 CSS 过渡跑起来；
 * 要收起时去掉 is-open、等过渡跑完（duration 毫秒）再卸掉。用户要求减少动态效果时不等。
 */
import { useEffect, useState } from "preact/hooks";

/** 进出场的阶段：没挂 / 挂上还没开（起点）/ 开着 / 正在收。 */
export type PresenceStage = "unmounted" | "entering" | "open" | "leaving";

/** 减少动态效果。 */
export function prefersReducedMotion(): boolean {
  return (
    typeof window !== "undefined" &&
    window.matchMedia?.("(prefers-reduced-motion: reduce)").matches === true
  );
}

/** 跟着 open 走的阶段；mounted 为假时不渲染。 */
export function usePresence(
  open: boolean,
  duration: number,
): { readonly mounted: boolean; readonly stage: PresenceStage } {
  const [stage, setStage] = useState<PresenceStage>(open ? "open" : "unmounted");
  useEffect(() => {
    if (open) {
      if (stage === "open") return;
      if (prefersReducedMotion()) {
        setStage("open");
        return;
      }
      setStage("entering");
      // 两帧：第一帧把起点样式画出来，第二帧再换终点，过渡才会跑
      let second = 0;
      const first = window.requestAnimationFrame(() => {
        second = window.requestAnimationFrame(() => setStage("open"));
      });
      return () => {
        window.cancelAnimationFrame(first);
        window.cancelAnimationFrame(second);
      };
    }
    if (stage === "unmounted") return;
    if (prefersReducedMotion()) {
      setStage("unmounted");
      return;
    }
    setStage("leaving");
    const timer = window.setTimeout(() => setStage("unmounted"), duration);
    return () => window.clearTimeout(timer);
    // stage 故意不进依赖：只在 open 变化时换阶段
  }, [open, duration]);
  return { mounted: stage !== "unmounted", stage };
}
