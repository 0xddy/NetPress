import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { focalPreviewEvent, type FocalPreview } from "../canvas/focal-point";
import { normalizeBackgroundImage } from "../schema/background";
import type { FocalPoint } from "../schema/dimensions";
import { NumberControl } from "./controls";
import "./FocalPointControl.css";

interface FocalPointControlProps {
  readonly prefix: string;
  readonly blockId: string;
  readonly events: EventTarget;
  readonly source: string;
  readonly poster?: unknown;
  readonly video?: boolean;
  readonly disabled: boolean;
  readonly value: FocalPoint;
  readonly isCurrent?: () => boolean;
  readonly onChange: (point: FocalPoint) => void;
}

function percentPoint(x: number, y: number, step = 100): FocalPoint {
  const round = (value: number) => Math.round(Math.max(0, Math.min(1, value)) * step) / step;
  return { x: round(x), y: round(y) };
}

/** 拖动过程只更新画布与控件，结束时才提交一次焦点。 */
export function FocalPointControl({
  prefix, blockId, events, source, poster, video, disabled, value, isCurrent, onChange,
}: FocalPointControlProps) {
  const drag = useRef<{ pointer: number; point: FocalPoint } | null>(null);
  const gridTimer = useRef<number | undefined>(undefined);
  const [draft, setDraft] = useState<FocalPoint | null>(null);
  const [grid, setGrid] = useState(false);
  const point = draft ?? value;
  const preview = normalizeBackgroundImage({ url: source })?.url;
  const still = normalizeBackgroundImage({ url: poster })?.url;
  const heading = `${prefix}-focal-heading`;
  const onPreview = (point: FocalPoint | null) => {
    events.dispatchEvent(new CustomEvent<FocalPreview>(focalPreviewEvent, {
      detail: { id: blockId, point },
    }));
  };

  useLayoutEffect(() => () => {
    window.clearTimeout(gridTimer.current);
    if (drag.current) onPreview(null);
  }, [events, blockId]);

  const showGrid = () => {
    window.clearTimeout(gridTimer.current);
    setGrid(true);
    gridTimer.current = window.setTimeout(() => setGrid(false), 600);
  };
  const commit = (next: FocalPoint) => {
    if (isCurrent?.() === false || (next.x === value.x && next.y === value.y)) return;
    showGrid();
    onChange(next);
  };
  const locate = (target: HTMLElement, event: PointerEvent) => {
    const { left, top, width, height } = target.getBoundingClientRect();
    return width && height
      ? percentPoint((event.clientX - left) / width, (event.clientY - top) / height, event.shiftKey ? 10 : 100)
      : value;
  };
  const move = (next: FocalPoint) => {
    if (!drag.current) return;
    drag.current.point = next;
    setDraft(next);
    onPreview(next);
    showGrid();
  };
  const finish = (target: HTMLButtonElement, next: FocalPoint | null) => {
    const active = drag.current;
    if (!active) return;
    drag.current = null;
    if (target.hasPointerCapture?.(active.pointer)) target.releasePointerCapture(active.pointer);
    if (next) commit(next);
    setDraft(null);
    onPreview(null);
  };

  return (
    <>
      <p id={heading}>{__("Cover.FocalPoint")}</p>
      {preview && (
        <button
          type="button"
          class={`npe-focal-point${draft ? " is-dragging" : ""}`}
          aria-labelledby={heading}
          disabled={disabled}
          onPointerDown={(event) => {
            if (event.button !== 0 || drag.current || isCurrent?.() === false) return;
            event.preventDefault();
            event.currentTarget.focus({ preventScroll: true });
            event.currentTarget.setPointerCapture?.(event.pointerId);
            const next = locate(event.currentTarget, event);
            drag.current = { pointer: event.pointerId, point: next };
            move(next);
          }}
          onPointerMove={(event) => {
            if (drag.current?.pointer !== event.pointerId) return;
            if (isCurrent?.() === false) finish(event.currentTarget, null);
            else move(locate(event.currentTarget, event));
          }}
          onPointerUp={(event) => {
            if (drag.current?.pointer === event.pointerId)
              finish(event.currentTarget, locate(event.currentTarget, event));
          }}
          onPointerCancel={(event) => {
            if (drag.current?.pointer === event.pointerId) finish(event.currentTarget, null);
          }}
          onLostPointerCapture={(event) => {
            if (drag.current?.pointer === event.pointerId) finish(event.currentTarget, null);
          }}
          onBlur={(event) => {
            if (drag.current) finish(event.currentTarget, drag.current.point);
          }}
          onKeyDown={(event) => {
            if (event.key === "Escape" && drag.current) {
              event.preventDefault();
              event.stopPropagation();
              finish(event.currentTarget, null);
              return;
            }
            if (drag.current) return;
            const step = event.shiftKey ? 0.1 : 0.01;
            const dx = event.key === "ArrowLeft" ? -step : event.key === "ArrowRight" ? step : 0;
            const dy = event.key === "ArrowUp" ? -step : event.key === "ArrowDown" ? step : 0;
            if (!dx && !dy) return;
            event.preventDefault();
            commit(percentPoint(point.x + dx, point.y + dy));
          }}
        >
          {video
            ? <video src={preview} poster={still} autoplay muted loop playsinline aria-hidden="true" />
            : <img src={preview} alt="" draggable={false} />}
          {grid && <span class="npe-focal-point__grid" aria-hidden="true" />}
          <span
            class="npe-focal-point__marker"
            aria-hidden="true"
            style={{ left: `${point.x * 100}%`, top: `${point.y * 100}%` }}
          />
        </button>
      )}
      <div class="npe-focal-point__coordinates">
        <NumberControl
          id={`${prefix}-focal-x`}
          label={__("Cover.FocalLeft")}
          value={Math.round(point.x * 100)}
          min={0}
          max={100}
          disabled={disabled}
          onChange={(next) => {
            if (next !== null) commit(percentPoint(next / 100, point.y));
          }}
        />
        <NumberControl
          id={`${prefix}-focal-y`}
          label={__("Cover.FocalTop")}
          value={Math.round(point.y * 100)}
          min={0}
          max={100}
          disabled={disabled}
          onChange={(next) => {
            if (next !== null) commit(percentPoint(point.x, next / 100));
          }}
        />
      </div>
    </>
  );
}
