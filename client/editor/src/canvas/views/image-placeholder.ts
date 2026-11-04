import { __, WpIcon } from "@netpress/editor-sdk";
import { h, render } from "preact";
import { button, el } from "./chrome";

export function imageEmptyCard(actions: {
  pick?: (() => void) | undefined;
  upload?: (() => void) | undefined;
  url?: ((value: string) => boolean) | undefined;
  height?: unknown;
}): HTMLElement {
  const card = el("div", "npe-ph npe-image-empty-card");
  if (typeof actions.height === "number" && actions.height > 0)
    card.style.height = `${actions.height}px`;
  const illustration = imagePlaceholder(100, 100);
  illustration.classList.add("npe-image-empty-card__illustration");
  illustration.setAttribute("width", "100%");
  illustration.setAttribute("height", "100%");
  illustration.setAttribute("aria-hidden", "true");
  illustration.removeAttribute("role");
  illustration.removeAttribute("aria-label");
  card.append(illustration);
  const head = el("div", "npe-ph__head"),
    icon = el("span", "npe-ph__icon");
  render(h(WpIcon, { name: "image", size: 24 }), icon);
  head.append(icon, el("div", "npe-ph__title", __("Image.Image")));
  card.append(head, el("p", "npe-ph__hint", __("ImagePlaceholder.Instructions")));
  const row = el("div", "npe-ph__actions");
  if (actions.upload)
    row.append(
      button({ label: __("ImageReplace.Upload"), primary: true, onClick: actions.upload }),
    );
  if (actions.pick)
    row.append(button({ label: __("ImagePlaceholder.MediaLibrary"), onClick: actions.pick }));
  if (actions.url) {
    const form = document.createElement("form");
    form.hidden = true;
    form.className = "npe-image-empty-card__url";
    const input = document.createElement("input");
    input.type = "text";
    input.setAttribute("role", "combobox");
    input.setAttribute("aria-expanded", "false");
    input.setAttribute("aria-label", __("ImageReplace.PasteOrTypeURL"));
    input.placeholder = __("ImageReplace.PasteOrTypeURL");
    const error = el("p", "npe-image-empty-card__error", __("ImageReplace.InvalidURL"));
    error.hidden = true;
    error.setAttribute("role", "alert");
    const apply = () => {
      if (!actions.url!(input.value)) {
        input.setAttribute("aria-invalid", "true");
        error.hidden = false;
      }
    };
    input.oninput = () => {
      input.removeAttribute("aria-invalid");
      error.hidden = true;
    };
    const submit = button({ label: __("ImageReplace.Submit"), onClick: apply });
    form.append(input, submit, error);
    form.onsubmit = (event) => {
      event.preventDefault();
      apply();
    };
    row.append(
      button({
        label: __("ImagePlaceholder.InsertURL"),
        onClick: () => {
          form.hidden = !form.hidden;
          if (!form.hidden) input.focus();
        },
      }),
    );
    card.append(row, form);
  } else card.append(row);
  return card;
}

/** WP 小尺寸图片空态的静态斜线，不承载上传或文档内容。 */
export function imagePlaceholder(width: unknown, height: unknown): SVGSVGElement {
  const ns = "http://www.w3.org/2000/svg";
  const svg = document.createElementNS(ns, "svg");
  svg.classList.add("npe-image-empty-placeholder");
  svg.setAttribute("viewBox", "0 0 100 100");
  svg.setAttribute("preserveAspectRatio", "none");
  svg.setAttribute("role", "img");
  svg.setAttribute("aria-label", __("Image.Image"));
  svg.setAttribute("width", String(typeof width === "number" && width > 0 ? width : 100));
  svg.setAttribute("height", String(typeof height === "number" && height > 0 ? height : 100));
  const rect = document.createElementNS(ns, "rect");
  rect.setAttribute("width", "100");
  rect.setAttribute("height", "100");
  rect.setAttribute("fill", "#e2e2e2");
  const line = document.createElementNS(ns, "path");
  line.setAttribute("d", "M0 0L100 100");
  line.setAttribute("stroke", "#b5b5b5");
  line.setAttribute("stroke-width", "0.5");
  svg.append(rect, line);
  return svg;
}
