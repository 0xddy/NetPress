import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";

/** 舞台宽度会随侧栏过渡和滚动条出现而变化，取去掉留边后的真实可用宽度。 */
export function useRegionWidthLimit(stage: HTMLElement | null): number {
  const [width, setWidth] = useState(0);
  useLayoutEffect(() => {
    if (!stage) return;
    const style = getComputedStyle(stage);
    const padding = (parseFloat(style.paddingLeft) || 0) + (parseFloat(style.paddingRight) || 0);
    setWidth(Math.max(0, Math.floor(stage.clientWidth - padding)));
    if (typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(([entry]) => {
      if (entry) setWidth(Math.floor(entry.contentRect.width));
    });
    observer.observe(stage);
    return () => observer.disconnect();
  }, [stage]);
  return width;
}

export const MIN_REGION_WIDTH = 320;

interface RegionResizeHandleProps {
  readonly side: "left" | "right";
  readonly frameId: string;
  readonly width: number;
  readonly limit: number;
  readonly onChange: (width: number | null) => void;
}

/** 区域桌面预览的分隔线；舞台居中，移动一侧时另一侧同步移动。 */
export function RegionResizeHandle({ side, frameId, width, limit, onChange }: RegionResizeHandleProps) {
  const drag = useRef<{ readonly x: number; readonly width: number } | null>(null);
  const direction = side === "left" ? -1 : 1;
  const resize = (value: number) => onChange(value >= limit ? null : Math.max(MIN_REGION_WIDTH, Math.round(value)));
  return (
    <div
      class={`npe-region-resizer is-${side}`}
      role="separator"
      tabIndex={0}
      aria-label={__("Canvas.DragToResize")}
      aria-orientation="vertical"
      aria-controls={frameId}
      aria-valuemin={MIN_REGION_WIDTH}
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
          resize(drag.current.width + (event.clientX - drag.current.x) * direction * 2);
        }
      }}
      onLostPointerCapture={() => { drag.current = null; }}
      onKeyDown={(event) => {
        let next: number;
        switch (event.key) {
          case "ArrowLeft": next = width - direction * 10; break;
          case "ArrowRight": next = width + direction * 10; break;
          case "Home": next = MIN_REGION_WIDTH; break;
          case "End": next = limit; break;
          default: return;
        }
        event.preventDefault();
        resize(next);
      }}
    />
  );
}
