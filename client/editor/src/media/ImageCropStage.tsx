import { __ } from "@netpress/editor-sdk";
import type { TargetedKeyboardEvent, TargetedPointerEvent } from "preact";
import { useEffect, useId, useRef, useState } from "preact/hooks";
import {
  aspectRatio,
  stageSize,
  type CropRect,
  type CropStageProps,
  type CropState,
} from "./image-editor";
import "./image-crop-stage.css";

type Handle = "nw" | "n" | "ne" | "e" | "se" | "s" | "sw" | "w";
type Drag = {
  id: number;
  x: number;
  y: number;
  width: number;
  height: number;
  start: CropState;
  mode: Handle | "pan" | "move";
  changed: boolean;
};
const clamp = (value: number, min: number, max: number) => Math.max(min, Math.min(max, value));
const handles: readonly Handle[] = ["nw", "n", "ne", "e", "se", "s", "sw", "w"];

/** 八个手柄共用同一套归一化坐标与比例约束，鼠标、触摸和键盘结果一致。 */
function resizeRect(
  rect: CropRect,
  handle: Handle,
  dx: number,
  dy: number,
  ratio: number | null,
  minX: number,
  minY: number,
): CropRect {
  const west = handle.includes("w"),
    east = handle.includes("e");
  const north = handle.includes("n"),
    south = handle.includes("s");
  const anchorX = west ? rect.x + rect.width : east ? rect.x : rect.x + rect.width / 2;
  const anchorY = north ? rect.y + rect.height : south ? rect.y : rect.y + rect.height / 2;
  let width = clamp(
    rect.width + (west ? -dx : east ? dx : 0),
    minX,
    west ? anchorX : east ? 1 - anchorX : 2 * Math.min(anchorX, 1 - anchorX),
  );
  let height = clamp(
    rect.height + (north ? -dy : south ? dy : 0),
    minY,
    north ? anchorY : south ? 1 - anchorY : 2 * Math.min(anchorY, 1 - anchorY),
  );
  if (ratio !== null) {
    const maxWidth = west ? anchorX : east ? 1 - anchorX : 2 * Math.min(anchorX, 1 - anchorX);
    const maxHeight = north ? anchorY : south ? 1 - anchorY : 2 * Math.min(anchorY, 1 - anchorY);
    if ((!west && !east) || ((north || south) && Math.abs(dy * ratio) > Math.abs(dx)))
      width = height * ratio;
    width = Math.min(Math.max(width, minX, minY * ratio), maxWidth, maxHeight * ratio);
    height = width / ratio;
  }
  return {
    x: west ? anchorX - width : east ? anchorX : anchorX - width / 2,
    y: north ? anchorY - height : south ? anchorY : anchorY - height / 2,
    width,
    height,
  };
}

/** 裁剪舞台只呈现与调整传入状态；历史、保存和媒体能力由外层管理。 */
export function ImageCropStage({ asset, state, disabled, onChange }: CropStageProps) {
  const container = useRef<HTMLDivElement>(null);
  const frame = useRef<HTMLDivElement>(null);
  const drag = useRef<Drag | null>(null);
  const current = useRef(state);
  const keyChanged = useRef(false);
  const angleChanged = useRef(false);
  const angleRange = useRef<HTMLInputElement>(null);
  const rulerDrag = useRef<{ id: number; x: number; value: number } | null>(null);
  const [available, setAvailable] = useState({ width: 600, height: 400 });
  const instructions = useId();
  current.current = state;
  const stage = stageSize(asset, state);
  const scale = Math.min(available.width / stage.width, available.height / stage.height);
  const width = stage.width * scale,
    height = stage.height * scale;
  const ratio = aspectRatio(asset, state.aspect);
  const relativeRatio = ratio === null ? null : (ratio * stage.height) / stage.width;
  const labels: Record<Handle, string> = {
    nw: __("ImageStage.ResizeTopLeft"),
    n: __("ImageStage.ResizeTop"),
    ne: __("ImageStage.ResizeTopRight"),
    e: __("ImageStage.ResizeRight"),
    se: __("ImageStage.ResizeBottomRight"),
    s: __("ImageStage.ResizeBottom"),
    sw: __("ImageStage.ResizeBottomLeft"),
    w: __("ImageStage.ResizeLeft"),
  };

  useEffect(() => {
    const node = container.current;
    if (!node) return;
    const measure = () => {
      const box = node.getBoundingClientRect();
      setAvailable({ width: Math.max(1, box.width - 48), height: Math.max(1, box.height - 96) });
    };
    measure();
    if (typeof ResizeObserver !== "undefined") {
      const observer = new ResizeObserver(measure);
      observer.observe(node);
      return () => observer.disconnect();
    }
    window.addEventListener("resize", measure);
    return () => window.removeEventListener("resize", measure);
  }, []);

  useEffect(() => {
    if (disabled) {
      drag.current = null;
      keyChanged.current = false;
      angleChanged.current = false;
      rulerDrag.current = null;
    }
  }, [disabled]);

  const change = (next: CropState, merge = false) => {
    if (disabled) return false;
    const previous = current.current;
    if (JSON.stringify(previous) === JSON.stringify(next)) return false;
    current.current = next;
    onChange(next, merge);
    return true;
  };
  const pan = (start: CropState, dx: number, dy: number): CropState => ({
    ...start,
    pan: {
      x: clamp(
        start.pan.x + dx,
        start.rect.x + start.rect.width - 0.5 - start.zoom / 2,
        start.rect.x - 0.5 + start.zoom / 2,
      ),
      y: clamp(
        start.pan.y + dy,
        start.rect.y + start.rect.height - 0.5 - start.zoom / 2,
        start.rect.y - 0.5 + start.zoom / 2,
      ),
    },
  });
  const move = (start: CropState, dx: number, dy: number): CropState => ({
    ...start,
    rect: {
      ...start.rect,
      x: clamp(start.rect.x + dx, 0, 1 - start.rect.width),
      y: clamp(start.rect.y + dy, 0, 1 - start.rect.height),
    },
  });
  const resize = (start: CropState, handle: Handle, dx: number, dy: number): CropState => ({
    ...start,
    rect: resizeRect(
      start.rect,
      handle,
      dx,
      dy,
      relativeRatio,
      Math.min(1, 24 / width),
      Math.min(1, 24 / height),
    ),
  });
  const zoom = (start: CropState, delta: number): CropState =>
    pan({ ...start, zoom: clamp(start.zoom + delta, 1, 5) }, 0, 0);
  const begin = (event: TargetedPointerEvent<HTMLElement>, mode: Drag["mode"]) => {
    if (
      disabled ||
      event.button !== 0 ||
      event.ctrlKey ||
      event.metaKey ||
      event.altKey ||
      drag.current
    )
      return;
    event.preventDefault();
    event.stopPropagation();
    const box = frame.current?.getBoundingClientRect();
    if (!box) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    drag.current = {
      id: event.pointerId,
      x: event.clientX,
      y: event.clientY,
      width: box.width,
      height: box.height,
      start: current.current,
      mode,
      changed: false,
    };
  };
  const pointerMove = (event: TargetedPointerEvent<HTMLElement>) => {
    const active = drag.current;
    if (!active || active.id !== event.pointerId || disabled) return;
    event.preventDefault();
    const dx = (event.clientX - active.x) / active.width,
      dy = (event.clientY - active.y) / active.height;
    const next =
      active.mode === "pan"
        ? pan(active.start, dx, dy)
        : active.mode === "move"
          ? move(active.start, dx, dy)
          : resize(active.start, active.mode, dx, dy);
    active.changed = change(next, active.changed) || active.changed;
  };
  const end = (event: TargetedPointerEvent<HTMLElement>) => {
    if (drag.current?.id !== event.pointerId) return;
    drag.current = null;
    if (event.currentTarget.hasPointerCapture(event.pointerId))
      event.currentTarget.releasePointerCapture(event.pointerId);
  };
  const keyDown = (event: TargetedKeyboardEvent<HTMLElement>, handle?: Handle) => {
    if (disabled || event.ctrlKey || event.metaKey || event.altKey) return;
    if (event.key === "Escape") {
      const active = drag.current;
      if (active) {
        event.preventDefault();
        event.stopPropagation();
        change(active.start, active.changed);
        drag.current = null;
      }
      return;
    }
    const step = event.shiftKey ? 10 : 1;
    const dx =
      event.key === "ArrowLeft" ? -step / width : event.key === "ArrowRight" ? step / width : 0;
    const dy =
      event.key === "ArrowUp" ? -step / height : event.key === "ArrowDown" ? step / height : 0;
    let next: CropState;
    if (dx || dy)
      next = handle ? resize(current.current, handle, dx, dy) : pan(current.current, dx, dy);
    else if (["+", "=", "-", "_"].includes(event.key))
      next = zoom(current.current, event.key === "-" || event.key === "_" ? -0.1 : 0.1);
    else return;
    event.preventDefault();
    event.stopPropagation();
    keyChanged.current = change(next, event.repeat && keyChanged.current) || keyChanged.current;
  };
  const angleInput = (value: string) => {
    if (value.trim() === "" || !Number.isFinite(Number(value))) return;
    angleChanged.current =
      change(
        { ...current.current, straighten: clamp(Number(value), -45, 45) },
        angleChanged.current,
      ) || angleChanged.current;
  };

  return (
    <div ref={container} class="npe-image-stage" aria-disabled={disabled}>
      <p id={instructions} class="npe-image-stage__instructions">
        {__("ImageStage.Instructions")}
      </p>
      <div class="npe-image-stage__area">
        <div
          ref={frame}
          class="npe-image-stage__frame"
          style={{ width: `${width}px`, height: `${height}px` }}
        >
          <div class="npe-image-stage__preview">
            <img
              src={asset.url}
              alt=""
              draggable={false}
              style={{
                width: `${asset.width * scale}px`,
                height: `${asset.height * scale}px`,
                transform: `translate(-50%, -50%) translate(${state.pan.x * width}px, ${state.pan.y * height}px) rotate(${state.quarterTurns * 90 + state.straighten}deg) scale(${state.zoom * (state.flipH ? -1 : 1)}, ${state.zoom * (state.flipV ? -1 : 1)})`,
              }}
            />
            <span
              class="npe-image-stage__shade"
              aria-hidden="true"
              style={{
                clipPath: `polygon(evenodd, 0 0, 100% 0, 100% 100%, 0 100%, 0 0, ${state.rect.x * 100}% ${state.rect.y * 100}%, ${state.rect.x * 100}% ${(state.rect.y + state.rect.height) * 100}%, ${(state.rect.x + state.rect.width) * 100}% ${(state.rect.y + state.rect.height) * 100}%, ${(state.rect.x + state.rect.width) * 100}% ${state.rect.y * 100}%, ${state.rect.x * 100}% ${state.rect.y * 100}%)`,
              }}
            />
          </div>
          <div
            class="npe-image-stage__crop"
            role="group"
            tabIndex={disabled ? -1 : 0}
            aria-label={__("ImageStage.Image")}
            aria-describedby={instructions}
            style={{
              left: `${state.rect.x * 100}%`,
              top: `${state.rect.y * 100}%`,
              width: `${state.rect.width * 100}%`,
              height: `${state.rect.height * 100}%`,
            }}
            onPointerDown={(event) => begin(event, event.shiftKey ? "move" : "pan")}
            onPointerMove={pointerMove}
            onPointerUp={end}
            onPointerCancel={end}
            onLostPointerCapture={end}
            onKeyDown={(event) => {
              if (event.target === event.currentTarget) keyDown(event);
            }}
            onKeyUp={() => {
              keyChanged.current = false;
            }}
            onBlur={() => {
              keyChanged.current = false;
            }}
          >
            <span class="npe-image-stage__grid" aria-hidden="true" />
            {handles.map((handle) => (
              <button
                key={handle}
                type="button"
                class={`npe-image-stage__handle npe-image-stage__handle--${handle}`}
                aria-label={labels[handle]}
                disabled={disabled}
                onPointerDown={(event) => begin(event, handle)}
                onPointerMove={pointerMove}
                onPointerUp={end}
                onPointerCancel={end}
                onLostPointerCapture={end}
                onKeyDown={(event) => keyDown(event, handle)}
              />
            ))}
          </div>
        </div>
      </div>
      <div class="npe-image-stage__straighten">
        <div class="npe-image-stage__ruler"
          onPointerDown={event => {
            if (disabled || event.button !== 0) return;
            event.preventDefault();
            event.stopPropagation();
            angleRange.current?.focus();
            event.currentTarget.setPointerCapture(event.pointerId);
            angleChanged.current = false;
            rulerDrag.current = { id: event.pointerId, x: event.clientX, value: current.current.straighten };
          }}
          onPointerMove={event => {
            const start = rulerDrag.current;
            if (!start || start.id !== event.pointerId || disabled) return;
            // 原生标尺每度六像素；移动刻度，指针始终留在中央。
            angleInput(String(Math.round((start.value - (event.clientX - start.x) / 6) * 10) / 10));
          }}
          onPointerUp={event => {
            if (rulerDrag.current?.id !== event.pointerId) return;
            rulerDrag.current = null;
            angleChanged.current = false;
            if (event.currentTarget.hasPointerCapture(event.pointerId)) event.currentTarget.releasePointerCapture(event.pointerId);
          }}
          onPointerCancel={() => { rulerDrag.current = null; angleChanged.current = false; }}
          onLostPointerCapture={() => { rulerDrag.current = null; angleChanged.current = false; }}
        >
          <div class="npe-image-stage__strip" aria-hidden="true">
            <svg class="npe-image-stage__ticks" width="540" height="32" viewBox="-270 0 540 32"
              style={{ transform: `translateX(calc(-50% - ${state.straighten * 6}px))` }}>
              {Array.from({ length: 91 }, (_, index) => index - 45).map(angle => {
                const kind = angle % 15 === 0 ? "major" : angle % 5 === 0 ? "mid" : "minor";
                const height = kind === "major" ? 14 : kind === "mid" ? 8 : 4;
                return <line key={angle} class={`npe-image-stage__tick npe-image-stage__tick--${kind}`}
                  x1={angle * 6} x2={angle * 6} y1={32 - height} y2={32} />;
              })}
              {[-45, -30, -15, 0, 15, 30, 45].map(angle => <text key={angle}
                class="npe-image-stage__tick-label" x={angle * 6} y={11} text-anchor="middle">{angle}°</text>)}
            </svg>
          </div>
          <span class="npe-image-stage__active-angle" aria-hidden="true"><span>{state.straighten}°</span></span>
          <span class="npe-image-stage__pointer" aria-hidden="true" />
          <input
            ref={angleRange}
            type="range"
            min={-45}
            max={45}
            step={0.1}
            value={state.straighten}
            aria-label={__("ImageStage.Straighten")}
            aria-valuetext={`${state.straighten}°`}
            disabled={disabled}
            onPointerDown={() => {
              angleChanged.current = false;
            }}
            onPointerUp={() => {
              angleChanged.current = false;
            }}
            onPointerCancel={() => {
              angleChanged.current = false;
            }}
            onInput={(event) => angleInput(event.currentTarget.value)}
            onKeyDown={(event) => {
              if (!event.repeat) angleChanged.current = false;
              if (["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key)) {
                event.preventDefault();
                const direction = event.key === "ArrowLeft" || event.key === "ArrowDown" ? -1 : 1;
                angleInput(String(Math.round((current.current.straighten + direction * 0.1) * 10) / 10));
              }
              if (
                [
                  "ArrowLeft",
                  "ArrowRight",
                  "ArrowUp",
                  "ArrowDown",
                  "Home",
                  "End",
                  "PageUp",
                  "PageDown",
                ].includes(event.key)
              )
                event.stopPropagation();
            }}
            onKeyUp={() => {
              angleChanged.current = false;
            }}
            onBlur={() => {
              angleChanged.current = false;
            }}
          />
        </div>
      </div>
    </div>
  );
}
