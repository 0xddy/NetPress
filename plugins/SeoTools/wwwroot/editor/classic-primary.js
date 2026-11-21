import { field, select, t } from "../admin/shared.js";

/** 使用经典编辑器已有的整数字段提交，分类勾选始终以原生列表为准。 */
export default function mount(el, ctx) {
  const form = el.closest("form[data-np-editor]");
  const fields = ctx.data?.primaryFields;
  if (!form || !fields) return;

  const disposers = [];
  for (const box of form.querySelectorAll("[data-np-tax]")) {
    const taxonomy = box.dataset.npTax;
    if (!Object.hasOwn(fields, taxonomy)) continue;
    const name = `field.${fields[taxonomy]}`;
    const input = form.elements.namedItem(name);
    const list = box.querySelector("[data-np-tax-list]");
    if (!(input instanceof HTMLInputElement) || input.name !== name || input.type !== "number" || !list) continue;
    const original = input.closest(".np-field");
    if (!original) continue;

    disposers.push(mountChoice(form, box, list, taxonomy, input, original));
  }
  return () => disposers.forEach((dispose) => dispose());
}

function mountChoice(form, box, list, taxonomy, input, original) {
  const view = box.ownerDocument.defaultView;
  const listeners = new view.AbortController();
  const options = { signal: listeners.signal };
  const caption = box.closest("[data-np-postbox]")?.querySelector(".np-postbox__title")?.textContent.trim() || taxonomy;
  const label = taxonomy === "category" ? t("Primary category") : t("Primary term in {0}", caption);
  const empty = new view.Option(t("No primary term"), "");
  const choice = select(undefined, "", []);
  const row = field(label, choice);
  const wasHidden = original.hidden;
  const termName = `terms.${taxonomy}`;
  let assigned = new Map();
  let timer;

  function isReadOnly() {
    return box.dataset.npTaxAssign === "false" || input.matches(":disabled") || input.readOnly;
  }

  function write(value) {
    if (isReadOnly() || input.value === value) return;
    input.value = value;
    input.dispatchEvent(new view.Event("input", { bubbles: true }));
    input.dispatchEvent(new view.Event("change", { bubbles: true }));
  }

  function refresh() {
    view.clearTimeout(timer);
    timer = undefined;
    const next = new Map();
    for (const term of list.querySelectorAll('input[type="checkbox"]:checked')) {
      if (term.name === termName) next.set(term.value, term.labels[0]?.textContent.trim() || term.value);
    }
    choice.disabled = isReadOnly();
    if (assigned.has(input.value) && !next.has(input.value)) write(next.keys().next().value ?? "");
    assigned = next;
    row.hidden = assigned.size < 2;
    choice.replaceChildren(empty, ...Array.from(assigned, ([value, name]) => new view.Option(name, value)));
    choice.value = assigned.has(input.value) ? input.value : "";
  }

  function schedule() {
    if (timer === undefined) timer = view.setTimeout(refresh, 0);
  }

  choice.addEventListener("change", () => {
    if (!row.hidden && (!choice.value || assigned.has(choice.value))) write(choice.value);
  }, options);
  box.addEventListener("change", (event) => {
    // 「最多使用」由 document 上的原生 change 处理器同步进全量列表。
    if (event.target instanceof HTMLInputElement && event.target.type === "checkbox") schedule();
  }, options);
  list.addEventListener("input", (event) => {
    if (event.target === list) schedule();
  }, options);
  form.addEventListener("submit", () => {
    if (timer !== undefined) refresh();
  }, options);

  refresh();
  box.append(row);
  original.hidden = true;
  return () => {
    listeners.abort();
    view.clearTimeout(timer);
    row.remove();
    original.hidden = wasHidden;
  };
}
