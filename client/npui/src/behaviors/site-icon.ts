import { __ } from "@netpress/i18n";

import { apiJson } from "../api";
import type { MediaChoice } from "./media-picker";
import { toast } from "./toast";

const iconSize = 512;
type Icon = Pick<MediaChoice, "id" | "url" | "title">;

/** 非正方形或过大的原图经媒体复制端点生成独立附件。 */
export function chooseSiteIcon(field: HTMLElement, image: MediaChoice): Promise<Icon | null> {
  const { width, height } = image;
  if (!width || !height) {
    toast({ text: __("SiteIcon.ChooseSquareImage"), tone: "error" });
    return Promise.resolve(null);
  }
  if (width === height && width <= iconSize) return Promise.resolve(image);

  const dialog = field.querySelector<HTMLDialogElement>("[data-np-site-icon-crop]")!;
  const stage = dialog.querySelector<HTMLElement>("[data-np-site-icon-stage]")!;
  const frame = stage.querySelector<HTMLElement>("[data-np-site-icon-frame]")!;
  const preview = stage.querySelector("img")!;
  const x = dialog.querySelector<HTMLInputElement>("[data-np-site-icon-x] input")!;
  const y = dialog.querySelector<HTMLInputElement>("[data-np-site-icon-y] input")!;
  const size = dialog.querySelector<HTMLInputElement>("[data-np-site-icon-size] input")!;
  const error = dialog.querySelector<HTMLElement>("[data-np-site-icon-error]")!;
  const apply = dialog.querySelector<HTMLButtonElement>("[data-np-site-icon-apply]")!;
  const cancel = dialog.querySelector<HTMLButtonElement>("[data-np-dialog-close]")!;
  const largest = Math.min(width, height);
  size.min = String(Math.min(iconSize, largest));
  size.max = String(largest);
  size.value = size.max;
  size.parentElement!.hidden = size.min === size.max;
  x.value = y.value = "50";
  stage.style.setProperty("--np-site-icon-ratio", String(width / height));
  preview.src = image.url;
  error.hidden = true;

  const cropBox = () => {
    const side = size.valueAsNumber;
    return {
      x: Math.round((width - side) * x.valueAsNumber / 100),
      y: Math.round((height - side) * y.valueAsNumber / 100),
      width: side,
      height: side,
    };
  };
  const paint = () => {
    const crop = cropBox();
    x.parentElement!.hidden = crop.width === width;
    y.parentElement!.hidden = crop.height === height;
    frame.style.left = (crop.x / width * 100) + "%";
    frame.style.top = (crop.y / height * 100) + "%";
    frame.style.width = (crop.width / width * 100) + "%";
    frame.style.height = (crop.height / height * 100) + "%";
  };
  paint();

  return new Promise((resolve) => {
    const events = new AbortController();
    const options = { signal: events.signal };
    let saved: Icon | null = null;
    dialog.addEventListener("close", () => {
      events.abort();
      preview.removeAttribute("src");
      resolve(saved);
    }, { once: true });
    dialog.addEventListener("cancel", (event) => {
      if (apply.disabled) event.preventDefault();
    }, options);
    dialog.addEventListener("keydown", (event) => {
      if (event.key === "Enter" && event.target instanceof HTMLInputElement) event.preventDefault();
    }, options);
    dialog.addEventListener("input", paint, options);
    let drag: { id: number; left: number; top: number; x: number; y: number } | null = null;
    stage.addEventListener("pointerdown", (event) => {
      if (event.button !== 0 || apply.disabled) return;
      drag = { id: event.pointerId, left: x.valueAsNumber, top: y.valueAsNumber, x: event.clientX, y: event.clientY };
      stage.setPointerCapture(event.pointerId);
    }, options);
    stage.addEventListener("pointermove", (event) => {
      if (drag?.id !== event.pointerId || apply.disabled) return;
      const area = stage.getBoundingClientRect();
      const side = size.valueAsNumber;
      const set = (input: HTMLInputElement, start: number, offset: number, range: number) => {
        if (range > 0) input.valueAsNumber = Math.round(Math.max(0, Math.min(100, start + offset / range * 100)));
      };
      set(x, drag.left, event.clientX - drag.x, area.width * (1 - side / width));
      set(y, drag.top, event.clientY - drag.y, area.height * (1 - side / height));
      paint();
    }, options);
    stage.addEventListener("lostpointercapture", () => { drag = null; }, options);
    apply.addEventListener("click", () => {
      void (async () => {
        const crop = cropBox();
        apply.disabled = cancel.disabled = true;
        error.hidden = true;
        try {
          const operations = [
            ...(crop.width === width && crop.height === height ? [] : [{ crop }]),
            ...(crop.width > iconSize ? [{ scale: { width: iconSize, height: iconSize } }] : []),
          ];
          saved = await apiJson<Icon>(`/api/v1/media/${image.id}/edit-copy`, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ sourceUrl: image.url, operations }),
          });
          dialog.close();
        } catch (reason) {
          error.textContent = reason instanceof Error ? reason.message : __("SiteIcon.ChooseSquareImage");
          error.hidden = false;
        } finally {
          apply.disabled = cancel.disabled = false;
        }
      })();
    }, options);
    dialog.showModal();
  });
}
