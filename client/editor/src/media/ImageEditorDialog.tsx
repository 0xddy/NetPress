import { __ } from "@netpress/editor-sdk";
import { createPortal } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { ImageCropStage } from "./ImageCropStage";
import {
  imageDetails,
  cropOperations,
  initialCrop,
  selectCropAspect,
  type CropAspect,
  type CropState,
  type ImageDetails,
  type ImageEditorDialogProps,
} from "./image-editor";
import "./ImageEditorDialog.css";

interface Snapshot {
  readonly crop: CropState;
  readonly details: ImageDetails;
}
interface History {
  readonly current: Snapshot;
  readonly prev: readonly Snapshot[];
  readonly next: readonly Snapshot[];
}
const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);

/** 媒体编辑草稿与撤销栈保留在弹窗内，只有保存才交给宿主。 */
export function ImageEditorDialog({ asset, onClose, onSave }: ImageEditorDialogProps) {
  const [initial] = useState<Snapshot>(() => ({ crop: initialCrop, details: imageDetails(asset) }));
  const [history, setHistory] = useState<History>({ current: initial, prev: [], next: [] });
  const [tab, setTab] = useState<"crop" | "details">("crop");
  const [sidebar, setSidebar] = useState(true);
  const [help, setHelp] = useState(false);
  const [confirm, setConfirm] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const frame = useRef<HTMLDivElement>(null);
  const returnFocus = useRef<HTMLElement | null>(null);
  const overlayWasOpen = useRef(false);
  const detailMerge = useRef(false);
  const saving = useRef(false);
  const { crop, details } = history.current;
  const dirty = !same(details, initial.details) || cropOperations(asset, crop).length > 0;
  const cropDisabled = busy || asset.canCreateEditedCopy === false;
  const change = (next: Snapshot, merge = false) => {
    if (saving.current) return;
    setHistory((old) =>
      same(old.current, next)
        ? old
        : {
            current: next,
            prev: merge ? old.prev : [...old.prev, old.current],
            next: [],
          },
    );
    setError("");
  };
  const changeCrop = (next: CropState, merge = false) => {
    if (!cropDisabled) change({ crop: next, details }, merge);
  };
  const zoom = (delta: number) => {
    const value = Math.min(5, Math.max(1, Math.round((crop.zoom + delta) * 100) / 100));
    const clamp = (position: number, start: number, size: number) =>
      Math.min(start - 0.5 + value / 2, Math.max(start + size - 0.5 - value / 2, position));
    changeCrop({
      ...crop,
      zoom: value,
      pan: {
        x: clamp(crop.pan.x, crop.rect.x, crop.rect.width),
        y: clamp(crop.pan.y, crop.rect.y, crop.rect.height),
      },
    });
  };
  const undo = () => {
    if (saving.current) return;
    setHistory((old) =>
      old.prev.length
        ? {
            current: old.prev[old.prev.length - 1]!,
            prev: old.prev.slice(0, -1),
            next: [old.current, ...old.next],
          }
        : old,
    );
    detailMerge.current = false;
  };
  const redo = () => {
    if (saving.current) return;
    setHistory((old) =>
      old.next.length
        ? {
            current: old.next[0]!,
            prev: [...old.prev, old.current],
            next: old.next.slice(1),
          }
        : old,
    );
    detailMerge.current = false;
  };
  const requestClose = () => {
    if (saving.current) return;
    if (dirty) {
      returnFocus.current = document.activeElement as HTMLElement;
      setConfirm(true);
    } else onClose();
  };
  const dismissOverlay = () => {
    setConfirm(false);
    setHelp(false);
  };
  const save = async () => {
    if (!dirty || saving.current) return;
    saving.current = true;
    setBusy(true);
    setError("");
    try {
      await onSave(crop, details);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : __("ImageDialog.SaveError"));
    } finally {
      saving.current = false;
      setBusy(false);
    }
  };
  useLayoutEffect(() => {
    const opener = document.activeElement;
    const overflow = document.body.style.overflow;
    document.body.style.overflow = "hidden";
    frame.current?.focus();
    return () => {
      document.body.style.overflow = overflow;
      queueMicrotask(() => {
        if (opener instanceof HTMLElement && opener.isConnected) opener.focus();
      });
    };
  }, []);
  useLayoutEffect(() => {
    if (confirm || help)
      frame.current?.querySelector<HTMLElement>(".npe-image-editor__overlay button")?.focus();
    else if (overlayWasOpen.current) returnFocus.current?.focus();
    overlayWasOpen.current = confirm || help;
  }, [confirm, help]);
  useLayoutEffect(() => {
    const key = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        event.preventDefault();
        event.stopImmediatePropagation();
        if (confirm || help) dismissOverlay();
        else requestClose();
        return;
      }
      if (
        !confirm &&
        !help &&
        (event.ctrlKey || event.metaKey) &&
        !event.altKey &&
        !(
          event.target instanceof Element &&
          event.target.closest("input, textarea, select, [contenteditable='true']")
        )
      ) {
        if (event.key.toLowerCase() === "z" || event.key.toLowerCase() === "y") {
          event.preventDefault();
          event.stopImmediatePropagation();
          if (event.shiftKey || event.key.toLowerCase() === "y") redo();
          else undo();
        }
      }
      if (event.key !== "Tab") return;
      const scope =
        frame.current?.querySelector<HTMLElement>(".npe-image-editor__overlay") ?? frame.current;
      const focusable = [
        ...(scope?.querySelectorAll<HTMLElement>(
          "button, input, select, textarea, a[href], [tabindex='0']",
        ) ?? []),
      ].filter(
        (el) => !el.hasAttribute("disabled") && el.tabIndex >= 0 && el.getClientRects().length > 0,
      );
      const first = focusable[0],
        last = focusable[focusable.length - 1];
      if (!first || !last) {
        event.preventDefault();
        scope?.focus();
        return;
      }
      if (
        event.shiftKey &&
        (document.activeElement === first || document.activeElement === scope)
      ) {
        event.preventDefault();
        last.focus();
      } else if (
        !event.shiftKey &&
        (document.activeElement === last || !scope?.contains(document.activeElement))
      ) {
        event.preventDefault();
        first.focus();
      }
    };
    const focus = (event: FocusEvent) => {
      const scope =
        frame.current?.querySelector<HTMLElement>(".npe-image-editor__overlay") ?? frame.current;
      if (scope && event.target instanceof Node && !scope.contains(event.target)) scope.focus();
    };
    window.addEventListener("keydown", key, true);
    document.addEventListener("focusin", focus);
    return () => {
      window.removeEventListener("keydown", key, true);
      document.removeEventListener("focusin", focus);
    };
  });
  const editDetails = (key: keyof ImageDetails, value: string) => {
    change({ crop, details: { ...details, [key]: value } }, detailMerge.current);
    detailMerge.current = true;
  };
  const date = new Date(asset.createdAt);
  const dateLabel = Number.isNaN(date.getTime())
    ? asset.createdAt
    : date.toLocaleString(document.documentElement.lang || undefined);
  const sizes =
    asset.size >= 1048576
      ? `${(asset.size / 1048576).toFixed(2)} MB`
      : `${(asset.size / 1024).toFixed(2)} KB`;
  return createPortal(
    <div class="npe-image-editor-backdrop">
      <div
        class="npe-image-editor"
        ref={frame}
        role="dialog"
        aria-modal="true"
        aria-label={__("ImageDialog.EditMedia")}
        aria-busy={busy}
        tabIndex={-1}
      >
        <div class="npe-image-editor__main" inert={confirm || help}>
          <header class="npe-image-editor__header">
            <h1>{__("ImageDialog.EditMedia")}</h1>
            <Button
              icon="keyboard"
              label={__("ImageDialog.KeyboardShortcuts")}
              disabled={busy}
              onClick={(event) => {
                returnFocus.current = event.currentTarget;
                setHelp(true);
              }}
            />
            <Button
              icon="drawer-right"
              label={__("ImageDialog.Details")}
              pressed={sidebar}
              aria-expanded={sidebar}
              aria-controls="npe-image-editor-sidebar"
              disabled={busy}
              onClick={() => setSidebar(!sidebar)}
            />
            <Button
              icon="close"
              label={__("ImageDialog.Close")}
              disabled={busy}
              onClick={requestClose}
            />
          </header>
          <div class={`npe-image-editor__body ${sidebar ? "has-sidebar" : ""}`}>
            <div class="npe-image-editor__stage">
              <ImageCropStage
                asset={asset}
                state={crop}
                onChange={changeCrop}
                disabled={cropDisabled}
              />
            </div>
            {sidebar && (
              <aside
                class="npe-image-editor__sidebar"
                id="npe-image-editor-sidebar"
                aria-label={__("ImageDialog.MediaDetails")}
              >
                <div
                  class="npe-image-editor__tabs"
                  role="tablist"
                  aria-label={__("ImageDialog.MediaDetails")}
                  onKeyDown={(event) => {
                    if (busy) return;
                    if (["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) {
                      event.preventDefault();
                      const next =
                        event.key === "Home"
                          ? "crop"
                          : event.key === "End"
                            ? "details"
                            : tab === "crop"
                              ? "details"
                              : "crop";
                      setTab(next);
                      frame.current
                        ?.querySelector<HTMLElement>(`#npe-image-editor-tab-${next}`)
                        ?.focus();
                    }
                  }}
                >
                  <button
                    id="npe-image-editor-tab-crop"
                    type="button"
                    role="tab"
                    disabled={busy}
                    aria-selected={tab === "crop"}
                    aria-controls="npe-image-editor-crop"
                    tabIndex={tab === "crop" ? 0 : -1}
                    onClick={() => setTab("crop")}
                  >
                    {__("ImageDialog.Crop")}
                  </button>
                  <button
                    id="npe-image-editor-tab-details"
                    type="button"
                    role="tab"
                    disabled={busy}
                    aria-selected={tab === "details"}
                    aria-controls="npe-image-editor-details"
                    tabIndex={tab === "details" ? 0 : -1}
                    onClick={() => setTab("details")}
                  >
                    {__("ImageDialog.Details")}
                  </button>
                  <Button
                    icon="close-small"
                    label={__("ImageDialog.ClosePanel")}
                    disabled={busy}
                    size="compact"
                    onClick={() => {
                      setSidebar(false);
                      frame.current
                        ?.querySelector<HTMLElement>("[aria-controls='npe-image-editor-sidebar']")
                        ?.focus();
                    }}
                  />
                </div>
                {tab === "crop" ? (
                  <div
                    id="npe-image-editor-crop"
                    role="tabpanel"
                    aria-labelledby="npe-image-editor-tab-crop"
                    class="npe-image-editor__tools"
                  >
                    <div class="npe-image-editor__tool-row">
                      <fieldset disabled={cropDisabled}>
                        <legend>{__("ImageDialog.Rotate")}</legend>
                        <Button
                          icon="rotate-left"
                          label={__("ImageDialog.RotateLeft")}
                          disabled={cropDisabled}
                          onClick={() =>
                            changeCrop({ ...crop, quarterTurns: (crop.quarterTurns + 3) % 4 })
                          }
                        />
                        <Button
                          icon="rotate-left"
                          class="npe-image-editor__rotate-right"
                          label={__("ImageDialog.RotateRight")}
                          disabled={cropDisabled}
                          onClick={() =>
                            changeCrop({ ...crop, quarterTurns: (crop.quarterTurns + 1) % 4 })
                          }
                        />
                      </fieldset>
                      <fieldset disabled={cropDisabled}>
                        <legend>{__("ImageDialog.Flip")}</legend>
                        <Button
                          label={__("ImageDialog.FlipHorizontal")}
                          pressed={crop.flipH}
                          disabled={cropDisabled}
                          onClick={() => changeCrop({ ...crop, flipH: !crop.flipH })}
                        >
                          <svg
                            width="24"
                            height="24"
                            viewBox="0 0 24 24"
                            fill="none"
                            stroke="currentColor"
                            aria-hidden="true"
                          >
                            <path d="M12 2v20" stroke-dasharray="2 2" />
                            <path d="M8 5H5v14h3m8-14h3v14h-3" />
                          </svg>
                        </Button>
                        <Button
                          label={__("ImageDialog.FlipVertical")}
                          pressed={crop.flipV}
                          disabled={cropDisabled}
                          onClick={() => changeCrop({ ...crop, flipV: !crop.flipV })}
                        >
                          <svg
                            width="24"
                            height="24"
                            viewBox="0 0 24 24"
                            fill="none"
                            stroke="currentColor"
                            aria-hidden="true"
                          >
                            <path d="M2 12h20" stroke-dasharray="2 2" />
                            <path d="M5 8V5h14v3M5 16v3h14v-3" />
                          </svg>
                        </Button>
                      </fieldset>
                    </div>
                    <fieldset disabled={cropDisabled}>
                      <legend>{__("ImageDialog.Zoom")}</legend>
                      <Button
                        icon="plus"
                        label={__("ImageDialog.ZoomIn")}
                        disabled={cropDisabled || crop.zoom >= 5}
                        onClick={() => zoom(0.1)}
                      />
                      <Button
                        icon="minus"
                        label={__("ImageDialog.ZoomOut")}
                        disabled={cropDisabled || crop.zoom <= 1}
                        onClick={() => zoom(-0.1)}
                      />
                    </fieldset>
                    <label class="npe-image-editor__field">
                      {__("ImageDialog.AspectRatio")}
                      <select
                        value={crop.aspect}
                        disabled={cropDisabled}
                        onChange={(event) =>
                          changeCrop(
                            selectCropAspect(asset, crop, event.currentTarget.value as CropAspect),
                          )
                        }
                      >
                        <option value="free">{__("ImageDialog.AspectFree")}</option>
                        <option value="original">{__("ImageDialog.AspectOriginal")}</option>
                        <option value="1:1">{__("ImageDialog.AspectSquare")}</option>
                        <option value="4:3">{__("ImageDialog.AspectStandard")}</option>
                        <option value="3:4">{__("ImageDialog.AspectPortrait")}</option>
                        <option value="3:2">{__("ImageDialog.AspectClassic")}</option>
                        <option value="2:3">{__("ImageDialog.AspectClassicPortrait")}</option>
                        <option value="16:9">{__("ImageDialog.AspectWide")}</option>
                        <option value="9:16">{__("ImageDialog.AspectTall")}</option>
                      </select>
                    </label>
                  </div>
                ) : (
                  <div
                    id="npe-image-editor-details"
                    role="tabpanel"
                    aria-labelledby="npe-image-editor-tab-details"
                    class="npe-image-editor__details"
                  >
                    <label class="npe-image-editor__field">
                      {__("ImageDialog.Title")}
                      <input
                        value={details.title}
                        disabled={busy}
                        onFocus={() => {
                          detailMerge.current = false;
                        }}
                        onInput={(e) => editDetails("title", e.currentTarget.value)}
                      />
                    </label>
                    <label class="npe-image-editor__field">
                      {__("ImageDialog.Alt")}
                      <textarea
                        value={details.alt}
                        disabled={busy}
                        aria-describedby="npe-image-editor-alt-help"
                        onFocus={() => {
                          detailMerge.current = false;
                        }}
                        onInput={(e) => editDetails("alt", e.currentTarget.value)}
                      />
                    </label>
                    <p id="npe-image-editor-alt-help" class="npe-image-editor__hint">
                      <a
                        href="https://www.w3.org/WAI/tutorials/images/decision-tree/"
                        target="_blank"
                        rel="noopener noreferrer"
                      >
                        {__("BlockFormats.DescribeImagePurpose")}
                      </a>{" "}
                      {__("BlockFormats.DecorativeImage")}
                    </p>
                    <label class="npe-image-editor__field">
                      {__("ImageDialog.Caption")}
                      <textarea
                        value={details.caption}
                        disabled={busy}
                        onFocus={() => {
                          detailMerge.current = false;
                        }}
                        onInput={(e) => editDetails("caption", e.currentTarget.value)}
                      />
                    </label>
                    <label class="npe-image-editor__field">
                      {__("ImageDialog.Description")}
                      <textarea
                        rows={5}
                        value={details.description}
                        disabled={busy}
                        onFocus={() => {
                          detailMerge.current = false;
                        }}
                        onInput={(e) => editDetails("description", e.currentTarget.value)}
                      />
                    </label>
                    <dl class="npe-image-editor__metadata">
                      <dt>{__("ImageDialog.Date")}</dt>
                      <dd>{dateLabel}</dd>
                      <dt>{__("ImageDialog.Author")}</dt>
                      <dd>{asset.authorName || "—"}</dd>
                      <dt>{__("ImageDialog.FileName")}</dt>
                      <dd>{asset.fileName}</dd>
                      <dt>{__("ImageDialog.FileType")}</dt>
                      <dd>{asset.mimeType}</dd>
                      <dt>{__("ImageDialog.FileSize")}</dt>
                      <dd>{sizes}</dd>
                      <dt>{__("ImageDialog.Dimensions")}</dt>
                      <dd>
                        {asset.width} × {asset.height}
                      </dd>
                      <dt>{__("ImageDialog.AttachedTo")}</dt>
                      <dd>{asset.attachedTo ?? __("ImageDialog.Unattached")}</dd>
                    </dl>
                  </div>
                )}
              </aside>
            )}
          </div>
          {error && (
            <div class="npe-image-editor__error" role="alert">
              {error}
            </div>
          )}
          <footer class="npe-image-editor__footer">
            <Button variant="tertiary" disabled={busy || !dirty} onClick={() => change(initial)}>
              {__("ImageDialog.Reset")}
            </Button>
            <Button
              icon="undo"
              label={__("ImageDialog.Undo")}
              disabled={busy || !history.prev.length}
              onClick={undo}
            />
            <Button
              icon="redo"
              label={__("ImageDialog.Redo")}
              disabled={busy || !history.next.length}
              onClick={redo}
            />
            <span class="npe-image-editor__spacer" />
            <Button variant="tertiary" disabled={busy} onClick={requestClose}>
              {__("ImageDialog.Cancel")}
            </Button>
            <Button
              variant="primary"
              busy={busy}
              disabled={busy || !dirty}
              onClick={() => {
                void save();
              }}
            >
              {busy ? __("ImageDialog.Saving") : __("ImageDialog.Save")}
            </Button>
          </footer>
        </div>
        {(confirm || help) && (
          <div class="npe-image-editor__overlay-backdrop">
            <section
              class="npe-image-editor__overlay"
              role={confirm ? "alertdialog" : "dialog"}
              aria-modal="true"
              aria-labelledby="npe-image-editor-overlay-title"
              tabIndex={-1}
            >
              <h2 id="npe-image-editor-overlay-title">
                {confirm ? __("ImageDialog.DiscardTitle") : __("ImageDialog.KeyboardShortcuts")}
              </h2>
              {confirm ? (
                <>
                  <p>{__("ImageDialog.DiscardDescription")}</p>
                  <div class="npe-image-editor__overlay-actions">
                    <Button variant="secondary" onClick={dismissOverlay}>
                      {__("ImageDialog.KeepEditing")}
                    </Button>
                    <Button variant="primary" destructive onClick={onClose}>
                      {__("ImageDialog.Discard")}
                    </Button>
                  </div>
                </>
              ) : (
                <>
                  <p>{__("ImageDialog.KeyboardMove")}</p>
                  <p>{__("ImageDialog.KeyboardResize")}</p>
                  <p>{__("ImageDialog.KeyboardHistory")}</p>
                  <Button variant="primary" onClick={dismissOverlay}>
                    {__("ImageDialog.Close")}
                  </Button>
                </>
              )}
            </section>
          </div>
        )}
      </div>
    </div>,
    document.body,
  );
}
