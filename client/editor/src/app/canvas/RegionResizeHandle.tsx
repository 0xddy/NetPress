import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";

const EMPTY_LIMITS = { width: 0, height: 0 };

/** 舞台尺寸随侧栏和留边变化，预览使用舞台的内容盒。 */
export function useCanvasLimits(stage: HTMLElement | null) {
  const [limits, setLimits] = useState(EMPTY_LIMITS);
  useLayoutEffect(() => {
    if (!stage) { setLimits(EMPTY_LIMITS); return; }
    const style = getComputedStyle(stage);
    const padding = (side: "Top" | "Right" | "Bottom" | "Left") => parseFloat(style[`padding${side}`]) || 0;
    setLimits({ width: Math.max(0, stage.clientWidth - padding("Left") - padding("Right")),
      height: Math.max(0, stage.clientHeight - padding("Top") - padding("Bottom")) });
    if (typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(([entry]) => {
      if (entry) {
        const { width, height } = entry.contentRect;
        setLimits({ width: Math.floor(width), height: Math.floor(height) });
      }
    });
    observer.observe(stage);
    return () => observer.disconnect();
  }, [stage]);
  return limits;
}

export const MIN_PREVIEW_WIDTH = 300;

interface RegionResizeHandleProps {
  readonly side: "left" | "right";
  readonly frameId: string;
  readonly width: number;
  readonly limit: number;
  readonly onChange: (width: number, complete: boolean) => void;
}

/** 预览分隔线，移动一侧时另一侧以相反方向同步移动。 */
export function RegionResizeHandle({ side, frameId, width, limit, onChange }: RegionResizeHandleProps) {
  const drag = useRef<{ readonly x: number; readonly width: number } | null>(null);
  const direction = side === "left" ? -1 : 1;
  const resize = (value: number, complete: boolean) => onChange(Math.max(MIN_PREVIEW_WIDTH, Math.min(limit, Math.round(value))), complete);
  return (
    <div
      class={`npe-region-resizer is-${side}`}
      role="separator"
      tabIndex={0}
      aria-label={__("Canvas.DragToResize")}
      aria-orientation="vertical"
      aria-controls={frameId}
      aria-valuemin={MIN_PREVIEW_WIDTH}
      aria-valuemax={limit}
      aria-valuenow={width}
      onPointerDown={(event) => {
        if (event.button !== 0 || !event.isPrimary) return;
        event.preventDefault();
        event.currentTarget.focus({ preventScroll: true });
        event.currentTarget.setPointerCapture(event.pointerId);
        drag.current = { x: event.clientX, width };
      }}
      onPointerMove={(event) => {
        if (drag.current && event.currentTarget.hasPointerCapture(event.pointerId)) {
          resize(drag.current.width + (event.clientX - drag.current.x) * direction * 2, false);
        }
      }}
      onPointerUp={(event) => {
        if (!drag.current) return;
        const { x, width } = drag.current;
        drag.current = null;
        if (event.clientX !== x) resize(width + (event.clientX - x) * direction * 2, true);
      }}
      onLostPointerCapture={() => { drag.current = null; }}
      onKeyDown={(event) => {
        let next: number;
        switch (event.key) {
          case "ArrowLeft": next = width - direction * 20; break;
          case "ArrowRight": next = width + direction * 20; break;
          case "Home": next = MIN_PREVIEW_WIDTH; break;
          case "End": next = limit; break;
          default: return;
        }
        event.preventDefault();
        resize(next, true);
      }}
    />
  );
}
