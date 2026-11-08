import { __, sprintf } from "@netpress/editor-sdk";
import type { MountContext } from "../context";
import { SiteIdentityStore, type IdentityField } from "../site-identity";

/** 设计页沿用区块编辑器的站点标识草稿与分项保存。 */
export function mountSiteIdentity(root: HTMLElement, context: MountContext): () => void {
  const controller = new AbortController();
  const { signal } = controller;
  const store = new SiteIdentityStore(context);
  const fields = root.querySelector<HTMLFieldSetElement>("[data-identity-fields]")!;
  const inputs = [...root.querySelectorAll<HTMLInputElement>("[data-identity-field]")];
  const form = root.querySelector<HTMLFormElement>("[data-identity-preview]")!;
  const frame = root.querySelector<HTMLIFrameElement>("[data-identity-preview-frame]")!;
  const button = root.querySelector<HTMLButtonElement>("[data-identity-review-open]")!;
  const review = root.querySelector<HTMLDialogElement>("[data-identity-review]")!;
  const save = review.querySelector<HTMLButtonElement>("button[type=submit]")!;
  const errors = root.querySelector<HTMLElement>("[data-identity-error]")!;
  const saveError = review.querySelector<HTMLElement>("[data-identity-save-error]")!;
  const choices = [...review.querySelectorAll<HTMLLabelElement>("[data-identity-change]")];
  const handle = root.querySelector<HTMLElement>("[data-identity-resize]")!;
  let timer = 0;
  let writing = false;
  let loaded = false;

  const feedback = (node: HTMLElement, text: string) => {
    node.textContent = text;
    node.hidden = text === "";
  };
  const selected = () => choices.flatMap((choice) => {
    const field = choice.dataset.identityChange as IdentityField;
    return !choice.hidden && choice.querySelector("input")?.checked ? [field] : [];
  });
  const updateSave = () => { save.disabled = writing || selected().length === 0; };

  const draw = () => {
    const pending = store.pending;
    button.disabled = pending.length === 0;
    button.textContent = pending.length === 0 ? __("SavedState.Saved")
      : pending.length === 1 ? __("SiteEditor.ReviewOne") : sprintf(__("SiteEditor.ReviewCount"), pending.length);
    for (const choice of choices) choice.hidden = !pending.includes(choice.dataset.identityChange as IdentityField);
    updateSave();
    if (!loaded) return;
    window.clearTimeout(timer);
    timer = window.setTimeout(() => {
      if (window.matchMedia("(max-width: 760px)").matches) return;
      const draft = store.get();
      for (const input of form.querySelectorAll<HTMLInputElement>("input[name]")) {
        const name = input.name as IdentityField;
        if (name in draft) input.value = String(draft[name]);
      }
      form.requestSubmit();
    }, 250);
  };

  const unsubscribe = store.subscribe(draw);
  void store.load().then(() => {
    if (signal.aborted) return;
    const draft = store.get();
    for (const input of inputs) {
      const field = input.dataset.identityField as IdentityField;
      input.value = String(draft[field]);
    }
    loaded = true;
    fields.disabled = !draft.editable;
    if (window.matchMedia("(max-width: 760px)").matches) inputs[0]?.focus();
  }, () => {
    if (!signal.aborted) feedback(errors, __("Comments.NothingWasSaved"));
  });

  root.addEventListener("input", (event) => {
    const input = event.target;
    if (!(input instanceof HTMLInputElement) || !loaded) return;
    const field = input.dataset.identityField;
    if (field === "logoId" || field === "iconId") store.edit(field, Number(input.value));
    else if (field === "name" || field === "description") store.edit(field, input.value);
  }, { signal });

  button.addEventListener("click", () => {
    feedback(saveError, "");
    for (const choice of choices) choice.querySelector("input")!.checked = !choice.hidden;
    updateSave();
    review.showModal();
  }, { signal });
  review.addEventListener("change", updateSave, { signal });
  review.addEventListener("cancel", (event) => { if (writing) event.preventDefault(); }, { signal });
  review.querySelector("[data-identity-review-close]")?.addEventListener("click", () => {
    if (!writing) review.close();
  }, { signal });
  review.addEventListener("close", () => {
    if (!button.disabled) button.focus({ preventScroll: true });
  }, { signal });
  review.addEventListener("submit", (event) => {
    event.preventDefault();
    if (writing || !selected().length) return;
    const fields = selected();
    writing = true;
    updateSave();
    feedback(saveError, "");
    void store.save(fields).then(() => {
      if (!signal.aborted) review.close();
    }, (error: unknown) => {
      if (!signal.aborted) feedback(saveError, error instanceof Error ? error.message : __("Comments.NothingWasSaved"));
    }).finally(() => {
      writing = false;
      if (!signal.aborted) updateSave();
    });
  }, { signal });

  window.addEventListener("beforeunload", (event) => {
    if (store.pending.length) event.preventDefault();
  }, { signal });

  const min = Number(handle.getAttribute("aria-valuemin"));
  const max = Number(handle.getAttribute("aria-valuemax"));
  let width = Number(handle.getAttribute("aria-valuenow"));
  const resize = (next: number) => {
    width = Math.round(Math.min(max, Math.max(min, next)));
    root.style.setProperty("--np-identity-width", `${width}px`);
    handle.setAttribute("aria-valuenow", String(width));
  };
  let drag: { id: number; start: number; width: number } | null = null;
  handle.addEventListener("pointerdown", (event) => {
    if (event.button !== 0) return;
    drag = { id: event.pointerId, start: event.clientX, width };
    handle.setPointerCapture(event.pointerId);
  }, { signal });
  handle.addEventListener("pointermove", (event) => {
    if (drag?.id === event.pointerId) resize(drag.width + event.clientX - drag.start);
  }, { signal });
  handle.addEventListener("lostpointercapture", () => { drag = null; }, { signal });
  handle.addEventListener("keydown", (event) => {
    const delta = event.shiftKey ? 40 : 10;
    const next = { ArrowLeft: width - delta, ArrowRight: width + delta, Home: min, End: max }[event.key];
    if (next === undefined) return;
    event.preventDefault();
    resize(next);
  }, { signal });

  const motion = window.matchMedia("(max-width: 760px)");
  motion.addEventListener("change", () => {
    if (!motion.matches && store.pending.length) draw();
    else if (motion.matches && frame.src !== "/") frame.setAttribute("src", "/");
  }, { signal });

  return () => {
    controller.abort();
    unsubscribe();
    window.clearTimeout(timer);
  };
}
