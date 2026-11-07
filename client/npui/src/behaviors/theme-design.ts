// 主题设计工作区：在单一表单上维护草稿，通过沙箱 iframe 请求真实站点预览。

const FORM = "form[data-np-theme-design]";
const TAB = 'button[role="tab"]';
const COLOR = 'input[type="color"][data-np-theme-color]';
const COLOR_VALUE = "input[data-np-theme-color-value]";
const METADATA = new Set(["_handler", "__RequestVerificationToken", "theme", "designTab", "target"]);
const PREVIEW_DELAY = 250;

type Target = "home" | "post" | "page";
type Device = "desktop" | "tablet" | "mobile";
type Field = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;
type Snapshot = (string | boolean | boolean[])[];

const workspaces = new WeakMap<HTMLFormElement, Workspace>();
let installed = false;

/** 装上主题设计工作区行为；同一表单只初始化一次。 */
export function init(): void {
  if (!installed) {
    installed = true;
    // leave.ts 在 document 标脏；此处用快照校正回到初始值的编辑。
    window.addEventListener("input", (event) => {
      if (isField(event.target) && event.target.form) {
        workspaces.get(event.target.form)?.edit(event.target, false);
      }
    });
  }

  for (const form of document.querySelectorAll<HTMLFormElement>(FORM)) {
    if (!workspaces.has(form)) {
      const workspace = new Workspace(form);
      workspaces.set(form, workspace);
      workspace.start();
    }
  }
}

class Workspace {
  private readonly frame: HTMLIFrameElement | null;
  private readonly fields: Field[];
  private readonly history: Snapshot[];
  private step = 0;
  private target: Target = "home";
  private timer: number | undefined;
  private approving = false;
  private submitter: HTMLElement | null = null;

  constructor(private readonly form: HTMLFormElement) {
    this.frame = form.querySelector("iframe[data-np-theme-frame]");
    this.fields = Array.from(form.elements).filter(isDesignField);
    this.history = [this.snapshot()];
  }

  start(): void {
    this.frame?.addEventListener("load", () => this.frameLoaded());
    this.form.addEventListener("change", (event) => {
      if (isField(event.target)) this.edit(event.target, true);
    });
    this.form.addEventListener("click", (event) => this.click(event));
    this.form.addEventListener("keydown", (event) => this.tabKey(event));
    this.form.addEventListener("submit", (event) => this.submit(event));

    const selected = this.form.querySelector<HTMLButtonElement>(`${TAB}[aria-selected="true"]`);
    if (selected) this.selectTab(selected);

    const target = this.form.querySelector<HTMLElement>('[data-np-theme-target][aria-pressed="true"]');
    const device = this.form.querySelector<HTMLElement>('[data-np-theme-device][aria-pressed="true"]');
    this.setTarget(asTarget(target?.dataset["npThemeTarget"]) ?? "home");
    this.setDevice(asDevice(device?.dataset["npThemeDevice"]) ?? "desktop");
    this.updateHistoryButtons();
    this.preview();
  }

  edit(field: Field, commit: boolean): void {
    if (field instanceof HTMLInputElement && field.matches(COLOR)) {
      const value = field.parentElement?.querySelector<HTMLInputElement>(COLOR_VALUE);
      if (value) value.value = field.value;
    } else if (!this.fields.includes(field)) return;

    const hint = asTarget(field.closest<HTMLElement>("[data-np-theme-target-hint]")?.dataset["npThemeTargetHint"]);
    if (hint) this.setTarget(hint);

    if (commit) this.record();
    else this.updateHistoryButtons();
    this.preview(true);
  }

  private click(event: MouseEvent): void {
    const button = event.target instanceof Element ? event.target.closest("button") : null;
    if (!button || button.disabled) return;

    const target = asTarget(button.dataset["npThemeTarget"]);
    const device = asDevice(button.dataset["npThemeDevice"]);
    if (target) {
      event.preventDefault();
      if (target !== this.target) {
        this.setTarget(target);
        this.preview();
      }
    } else if (device) {
      event.preventDefault();
      this.setDevice(device);
    } else if (button.matches(TAB)) {
      event.preventDefault();
      this.selectTab(button);
    } else if (button.hasAttribute("data-np-theme-undo")) {
      event.preventDefault();
      this.record();
      this.restore(this.step - 1);
    } else if (button.hasAttribute("data-np-theme-redo")) {
      event.preventDefault();
      this.restore(this.step + 1);
    } else if (button.hasAttribute("data-np-theme-discard")) {
      event.preventDefault();
      this.restore(0);
      this.history.splice(1);
      this.updateHistoryButtons();
    } else if (button.hasAttribute("data-np-theme-token-reset")) {
      event.preventDefault();
      this.resetToken(button);
    } else if (button.hasAttribute("data-np-theme-review-cancel")) {
      event.preventDefault();
      this.form.querySelector<HTMLDialogElement>("dialog[data-np-theme-review]")?.close();
    } else if (button.hasAttribute("data-np-theme-review-save")) {
      event.preventDefault();
      this.confirmSave();
    }
  }

  private tabKey(event: KeyboardEvent): void {
    const button = event.target;
    if (!(button instanceof HTMLButtonElement) || !button.matches(TAB)) return;

    const tabs = this.tabs(button).filter((tab) => !tab.disabled);
    const index = tabs.indexOf(button);
    const offset = event.key === "ArrowLeft" ? -1 : event.key === "ArrowRight" ? 1 : 0;
    if (index < 0 || (!offset && event.key !== "Home" && event.key !== "End")) return;

    const next = event.key === "Home" ? 0 : event.key === "End" ? tabs.length - 1 : (index + offset + tabs.length) % tabs.length;
    const tab = tabs[next];
    if (tab) {
      event.preventDefault();
      this.selectTab(tab);
      tab.focus();
    }
  }

  private tabs(button: HTMLButtonElement): HTMLButtonElement[] {
    const group = button.closest('[role="tablist"]');
    return group ? [...group.querySelectorAll<HTMLButtonElement>(TAB)] : [];
  }

  private selectTab(button: HTMLButtonElement): void {
    for (const tab of this.tabs(button)) {
      const current = tab === button;
      tab.setAttribute("aria-selected", String(current));
      tab.tabIndex = current ? 0 : -1;
      const panel = document.getElementById(tab.getAttribute("aria-controls") ?? "");
      if (panel && this.form.contains(panel)) {
        panel.hidden = !current;
        panel.tabIndex = current ? 0 : -1;
      }
    }

    const separator = button.id.lastIndexOf("-tab-");
    const field = this.form.querySelector<HTMLInputElement>('input[name="designTab"]');
    if (field && separator >= 0) field.value = button.id.slice(separator + 5);
  }

  private setTarget(target: Target): void {
    this.target = target;
    for (const button of this.form.querySelectorAll<HTMLElement>("[data-np-theme-target]")) {
      button.setAttribute("aria-pressed", String(button.dataset["npThemeTarget"] === target));
    }
  }

  private setDevice(device: Device): void {
    const stage = this.form.querySelector<HTMLElement>("[data-np-theme-stage]");
    if (stage) stage.dataset["device"] = device;
    for (const button of this.form.querySelectorAll<HTMLElement>("[data-np-theme-device]")) {
      button.setAttribute("aria-pressed", String(button.dataset["npThemeDevice"] === device));
    }
  }

  private preview(debounce = false): void {
    window.clearTimeout(this.timer);
    if (debounce) {
      this.timer = window.setTimeout(() => this.postPreview(), PREVIEW_DELAY);
    } else {
      this.postPreview();
    }
  }

  private postPreview(): void {
    if (!this.form.isConnected || !this.frame?.name) return;
    const path = this.form.dataset["npThemeDesign"];
    if (!path) return;
    const endpoint = new URL(path, location.href);
    if (endpoint.origin !== location.origin) return;

    const data = new FormData(this.form);
    data.delete("_handler");
    data.set("target", this.target);

    const transport = document.createElement("form");
    transport.method = "post";
    transport.target = this.frame.name;
    transport.action = endpoint.href;
    transport.hidden = true;
    for (const [name, value] of data) {
      if (typeof value !== "string") continue;
      const input = document.createElement("input");
      input.type = "hidden";
      input.name = name;
      input.value = value;
      transport.append(input);
    }

    this.previewStatus("loading");
    document.body.append(transport);
    try {
      HTMLFormElement.prototype.submit.call(transport);
    } finally {
      transport.remove();
    }
  }

  private frameLoaded(): void {
    const preview = this.frame?.contentDocument;
    if (preview?.URL === "about:blank") return;
    if (!preview?.head?.querySelector("#np-styles")) {
      this.previewStatus("error");
      return;
    }

    preview.addEventListener("click", blockPreviewLink, true);
    preview.addEventListener("auxclick", blockPreviewLink, true);
    preview.addEventListener("contextmenu", blockPreviewLink, true);
    this.refreshColors(preview);
    this.previewStatus();
  }

  private refreshColors(preview: Document): void {
    const styles = preview.defaultView?.getComputedStyle(preview.body);
    if (!styles) return;
    for (const color of this.form.querySelectorAll<HTMLInputElement>(COLOR)) {
      const variable = color.dataset["npThemeColor"];
      const override = color.parentElement?.querySelector<HTMLInputElement>(COLOR_VALUE);
      if (!variable || !override || override.value) continue;
      const effective = styles.getPropertyValue(variable).trim();
      if (/^#[\da-f]{6}$/i.test(effective)) {
        color.value = effective;
        color.dataset["default"] = effective;
      }
    }
  }

  private previewStatus(state?: "loading" | "error"): void {
    const status = this.form.querySelector<HTMLElement>("[data-np-theme-status]");
    if (status) status.textContent = (state && status.dataset[state]) || "";
  }

  private snapshot(): Snapshot {
    return this.fields.map((field) => {
      if (field instanceof HTMLInputElement && isCheckable(field)) return field.checked;
      if (field instanceof HTMLSelectElement && field.multiple) return [...field.options].map((option) => option.selected);
      return field.value;
    });
  }

  private record(): void {
    const snapshot = this.snapshot();
    if (!same(snapshot, this.history[this.step])) {
      this.history.splice(++this.step);
      this.history.push(snapshot);
    }
    this.updateHistoryButtons(snapshot);
  }

  private restore(step: number): void {
    const snapshot = this.history[step];
    if (!snapshot) return;
    this.step = step;
    this.fields.forEach((field, index) => {
      const value = snapshot[index];
      if (typeof value === "string") field.value = value;
      else if (typeof value === "boolean" && field instanceof HTMLInputElement) field.checked = value;
      else if (Array.isArray(value) && field instanceof HTMLSelectElement) {
        [...field.options].forEach((option, position) => { option.selected = value[position] ?? false; });
      }
    });
    for (const color of this.form.querySelectorAll<HTMLInputElement>(COLOR)) {
      const value = color.parentElement?.querySelector<HTMLInputElement>(COLOR_VALUE)?.value;
      color.value = value || color.dataset["default"] || color.defaultValue;
    }
    this.updateHistoryButtons(snapshot);
    this.preview();
  }

  private resetToken(button: HTMLButtonElement): void {
    const group = button.parentElement;
    const color = group?.querySelector<HTMLInputElement>(COLOR);
    const field = group?.querySelector<HTMLInputElement | HTMLTextAreaElement>(`${COLOR_VALUE}, input[name]:not([type="color"]), textarea[name]`);
    if (!field) return;

    field.value = "";
    if (color) color.value = color.dataset["default"] ?? color.defaultValue;
    this.record();
    this.preview();
  }

  private updateHistoryButtons(snapshot = this.snapshot()): void {
    const dirty = !same(snapshot, this.history[0]);
    this.form.toggleAttribute("data-np-dirty", dirty);
    for (const indicator of this.form.querySelectorAll<HTMLElement>("[data-np-theme-dirty]")) {
      if (indicator instanceof HTMLInputElement) indicator.value = String(dirty);
      else indicator.hidden = !dirty;
    }

    const pending = !same(snapshot, this.history[this.step]);
    this.disable("undo", this.step === 0 && !pending);
    this.disable("redo", this.step === this.history.length - 1 || pending);
    this.disable("discard", !dirty && this.history.length === 1);
  }

  private disable(action: "undo" | "redo" | "discard", disabled: boolean): void {
    for (const button of this.form.querySelectorAll<HTMLButtonElement>(`button[data-np-theme-${action}]`)) {
      button.disabled = disabled;
    }
  }

  private submit(event: SubmitEvent): void {
    if (this.approving || same(this.snapshot(), this.history[0])) return;
    const review = this.form.querySelector<HTMLDialogElement>("dialog[data-np-theme-review]");
    if (!review) return;

    event.preventDefault();
    event.stopPropagation();
    if (!review.open) {
      this.submitter = event.submitter;
      review.showModal();
    }
  }

  private confirmSave(): void {
    const review = this.form.querySelector<HTMLDialogElement>("dialog[data-np-theme-review]");
    if (!review?.open || this.approving) return;

    review.close();
    const submitter = this.submitter;
    this.submitter = null;
    this.approving = true;
    try {
      this.form.requestSubmit(submitter ?? undefined);
    } finally {
      this.approving = false;
    }
  }
}

function isField(value: unknown): value is Field {
  return value instanceof HTMLInputElement || value instanceof HTMLSelectElement || value instanceof HTMLTextAreaElement;
}

function isDesignField(control: Element): control is Field {
  if (!isField(control) || control.hasAttribute("data-np-theme-dirty")) return false;
  if (control.matches(COLOR)) return false;
  return control.name.length > 0 && !METADATA.has(control.name) &&
    !control.matches('input:is([type="button"], [type="submit"], [type="reset"], [type="image"], [type="file"])');
}

function isCheckable(input: HTMLInputElement): boolean {
  return input.type === "checkbox" || input.type === "radio";
}

function same(first: Snapshot, second: Snapshot | undefined): boolean {
  return JSON.stringify(first) === JSON.stringify(second);
}

function asTarget(value: string | undefined): Target | undefined {
  return value === "home" || value === "post" || value === "page" ? value : undefined;
}

function asDevice(value: string | undefined): Device | undefined {
  return value === "desktop" || value === "tablet" || value === "mobile" ? value : undefined;
}

function blockPreviewLink(event: Event): void {
  // iframe 的元素属于另一份文档，不能用父窗口的 instanceof Element。
  const target = event.target as Element | null;
  if (target?.closest?.("a[href], area[href], a[xlink\\:href]")) event.preventDefault();
}
