/** 背景图片保留独立属性；颜色、梯度与引用子树不随图片重置。 */
import { __ } from "@netpress/editor-sdk";
import { useEffect, useRef, useState } from "preact/hooks";
import type { TargetedPointerEvent } from "preact";
import type { Node } from "prosemirror-model";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { MenuContent } from "../app/components/DropdownMenu";
import { ToggleControl } from "../app/sidebar/controls/controls";
import { bindingsOf } from "../bindings/service";
import { blockTarget } from "../canvas/blocks";
import {
  BACKGROUND_ATTRIBUTES,
  backgroundSetting,
  normalizeBackgroundImage,
} from "../schema/background";
import type { EditorStore } from "../ui/store";
import type { MediaInfo } from "../media/service";
import { UnitInput } from "./layout/UnitInput";
import "./BackgroundImageRow.css";

const ATTRS = BACKGROUND_ATTRIBUTES;

export function BackgroundImageRow({
  store,
  node,
  prefix,
  onChange,
  readResponsiveAttrs,
  disabled = false,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
  readonly readResponsiveAttrs?: ((attrs: Readonly<Record<string, unknown>>) => Readonly<Record<string, unknown>>) | undefined;
  readonly disabled?: boolean | undefined;
}) {
  const [open, setOpen] = useState(false);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [mediaMenu, setMediaMenu] = useState(false);
  const anchor = useRef<HTMLButtonElement>(null);
  const attachment = useRef<HTMLButtonElement>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  const working = useRef(false);
  const alive = useRef(true);
  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);
  const raw = node.attrs.backgroundImage;
  const image = normalizeBackgroundImage(raw);
  const bindings = bindingsOf(node);
  const bound = (names: readonly string[]) => disabled || names.some((name) => !!bindings[name]);
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (!bound(Object.keys(patch))) onChange(patch, true);
  };
  const reset = () => {
    change(Object.fromEntries(ATTRS.map((name) => [name, null])));
    setOpen(false);
    setMediaMenu(false);
    anchor.current?.focus();
  };
  const loadImage = async (load: () => Promise<MediaInfo | undefined>, failure: string) => {
    if (bound(["backgroundImage"]) || working.current) return;
    working.current = true;
    setPending(true);
    setError(null);
    try {
      const selected = await load();
      const current = blockTarget(store.state)?.node;
      if (
        !alive.current ||
        !selected ||
        !current ||
        current?.attrs.id !== node.attrs.id ||
        (readResponsiveAttrs ? readResponsiveAttrs(current.attrs).backgroundImage ?? null : current.attrs.backgroundImage) !== (raw ?? null) ||
        bindingsOf(current).backgroundImage ||
        (readResponsiveAttrs && bindingsOf(current).viewportStyles) ||
        !store.canvas.view.editable
      )
        return;
      if (!selected.mimeType.startsWith("image/")) return;
      const replacement = normalizeBackgroundImage({
        url: selected.url,
        id: selected.id,
        source: "file",
        title: selected.title || selected.fileName,
      });
      if (!replacement) return;
      onChange(
        {
          backgroundImage: replacement,
        },
        true,
      );
    } catch {
      if (alive.current) setError(failure);
    } finally {
      working.current = false;
      if (alive.current) {
        setPending(false);
        (attachment.current ?? anchor.current)?.focus();
      }
    }
  };
  const pick = () => {
    if (store.media.canPick)
      void loadImage(
        async () => (await store.media.pick({ mime: "image/" }))?.[0],
        __("MediaControl.CouldNotOpenThePicker"),
      );
  };
  const upload = (file: File | undefined) => {
    if (file && store.media.canUpload && file.type.startsWith("image/"))
      void loadImage(() => store.media.upload(file), __("Files.UploadFailed"));
  };
  const size = backgroundSetting("backgroundSize", node.attrs.backgroundSize) ?? "cover";
  const mode = size === "cover" || size === "contain" ? size : "auto";
  const position =
    backgroundSetting("backgroundPosition", node.attrs.backgroundPosition)?.split(/\s+/) ?? [];
  const coordinate = (index: number) => {
    const value = position[index];
    if (!value) return undefined;
    if (value === "center") return 50;
    if (value === "left" || value === "top") return 0;
    if (value === "right" || value === "bottom") return 100;
    return Number.parseFloat(value);
  };
  const setPosition = (x: number, y: number) => {
    const coordinateText = (value: number) => {
      const clamped = Math.max(0, Math.min(100, value));
      return clamped === 0 ? "0" : `${clamped}%`;
    };
    change({ backgroundPosition: `${coordinateText(x)} ${coordinateText(y)}` });
  };
  const defaultPosition = mode === "contain" ? 50 : 0;
  const x = coordinate(0) ?? defaultPosition,
    y = coordinate(1) ?? defaultPosition;
  const modeBound = bound(["backgroundSize", "backgroundPosition", "backgroundRepeat"]);
  const pointerPosition = (event: TargetedPointerEvent<HTMLButtonElement>) => {
    const rect = event.currentTarget.getBoundingClientRect();
    if (rect.width && rect.height)
      setPosition(
        ((event.clientX - rect.left) / rect.width) * 100,
        ((event.clientY - rect.top) / rect.height) * 100,
      );
  };
  const nativeFileInput = (
    <input
      ref={fileInput}
      type="file"
      class="np-sr"
      accept="image/*"
      aria-label={__("BackgroundImage.ChooseFile")}
      disabled={bound(["backgroundImage"]) || !store.media.canUpload || pending}
      onChange={(event) => {
        const file = event.currentTarget.files?.[0];
        event.currentTarget.value = "";
        upload(file);
      }}
    />
  );
  const mediaOptions = () => (
    <Popover
      anchor={attachment.current ?? anchor.current}
      placement="bottom-start"
      label={__("BackgroundImage.ChooseFile")}
      class="npe-background-image__menu"
      onClose={() => {
        setMediaMenu(false);
        (attachment.current ?? anchor.current)?.focus();
      }}
    >
      <MenuContent
        onClose={() => {
          setMediaMenu(false);
          (attachment.current ?? anchor.current)?.focus();
        }}
        groups={[
          {
            items: [
              {
                id: "library",
                label: __("InserterLibrary.OpenMediaLibrary"),
                disabled: bound(["backgroundImage"]) || !store.media.canPick || pending,
                onSelect: pick,
              },
              {
                id: "upload",
                label: __("Gallery.Upload"),
                disabled: bound(["backgroundImage"]) || !store.media.canUpload || pending,
                onSelect: () => fileInput.current?.click(),
              },
              ...(image
                ? [
                    {
                      id: "reset",
                      label: __("ColorRow.Reset"),
                      disabled: bound(ATTRS) || pending,
                      onSelect: reset,
                    },
                  ]
                : []),
            ],
          },
        ]}
      />
    </Popover>
  );
  return (
    <div class="npe-background-image">
      <div class="npe-background-image__row">
        <button
          ref={anchor}
          type="button"
          class="npe-background-image__toggle"
          disabled={
            pending ||
            (!image &&
              (bound(["backgroundImage"]) || (!store.media.canPick && !store.media.canUpload)))
          }
          aria-label={image ? __("BackgroundImage.Options") : __("BackgroundImage.Empty")}
          aria-expanded={image ? open : mediaMenu}
          aria-haspopup={image ? "dialog" : "menu"}
          onClick={() => {
            if (image) {
              setMediaMenu(false);
              setOpen(!open);
            } else setMediaMenu(!mediaMenu);
          }}
        >
          {image ? (
            <>
              <img src={image.url} alt="" />
              <span>{image.title || __("BackgroundImage.Image")}</span>
            </>
          ) : (
            <>
              <span>{__("BackgroundImage.Image")}</span>
              <span>{__("BackgroundImage.NotSelected")}</span>
            </>
          )}
        </button>
        {image && (
          <Button
            icon="reset"
            size="small"
            label={__("ColorRow.Reset")}
            disabled={bound(ATTRS) || pending}
            onClick={reset}
          />
        )}
      </div>
      {error && <p role="alert">{error}</p>}
      {!image && (
        <>
          {nativeFileInput}
          {mediaMenu && mediaOptions()}
        </>
      )}
      {open && image && (
        <Popover
          anchor={anchor.current}
          placement="left-start"
          width={260}
          label={__("BackgroundImage.Options")}
          role="dialog"
          class="npe-background-image__popover"
          trapFocus
          onClose={() => {
            setMediaMenu(false);
            setOpen(false);
          }}
        >
          <button
            ref={attachment}
            type="button"
            class="npe-background-image__attachment"
            aria-haspopup="menu"
            aria-expanded={mediaMenu}
            onClick={() => setMediaMenu(!mediaMenu)}
            disabled={pending}
          >
            <img src={image.url} alt="" />
            <span>{image.title || __("BackgroundImage.Image")}</span>
          </button>
          {nativeFileInput}
          {mediaMenu && mediaOptions()}
          <fieldset class="npe-background-image__focus" disabled={!!bindings.backgroundPosition}>
            <legend>{__("BackgroundImage.FocalPoint")}</legend>
            <button
              type="button"
              class="npe-background-image__preview"
              aria-label={__("BackgroundImage.MediaPreview")}
              onPointerDown={(event) => {
                if (event.button !== 0) return;
                event.currentTarget.setPointerCapture?.(event.pointerId);
                pointerPosition(event);
              }}
              onPointerMove={(event) => {
                if (event.buttons === 1) pointerPosition(event);
              }}
              onPointerUp={(event) => {
                if (event.currentTarget.hasPointerCapture?.(event.pointerId))
                  event.currentTarget.releasePointerCapture(event.pointerId);
              }}
              onKeyDown={(event) => {
                const move = {
                  ArrowLeft: [-1, 0],
                  ArrowRight: [1, 0],
                  ArrowUp: [0, -1],
                  ArrowDown: [0, 1],
                }[event.key];
                if (move) {
                  event.preventDefault();
                  setPosition(
                    x + move[0]! * (event.shiftKey ? 10 : 1),
                    y + move[1]! * (event.shiftKey ? 10 : 1),
                  );
                }
              }}
            >
              <img src={image.url} alt="" />
              <span style={{ left: `${x}%`, top: `${y}%` }} />
            </button>
            <div class="npe-background-image__coordinates">
              {[0, 1].map((index) => (
                <label key={index}>
                  {index === 0 ? __("BackgroundImage.Left") : __("BackgroundImage.Top")}
                  <span>
                    <input
                      type="number"
                      min="0"
                      max="100"
                      aria-label={
                        index === 0
                          ? __("BackgroundImage.FocalLeft")
                          : __("BackgroundImage.FocalTop")
                      }
                      value={coordinate(index) ?? (mode === "contain" ? 50 : "")}
                      onInput={(event) => {
                        const value = event.currentTarget.value;
                        if (value === "") {
                          change({ backgroundPosition: null });
                          return;
                        }
                        if (value !== "" && Number.isFinite(Number(value)))
                          setPosition(
                            index === 0 ? Number(value) : x,
                            index === 1 ? Number(value) : y,
                          );
                      }}
                    />
                    %
                  </span>
                </label>
              ))}
            </div>
          </fieldset>
          <ToggleControl
            label={__("BackgroundImage.Fixed")}
            checked={node.attrs.backgroundAttachment === "fixed"}
            disabled={!!bindings.backgroundAttachment}
            onChange={(value) => change({ backgroundAttachment: value ? "fixed" : null })}
          />
          <fieldset class="npe-background-image__sizes" disabled={modeBound}>
            <legend>{__("DimensionsPanel.Size")}</legend>
            <div>
              {[
                ["cover", __("BackgroundImage.Cover")],
                ["contain", __("BackgroundImage.Contain")],
                ["auto", __("BackgroundImage.Tile")],
              ].map(([value, label]) => (
                <label key={value}>
                  <input
                    type="radio"
                    name={`${prefix}-backgroundSize`}
                    value={value}
                    checked={mode === value}
                    onChange={() =>
                      change({
                        backgroundSize: value,
                        backgroundPosition: null,
                        backgroundRepeat: value === "contain" ? "no-repeat" : null,
                      })
                    }
                  />
                  {label}
                </label>
              ))}
            </div>
          </fieldset>
          <p>
            {mode === "cover"
              ? __("BackgroundImage.CoverHelp")
              : mode === "contain"
                ? __("BackgroundImage.ContainHelp")
                : __("BackgroundImage.TileHelp")}
          </p>
          <div class="npe-background-image__size-controls">
            <UnitInput
              id={`${prefix}-backgroundWidth`}
              label={__("BackgroundImage.Width")}
              icon="width"
              value={mode === "auto" && size !== "auto" ? size : ""}
              disabled={mode !== "auto" || !!bindings.backgroundSize}
              onChange={(value) => {
                if (!value || Number.parseFloat(value) >= 0)
                  change({ backgroundSize: value || "auto" });
              }}
            />
            <ToggleControl
              label={__("BackgroundImage.Repeat")}
              checked={mode !== "cover" && node.attrs.backgroundRepeat !== "no-repeat"}
              disabled={mode === "cover" || !!bindings.backgroundRepeat}
              onChange={(value) => change({ backgroundRepeat: value ? null : "no-repeat" })}
            />
          </div>
        </Popover>
      )}
    </div>
  );
}
