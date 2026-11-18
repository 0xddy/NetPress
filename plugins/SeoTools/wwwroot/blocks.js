import { createElement as h } from "react";
import { createLocalizer, defineBlockEditor } from "@netpress/editor-sdk";

const { __: t } = createLocalizer("netpress.seo-tools");
const preventEditor = (event) => event.stopPropagation();

function edit({ attrs, definition, setAttrs, preview, id }) {
  if (definition.name === "seo-tools/breadcrumbs")
    return h("div", { class: "np-seo-block-edit" }, h("strong", {}, t("Breadcrumbs")), h("p", {}, t("The published page shows its location in the site hierarchy.")), preview());

  const faq = definition.name === "seo-tools/faq";
  const items = Array.isArray(attrs.items) ? attrs.items : [];
  const update = (index, change) => setAttrs({ items: items.map((row, position) => position === index ? { ...row, ...change } : row) });
  const textField = (name, label, value, write, multiline = false) => h("div", { class: "np-field" },
    h("label", { class: "np-label", htmlFor: `seo-${id}-${name}` }, label),
    h(multiline ? "textarea" : "input", {
      id: `seo-${id}-${name}`, class: multiline ? "np-textarea" : "np-input", value: value ?? "", rows: multiline ? 3 : undefined,
      maxLength: multiline ? 4000 : 200, onKeyDown: preventEditor, onInput: (event) => write(event.currentTarget.value),
    }));
  return h("div", { class: "np-seo-block-edit" },
    h("strong", {}, faq ? t("FAQ") : t("How-to")),
    !faq && textField("heading", t("Guide title"), attrs.heading, (heading) => setAttrs({ heading })),
    items.map((item, index) => h("div", { class: "np-seo-block-entry", key: index },
      textField(`title-${index}`, faq ? t("Question") : t("Step title"), item?.title, (title) => update(index, { title })),
      textField(`text-${index}`, faq ? t("Answer") : t("Step instructions"), item?.text, (text) => update(index, { text }), true),
      h("button", { type: "button", class: "np-btn np-btn--secondary", onClick: () => setAttrs({ items: items.filter((_, position) => position !== index) }) }, faq ? t("Remove question") : t("Remove step")))),
    h("button", { type: "button", class: "np-btn np-btn--secondary", disabled: items.length >= 50,
      onClick: () => setAttrs({ items: [...items, { title: "", text: "" }] }) }, faq ? t("Add question") : t("Add step")));
}

export default defineBlockEditor({ edit, autoInspector: false });
