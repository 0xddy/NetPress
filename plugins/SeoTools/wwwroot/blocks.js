import { createElement as h, useState } from "react";
import { createLocalizer, defineBlockEditor, mediaPicker, NumberControl } from "@netpress/editor-sdk";
import { seoUrl } from "./editor/analysis.js";

const { __: t } = createLocalizer("netpress.seo-tools");
const preventEditor = (event) => event.stopPropagation();

function textField(id, label, value, write, { multiline = false, limit = 200, inputMode, invalid, describedBy } = {}) {
  return h("div", { class: "np-field" },
    h("label", { class: "np-label", htmlFor: id }, label),
    h(multiline ? "textarea" : "input", {
      id, class: multiline ? "np-textarea" : "np-input", value: value ?? "", rows: multiline ? 3 : undefined,
      maxLength: limit, inputMode, "aria-invalid": invalid || undefined, "aria-describedby": describedBy,
      onKeyDown: preventEditor, onInput: (event) => write(event.currentTarget.value),
    }));
}

function StepImage({ id, item, update, contentId }) {
  const [pickerError, setPickerError] = useState(false);
  const pick = mediaPicker();
  const image = typeof item?.image === "string" ? item.image : "";
  const origin = globalThis.location.origin;
  const address = image.length <= 2048 ? seoUrl(image, origin) : null;
  const invalid = Boolean(image.trim() && !address);
  const errorId = `${id}-url-error`;

  async function chooseImage() {
    setPickerError(false);
    try {
      const [selected] = (await pick({ mime: "image/", attachedTo: contentId ?? undefined })) ?? [];
      if (!selected) return;
      if (!selected.url || selected.url.length > 2048 || !seoUrl(selected.url, origin)
        || (selected.mimeType && !selected.mimeType.startsWith("image/"))) {
        setPickerError(true);
        return;
      }
      update({ image: selected.url, imageAlt: selected.alt?.slice(0, 400) ?? "" });
    } catch {
      setPickerError(true);
    }
  }

  return h("div", { class: "np-seo-step-image" },
    textField(`${id}-url`, t("Step image URL"), image, (value) => update({ image: value }),
      { limit: 2048, inputMode: "url", invalid, describedBy: invalid ? errorId : undefined }),
    invalid && h("p", { class: "np-help", id: errorId }, t("Enter an HTTP, HTTPS or site-relative image URL.")),
    (pick || image) && h("div", { class: "np-seo-step-image-actions" },
      pick && h("button", { type: "button", class: "np-btn np-btn--secondary", onClick: chooseImage }, t("Choose step image")),
      image && h("button", { type: "button", class: "np-btn np-btn--secondary", onClick: () => { setPickerError(false); update({ image: "", imageAlt: "" }); } }, t("Remove step image"))),
    pickerError && h("p", { class: "np-help", role: "status" }, t("Could not select a step image.")),
    address && textField(`${id}-alt`, t("Step image alternative text"), item?.imageAlt, (value) => update({ imageAlt: value }), { limit: 400 }),
    address && h("img", {
      class: "np-seo-howto-image", src: image.trim().startsWith("/") ? image.trim() : address.href,
      alt: item?.imageAlt || item?.title || "", key: address.href, decoding: "async", loading: "lazy", referrerPolicy: "no-referrer",
      onError: (event) => { event.currentTarget.hidden = true; },
    }));
}

function edit({ attrs, definition, setAttrs, preview, id, context }) {
  if (definition.name === "seo-tools/breadcrumbs")
    return h("div", { class: "np-seo-block-edit" }, h("strong", {}, t("Breadcrumbs")), h("p", {}, t("The published page shows its location in the site hierarchy.")), preview());

  const faq = definition.name === "seo-tools/faq";
  const items = Array.isArray(attrs.items) ? attrs.items : [];
  const update = (index, change) => setAttrs({ items: items.map((row, position) => position === index ? { ...row, ...change } : row) });
  const fieldId = (name) => `seo-${id}-${name}`;
  const entries = items.map((item, index) => h(faq ? "div" : "li", { class: "np-seo-block-entry", key: index },
    textField(fieldId(`title-${index}`), faq ? t("Question") : t("Step title"), item?.title, (title) => update(index, { title })),
    textField(fieldId(`text-${index}`), faq ? t("Answer") : t("Step instructions"), item?.text, (text) => update(index, { text }),
      { multiline: true, limit: 4000 }),
    !faq && h(StepImage, { id: fieldId(`image-${index}`), item, update: (change) => update(index, change), contentId: context.contentId }),
    h("button", { type: "button", class: "np-btn np-btn--secondary", onClick: () => setAttrs({ items: items.filter((_, position) => position !== index) }) }, faq ? t("Remove question") : t("Remove step"))));
  const add = h("button", { type: "button", class: "np-btn np-btn--secondary", disabled: items.length >= 50,
    onClick: () => setAttrs({ items: [...items, { title: "", text: "" }] }) }, faq ? t("Add question") : t("Add step"));
  if (faq) return h("div", { class: "np-seo-block-edit" }, h("strong", {}, t("FAQ")), entries, add);

  const { min = 1, max = 525600 } = definition.attributes.estimatedMinutes ?? {};
  return h("div", { class: "np-seo-block-edit" },
    h("strong", {}, t("How-to")),
    textField(fieldId("heading"), t("Guide title"), attrs.heading, (heading) => setAttrs({ heading })),
    textField(fieldId("description"), t("Guide description"), attrs.description, (description) => setAttrs({ description }), { multiline: true, limit: 4000 }),
    h("div", { onKeyDown: preventEditor }, h(NumberControl, {
      id: fieldId("duration"), label: t("Estimated time (minutes)"), min, max, step: 1, isDragEnabled: false,
      value: Number.isInteger(attrs.estimatedMinutes) ? attrs.estimatedMinutes : null,
      onChange: (estimatedMinutes) => {
        if (estimatedMinutes === null || Number.isInteger(estimatedMinutes)) setAttrs({ estimatedMinutes });
      },
    })),
    entries.length > 0 && h("ol", { class: "np-seo-step-list" }, entries), add);
}

export default defineBlockEditor({ edit, autoInspector: false });
