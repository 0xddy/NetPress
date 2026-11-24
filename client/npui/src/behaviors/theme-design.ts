// 主题设计工作区：在单一表单上维护草稿，通过沙箱 iframe 请求真实站点预览。
import { openWorkspaceReview, notifyWorkspace, registerWorkspaceChange, siteWorkspace } from "../../../site-workspace";
import { initThemeBackground } from "./theme-design-background";
import { initThemeBlocks } from "./theme-design-blocks";
import { initBlockSpecimen } from "./theme-design-block-specimen";
import { initThemeCss } from "./theme-design-css";
import { initThemeElements } from "./theme-design-elements";
import { initThemeFontSizes } from "./theme-design-font-sizes";
import { initThemeFonts } from "./theme-design-fonts";
import { initThemeLayout } from "./theme-design-layout";
import { initThemePresets, presetDraftStyles } from "./theme-design-presets";
import { refreshOverviewSample } from "./theme-design-overview";
import { initThemeShadows } from "./theme-design-shadows";
import { initThemeTypography } from "./theme-design-typography";
import { initStyleOutline } from "./site-style-outline";
import { initStyleBookKeys, syncStyleBookKeys } from "./theme-style-book-keys";

const FORM = "form[data-np-theme-design]";
const TAB = 'button.np-tabs__item[role="tab"]';
const COLOR = 'input[type="color"][data-np-theme-color]';
const COLOR_VALUE = "input[data-np-theme-color-value]";
const REVISION = "styleRevision";
const REVISION_OPTION = "button[data-np-theme-revision]";
const REVISION_CHOICE = `${REVISION_OPTION}, button[data-np-theme-revision-draft]`;
const RESET = "styleReset";
const PATCH_FIELDS = [
  "styleBlockPatch", "styleBackgroundPatch", "styleShadowPresets", "styleElementColorPatch", "stylePalettePatch",
  "styleFontPatch", "styleTypographyPatch", "styleFontSizePresets", "styleLayoutPatch", "stylePresetPatch", RESET,
] as const;
const METADATA = new Set(["_handler", "__RequestVerificationToken", "theme", "designTab", "designVersion", "styleSection", "styleDetail", "stylePreview", "target"]);
const PREVIEW_DELAY = 250;
const WORKSPACE_SAVE = "X-NetPress-Workspace-Style";

type Target = "home" | "post" | "page" | "book";
type BookView = "overview" | "color" | "fontFamily" | "blocks";
type Device = "desktop" | "tablet" | "mobile";
type Field = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;
type Snapshot = (string | boolean | boolean[])[];
type BlockScope = { type?: string; variant: string; state: string; viewport?: string; restoring?: boolean };
type Draft = {
  fields: string[];
  current: Snapshot;
  history: Snapshot[];
  step: number;
  version: string;
  styles: string;
  variation: string;
  storedStyle: boolean;
  body: URLSearchParams | undefined;
};

const workspaces = new WeakMap<HTMLFormElement, Workspace>();
const styleSessions = new Map<string, StyleSession>();
const mountedWorkspaces = new Set<Workspace>();
let installed = false;

/** 装上主题设计工作区行为；同一表单只初始化一次。 */
export function init(): void {
  for (const workspace of mountedWorkspaces) {
    if (!workspace.connected) {
      workspace.destroy();
      mountedWorkspaces.delete(workspace);
    }
  }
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
      mountedWorkspaces.add(workspace);
      workspace.start();
    }
  }
}

/** 样式分项的版本、表单内容和历史独立于增强导航更换的页面。 */
class StyleSession {
  draft: Draft | undefined;
  view: Workspace | undefined;
  conflict: HTMLFormElement | undefined;
  target: Exclude<Target, "book"> = "home";
  device: Device = "desktop";

  constructor(theme: string, private readonly endpoint: URL, label: string) {
    siteWorkspace().stylePreviews.set(theme, () => this.draft?.body);
    registerWorkspaceChange({
      key: `styles:${theme}`, label,
      title: () => label,
      dirty: () => Boolean(this.draft?.body),
      save: () => this.save(),
    });
  }

  private async save(): Promise<boolean> {
    const submitted = this.draft;
    if (!submitted?.body) return true;

    const response = await fetch(this.endpoint, {
      method: "POST", body: submitted.body, redirect: "error", headers: { [WORKSPACE_SAVE]: "1" },
    });
    const result = response.headers.get(WORKSPACE_SAVE);
    if (!result) return false;
    const page = new DOMParser().parseFromString(await response.text(), "text/html");
    const fresh = page.querySelector<HTMLFormElement>(`${FORM}[data-site-style-shell]`);
    if (!response.ok) {
      if (result === "conflict" && fresh) this.conflict = fresh;
      const errors = [...page.querySelectorAll(`${FORM} .np-errsum__list li`)].map((item) => item.textContent?.trim());
      if (errors.some(Boolean)) throw new Error(errors.join("\n"));
      return false;
    }
    if (result !== "saved" || !fresh) return false;
    // 导航时可能重建草稿对象；相同版本、相同字段值仍是这次提交。
    const current = this.draft;
    if (current && (current.version !== submitted.version || !same(current.current, submitted.current))) {
      this.conflict = fresh;
      return true;
    }
    this.clear();
    this.view?.replace(fresh);
    return true;
  }

  clear(): void {
    this.draft = undefined;
    this.conflict = undefined;
    notifyWorkspace();
  }
}

class Workspace {
  private readonly frame: HTMLIFrameElement | null;
  private readonly blockSpecimen: ReturnType<typeof initBlockSpecimen>;
  private readonly fields: Field[];
  private readonly history: Snapshot[];
  private step = 0;
  private target: Target = "home";
  private siteTarget: Exclude<Target, "book"> = "home";
  private renderedTarget: Target | undefined;
  private readonly scrollPositions = new Map<string, number>();
  private revision: HTMLButtonElement | undefined;
  private matchingRevision: HTMLButtonElement | undefined;
  private revisionPage = 0;
  private timer: number | undefined;
  private previewRequest: AbortController | undefined;
  private previewVersion = 0;
  private writtenPreviewVersion = 0;
  private writtenPreviewPalette = "";
  private blockScope: BlockScope | undefined;
  private bookView: BookView = "overview";
  private bookVariant: { element: Element; classes: string[] } | undefined;
  private approving = false;
  private submitter: HTMLElement | null = null;
  private outline: ReturnType<typeof initStyleOutline>;
  private readonly session: StyleSession | undefined;
  private identityPreview = siteWorkspace().identityPreview?.();
  private readonly fieldKeys: string[];
  private readonly listeners = new AbortController();

  constructor(private readonly form: HTMLFormElement) {
    this.frame = form.querySelector("iframe[data-np-theme-frame]");
    this.blockSpecimen = initBlockSpecimen(form);
    const rejected = parseRecord(form.dataset["npThemeRejected"]);
    for (const name of PATCH_FIELDS) {
      const field = this.input(name);
      if (field && typeof rejected[name] === "string") field.value = rejected[name];
    }
    this.fields = Array.from(form.elements).filter(isDesignField);
    const counts = new Map<string, number>();
    this.fieldKeys = this.fields.map((field) => {
      const key = field instanceof HTMLInputElement && isCheckable(field)
        ? JSON.stringify([field.name, field.value]) : field.name;
      const index = counts.get(key) ?? 0;
      counts.set(key, index + 1);
      return JSON.stringify([key, index]);
    });
    this.history = [this.snapshot()];
    const route = form.dataset["siteStyleShell"];
    const theme = this.input("theme")?.value;
    const label = form.dataset["siteStyleChangeLabel"];
    if (route && theme && label) {
      const endpoint = new URL(route, location.href);
      if (endpoint.origin !== location.origin) return;
      this.session = styleSessions.get(theme) ?? new StyleSession(theme, endpoint, label);
      styleSessions.set(theme, this.session);
      this.session.view = this;
      const draft = this.session.draft;
      if (draft) {
        const version = this.input("designVersion");
        if (version && version.value !== draft.version) this.session.conflict = form.cloneNode(true) as HTMLFormElement;
        const base = this.history[0]!;
        const indexes = new Map(draft.fields.map((key, index) => [key, index]));
        const restore = (snapshot: Snapshot) => this.fieldKeys.map((key, index) =>
          snapshot[indexes.get(key) ?? -1] ?? base[index]!);
        this.history.splice(0, 1, ...draft.history.map(restore));
        this.step = draft.step;
        this.applySnapshot(restore(draft.current));
        if (version) version.value = draft.version;
        form.dataset["npThemeStyles"] = draft.styles;
        form.dataset["npThemeStoredVariation"] = draft.variation;
        form.toggleAttribute("data-np-theme-stored-style", draft.storedStyle);
      }
    }
  }

  get connected(): boolean { return this.form.isConnected; }

  destroy(): void {
    this.outline?.destroy();
    this.blockSpecimen?.(undefined, undefined);
    this.listeners.abort();
    window.clearTimeout(this.timer);
    this.previewRequest?.abort();
    if (this.session?.view === this) this.session.view = undefined;
  }

  replace(form: HTMLFormElement): void {
    if (!this.connected) return;
    const focus = this.form.contains(document.activeElement);
    const review = document.activeElement?.closest("dialog[data-site-workspace-dialog]");
    this.form.replaceWith(form);
    init();
    const focusHeading = () => {
      if (!form.isConnected) return;
      const target = [
        "[data-site-style-title]", ".pg-style__header h2", "[data-site-style-controls]",
      ].map((selector) => form.querySelector<HTMLElement>(selector)).find((item) => item?.getClientRects().length);
      target?.focus({ preventScroll: true });
    };
    if (focus) focusHeading();
    else review?.addEventListener("close", focusHeading, { once: true });
    document.dispatchEvent(new Event("np:content-replaced"));
  }

  start(): void {
    initThemeCss(this.form);
    initThemePresets(this.form);
    initThemeBlocks(this.form);
    initThemeBackground(this.form);
    initThemeShadows(this.form);
    initThemeElements(this.form);
    initThemeFonts(this.form);
    initThemeFontSizes(this.form);
    initThemeLayout(this.form);
    initThemeTypography(this.form, this.listeners.signal);
    if (this.session?.draft) this.syncColorInputs();
    if (this.session) {
      const workspace = siteWorkspace();
      workspace.events.addEventListener("change", () => {
        const identity = workspace.identityPreview?.();
        if (identity === this.identityPreview) return;
        this.identityPreview = identity;
        this.preview(true);
      }, { signal: this.listeners.signal });
    }
    this.syncStyles();
    this.frame?.addEventListener("load", () => this.frameLoaded());
    this.form.addEventListener("np:theme-block-scope", (event) => {
      this.blockScope = (event as CustomEvent<BlockScope>).detail;
      if (!this.blockScope.restoring) this.showBook("blocks");
      this.blockSpecimen?.(this.blockScope, this.blockScope.type ? this.previewBody() : undefined);
    });
    this.form.addEventListener("np:theme-font-library-saved", (event) => this.fontLibrarySaved(event));
    this.form.addEventListener("change", (event) => {
      if (event.target instanceof HTMLInputElement && event.target.name === "stylePresetPatch") {
        this.syncColorInputs();
        this.syncStyles();
      }
      if (isField(event.target)) this.edit(event.target, true);
    });
    this.form.addEventListener("click", (event) => this.click(event));
    this.form.addEventListener("keydown", (event) => this.tabKey(event));
    this.form.addEventListener("focusin", (event) => {
      if (event.target instanceof HTMLButtonElement && event.target.matches(REVISION_CHOICE)) {
        this.roveRevision(event.target);
      }
    });
    this.form.addEventListener("submit", (event) => this.submit(event));
    const revisions = this.form.querySelector<HTMLDetailsElement>("details[data-np-theme-revisions]");
    revisions?.addEventListener("toggle", () => {
      if (revisions.open || !this.revision) return;
      this.selectRevision(undefined);
      this.preview();
    });

    const selected = this.form.querySelector<HTMLButtonElement>(`${TAB}[aria-selected="true"]`);
    if (selected) this.selectTab(selected);

    const target = this.form.querySelector<HTMLElement>('[data-np-theme-target][aria-pressed="true"]');
    const device = this.form.querySelector<HTMLElement>('[data-np-theme-device][aria-pressed="true"]');
    this.setTarget(this.session?.target ?? asTarget(target?.dataset["npThemeTarget"]) ?? "home");
    this.setDevice(this.session?.device ?? asDevice(device?.dataset["npThemeDevice"]) ?? "desktop");
    this.outline = initStyleOutline(this.form, (section, book) => this.navigateStyle(section, book));
    this.form.querySelector("dialog[data-np-theme-review]")?.addEventListener("close", () => this.submitter?.focus({ preventScroll: true }));
    this.revisionConfirm()?.addEventListener("close", () => {
      if (this.revision) this.form.querySelector<HTMLElement>("[data-np-theme-revision-apply]")?.focus({ preventScroll: true });
    });
    this.updateHistoryButtons();
    if (this.target !== "book") this.preview();
  }

  private navigateStyle(section: string, book: boolean): void {
    const historical = this.revision && section !== "history";
    if (section !== "history") {
      this.revisionPage = 0;
      this.matchingRevision = undefined;
    }
    if (historical) this.selectRevision(undefined);
    else if (section === "history") this.updateRevisionChoices(this.snapshot());
    if (book) {
      const loadingBook = this.target !== "book";
      this.setTarget("book");
      const view = section === "colors" ? "color" : section === "typography" ? "fontFamily" : section === "blocks" ? "blocks" : "overview";
      this.showBook(view);
      if (loadingBook || historical) this.preview();
    } else if (this.target === "book") {
      this.setTarget(this.siteTarget);
      this.preview();
    } else if (historical) {
      this.preview();
    }
  }

  edit(field: Field, commit: boolean): void {
    if (field instanceof HTMLInputElement && field.matches(COLOR)) {
      const value = field.parentElement?.querySelector<HTMLInputElement>(COLOR_VALUE);
      if (value) value.value = field.value;
    } else if (!this.fields.includes(field)) return;

    this.selectRevision(undefined);
    const hint = asTarget(field.closest<HTMLElement>("[data-np-theme-target-hint]")?.dataset["npThemeTargetHint"]);
    if (hint && (!this.outline || this.target !== "book")) this.setTarget(hint);

    if (commit) this.record();
    else this.updateHistoryButtons();
    this.preview(true);
  }

  private click(event: MouseEvent): void {
    if (!(event.target instanceof Element)) return;
    const summary = event.target.closest("summary");
    const group = summary?.parentElement;
    if (group instanceof HTMLDetailsElement && !group.open) {
      const view = asBookView(group.dataset["npThemeTokenGroup"]);
      if (view) this.showBook(view);
      else if (group.hasAttribute("data-np-theme-block-directory")) this.showBook("blocks");
    }
    const button = event.target.closest("button");
    if (!button || button.disabled) return;
    if (button.hasAttribute("data-site-style-controls")) this.rememberBookScroll();

    const target = asTarget(button.dataset["npThemeTarget"]);
    const device = asDevice(button.dataset["npThemeDevice"]);
    if (target) {
      event.preventDefault();
      if (target !== this.target) {
        this.outline?.syncBook(target === "book");
        if (target === "book" && this.outline) {
          this.navigateStyle(this.form.dataset["siteStyleSection"] ?? "overview", true);
        } else {
          this.setTarget(target);
          this.preview();
        }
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
      const fresh = this.session?.conflict;
      if (fresh && this.session) {
        fresh.querySelector(".np-errsum")?.remove();
        this.session.clear();
        this.replace(fresh);
        return;
      }
      this.restore(0);
      this.history.splice(1);
      this.updateHistoryButtons();
    } else if (button.hasAttribute("data-np-theme-reset-styles")) {
      event.preventDefault();
      this.resetStyles(button);
    } else if (button.hasAttribute("data-np-theme-token-reset")) {
      event.preventDefault();
      this.resetToken(button);
    } else if (button.matches(REVISION_CHOICE)) {
      this.roveRevision(button);
      const current = this.currentRevision(this.snapshot());
      const active = sameRevisionStyles(button, current);
      this.matchingRevision = active ? button : undefined;
      this.selectRevision(button.hasAttribute("data-np-theme-revision-draft") || active ? undefined : button);
      this.preview();
    } else if (button.hasAttribute("data-np-theme-revision-nav")) {
      this.changeRevisionPage(button.dataset["npThemeRevisionNav"]);
    } else if (button.hasAttribute("data-np-theme-revision-cancel")) {
      const previous = this.revision;
      this.selectRevision(undefined);
      previous?.focus();
      this.preview();
    } else if (button.hasAttribute("data-np-theme-revision-apply")) {
      const confirm = this.revisionConfirm();
      if (this.revision && confirm && !same(this.snapshot(), this.history[0])) {
        confirm.showModal();
        confirm.querySelector<HTMLElement>("[data-np-theme-revision-keep]")?.focus();
      } else this.applyRevision();
    } else if (button.hasAttribute("data-np-theme-revision-keep")) {
      this.revisionConfirm()?.close();
    } else if (button.hasAttribute("data-np-theme-revision-replace")) {
      this.revisionConfirm()?.close();
      this.applyRevision();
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
    if (!(button instanceof HTMLButtonElement)) return;
    if (button.matches(REVISION_CHOICE)) {
      this.revisionKey(event, button);
      return;
    }
    if (!button.matches(TAB)) return;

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
    if (this.revision && field?.value !== "styles") {
      this.selectRevision(undefined);
      this.preview();
    }
  }

  private setTarget(target: Target): void {
    this.target = target;
    if (target !== "book") {
      this.siteTarget = target;
      if (this.session) this.session.target = target;
    }
    for (const button of this.form.querySelectorAll<HTMLElement>("[data-np-theme-target]")) {
      button.setAttribute("aria-pressed", String(button.dataset["npThemeTarget"] === target));
    }
  }

  private input(name: string): HTMLInputElement | null {
    const field = this.form.elements.namedItem(name);
    return field instanceof HTMLInputElement ? field : null;
  }

  private revisions(): NodeListOf<HTMLButtonElement> {
    return this.form.querySelectorAll(REVISION_OPTION);
  }

  private revisionChoices(): HTMLButtonElement[] {
    return [...this.form.querySelectorAll<HTMLButtonElement>(REVISION_CHOICE)];
  }

  private roveRevision(active: HTMLButtonElement): void {
    for (const option of this.revisionChoices()) option.tabIndex = option === active ? 0 : -1;
  }

  private revisionKey(event: KeyboardEvent, active: HTMLButtonElement): void {
    const options = this.revisionChoices().filter((option) => !option.hidden);
    const index = options.indexOf(active);
    if (index < 0) return;

    const offset = event.key === "ArrowUp" ? -1 : event.key === "ArrowDown" ? 1 : 0;
    if (!offset && event.key !== "Home" && event.key !== "End") return;
    const next = event.key === "Home" ? 0 : event.key === "End" ? options.length - 1 :
      Math.min(Math.max(index + offset, 0), options.length - 1);
    event.preventDefault();
    options[next]?.focus();
  }

  private revisionConfirm(): HTMLDialogElement | null {
    return this.form.querySelector("dialog[data-np-theme-revision-confirm]");
  }

  private revisionPages(): number {
    return Number(this.form.querySelector<HTMLElement>("[data-np-theme-revision-pages]")?.dataset["npThemeRevisionPages"]) || 0;
  }

  private changeRevisionPage(action: string | undefined): void {
    const last = this.revisionPages() - 1;
    const next = action === "first" ? 0 : action === "last" ? last : this.revisionPage + (action === "next" ? 1 : -1);
    if (next < 0 || next > last || next === this.revisionPage) return;
    this.revisionPage = next;
    this.matchingRevision = undefined;
    if (this.revision) {
      this.selectRevision(undefined);
      this.preview();
    } else this.updateRevisionChoices(this.snapshot());
    this.revisionChoices().find((option) => !option.hidden && option.tabIndex === 0)?.focus();
  }

  private currentRevision(snapshot: Snapshot): HTMLButtonElement | undefined {
    if (!this.revisionPages()) return undefined;
    const revisions = [...this.revisions()];
    if (same(snapshot, this.history[0])) {
      const styles = JSON.stringify(parseRecord(this.form.dataset["npThemeStyles"]));
      const variation = this.form.dataset["npThemeStoredVariation"] ?? "";
      return revisions.find((option) => (option.dataset["variation"] ?? "") === variation &&
        JSON.stringify(parseRecord(option.dataset["styles"])) === styles);
    }
    const applied = this.input(REVISION)?.value;
    const candidate = revisions.find((option) => option.dataset["npThemeRevision"] === applied);
    if (candidate && !PATCH_FIELDS.some((name) => this.input(name)?.value)) {
      const source = parseRecord(candidate.dataset["styles"]);
      const variation = candidate.dataset["variation"] ?? "";
      const matches = this.fields.every((field) => {
        if (field.name === "variation" && field instanceof HTMLInputElement && field.type === "radio") {
          return field.checked === (field.value === variation);
        }
        return field.value === revisionFieldValue(source, field.name, field.value);
      });
      if (matches) return candidate;
    }
    return this.form.querySelector<HTMLButtonElement>("[data-np-theme-revision-draft]") ?? undefined;
  }

  private updateRevisionChoices(snapshot: Snapshot): void {
    const pages = this.revisionPages();
    if (!pages) return;
    const choices = this.revisionChoices();
    const current = this.currentRevision(snapshot);
    const matching = this.matchingRevision && sameRevisionStyles(this.matchingRevision, current);
    const selected = this.revision ?? (matching ? this.matchingRevision : current);
    const dirty = !same(snapshot, this.history[0]);
    for (const option of choices) {
      option.hidden = option.hasAttribute("data-np-theme-revision-draft") ? this.revisionPage !== 0 || !dirty :
        Number(option.dataset["npThemeRevisionPage"]) !== this.revisionPage;
      option.setAttribute("aria-selected", String(!option.hidden && option === selected));
      const active = option.querySelector<HTMLElement>("[data-np-theme-revision-active]");
      if (active) active.hidden = option !== selected || !sameRevisionStyles(option, current);
      const summary = option.querySelector<HTMLElement>("[data-np-theme-revision-summary]");
      if (summary) summary.hidden = option !== selected;
    }
    const tabbable = choices.find((option) => !option.hidden && option === document.activeElement) ??
      choices.find((option) => !option.hidden && option === selected) ?? choices.find((option) => !option.hidden);
    if (tabbable) this.roveRevision(tabbable);
    for (const button of this.form.querySelectorAll<HTMLButtonElement>("[data-np-theme-revision-nav]")) {
      const action = button.dataset["npThemeRevisionNav"];
      button.disabled = action === "first" || action === "previous" ? this.revisionPage === 0 : this.revisionPage === pages - 1;
    }
    for (const status of this.form.querySelectorAll<HTMLElement>("[data-np-theme-revision-status]")) {
      status.hidden = Number(status.dataset["npThemeRevisionStatus"]) !== this.revisionPage;
    }
  }

  private selectRevision(revision: HTMLButtonElement | undefined): void {
    if (this.revision === revision) {
      this.updateRevisionChoices(this.snapshot());
      return;
    }
    this.revision = revision;
    for (const option of this.revisions()) {
      option.setAttribute("aria-selected", String(option === revision));
    }
    for (const indicator of this.form.querySelectorAll<HTMLElement>("[data-np-theme-revision-actions], [data-np-theme-historical]")) {
      indicator.hidden = !revision;
    }
    for (const save of this.form.querySelectorAll<HTMLButtonElement>('.pg-design__actions button[type="submit"]')) {
      save.disabled = Boolean(revision);
    }
    if (this.outline) this.updateHistoryButtons();
  }

  private syncStyles(): void {
    const applied = this.input(REVISION)?.value;
    const revision = [...this.revisions()].find((entry) => entry.dataset["npThemeRevision"] === applied);
    const source = this.input(RESET)?.value === "1"
      ? {} : parseRecord(revision?.dataset["styles"] ?? this.form.dataset["npThemeStyles"]);
    const styles = presetDraftStyles(this.form, source);
    const storedStyles = parseRecord(this.form.dataset["npThemeStyles"]);
    this.form.dispatchEvent(new CustomEvent("np:theme-style-sync", { detail: { styles, storedStyles } }));
  }

  private fontLibrarySaved(event: Event): void {
    const result = record((event as CustomEvent<unknown>).detail);
    const version = this.input("designVersion");
    if (!version || typeof result["version"] !== "number" || !Number.isSafeInteger(result["version"])) return;
    const styles = record(result["styles"]);
    version.value = String(result["version"]);
    this.form.dataset["npThemeStyles"] = JSON.stringify(styles);
    this.form.toggleAttribute("data-np-theme-stored-style",
      Object.keys(styles).length > 0 || Boolean(this.form.dataset["npThemeStoredVariation"]));
    this.syncStyles();
    this.updateHistoryButtons();
    this.preview();
  }

  private resetStyles(button: HTMLButtonElement): void {
    const reset = this.input(RESET);
    if (!reset) return;

    this.record();
    this.selectRevision(undefined);
    for (const field of this.fields) {
      if (field.name === "variation" && field instanceof HTMLInputElement && field.type === "radio") {
        field.checked = field.value === "";
      } else if (isStyleValue(field.name)) {
        field.value = "";
      }
    }
    reset.value = this.form.hasAttribute("data-np-theme-stored-style") ? "1" : "";
    this.syncColorInputs();
    this.syncStyles();
    this.record();
    this.preview();
    const menu = button.closest("details");
    if (menu) {
      menu.open = false;
      menu.querySelector("summary")?.focus();
    }
  }

  private applyRevision(): void {
    const revision = this.revision;
    const revisionInput = this.input(REVISION);
    const id = revision?.dataset["npThemeRevision"];
    if (!revision || !revisionInput || id === undefined) return;

    this.record();
    revisionInput.value = id;
    const source = parseRecord(revision.dataset["styles"]);
    const variation = revision.dataset["variation"] ?? "";
    for (const field of this.fields) {
      if (field.name === "variation" && field instanceof HTMLInputElement && field.type === "radio") {
        field.checked = field.value === variation;
      } else if (field.name === "css" || field.name.startsWith("token.")) {
        field.value = revisionFieldValue(source, field.name, field.value);
      }
    }
    for (const name of PATCH_FIELDS) {
      const field = this.input(name);
      if (field) field.value = "";
    }
    this.selectRevision(undefined);
    this.syncColorInputs();
    this.syncStyles();
    this.record();
    revision.focus();
    this.preview();
  }

  private setDevice(device: Device): void {
    if (this.session) this.session.device = device;
    const stage = this.form.querySelector<HTMLElement>("[data-np-theme-stage]");
    if (stage) stage.dataset["device"] = device;
    for (const button of this.form.querySelectorAll<HTMLElement>("[data-np-theme-device]")) {
      button.setAttribute("aria-pressed", String(button.dataset["npThemeDevice"] === device));
    }
  }

  private preview(debounce = false): void {
    this.previewVersion++;
    window.clearTimeout(this.timer);
    this.previewRequest?.abort();
    if (debounce) {
      this.timer = window.setTimeout(() => { void this.postPreview(); }, PREVIEW_DELAY);
    } else {
      void this.postPreview();
    }
  }

  private async postPreview(): Promise<void> {
    if (!this.form.isConnected || !this.frame) return;
    const path = this.form.dataset["npThemeDesign"];
    if (!path) return;
    const endpoint = new URL(path, location.href);
    if (endpoint.origin !== location.origin) return;

    if (this.renderedTarget && this.frame.contentWindow) {
      const position = this.frame.contentDocument?.querySelector<HTMLElement>("[data-np-style-book]")?.dataset["npStyleBookPosition"];
      this.scrollPositions.set(position ?? this.renderedTarget, this.frame.contentWindow.scrollY);
    }
    const body = this.previewBody();
    this.blockSpecimen?.(this.blockScope, body);

    const request = new AbortController();
    const version = this.previewVersion;
    this.previewRequest = request;
    this.previewStatus("loading");
    try {
      const response = await fetch(endpoint, { method: "POST", body, signal: request.signal, redirect: "error" });
      if (request.signal.aborted || version !== this.previewVersion) return;
      if (!response.ok) {
        this.previewStatus("error");
        return;
      }
      const html = await response.text();
      const preview = this.frame.contentDocument;
      if (request.signal.aborted || version !== this.previewVersion || !preview || !this.form.isConnected) return;
      const base = document.createElement("base");
      base.href = endpoint.href;
      // 只替换沙箱文档，避免 iframe 的 POST 导航挤进分面的浏览器历史。
      preview.open();
      this.writtenPreviewVersion = version;
      this.writtenPreviewPalette = response.headers.get("X-NetPress-Preview-Palette") ?? "";
      preview.write(html.replace(/<head(?:\s[^>]*)?>/i, (head) => head + base.outerHTML));
      preview.close();
    } catch {
      if (!request.signal.aborted) this.previewStatus("error");
    } finally {
      if (this.previewRequest === request) this.previewRequest = undefined;
    }
  }

  private previewBody(): URLSearchParams {
    const data = new FormData(this.form);
    data.delete("_handler");
    data.set("target", this.target);
    if (this.revision?.dataset["npThemeRevision"] !== undefined) {
      data.set("stylePreviewRevision", this.revision.dataset["npThemeRevision"]);
    }
    const body = new URLSearchParams();
    for (const [name, value] of data) {
      if (typeof value === "string") body.append(name, value);
    }
    if (this.session && this.identityPreview) {
      const { name, description, logoId, iconId } = this.identityPreview;
      body.set("identity.name", name);
      body.set("identity.description", description);
      body.set("identity.logoId", String(logoId));
      body.set("identity.iconId", String(iconId));
    }
    return body;
  }

  private frameLoaded(): void {
    // 较早的文档可在新请求等待时才完成资源加载。
    if (this.writtenPreviewVersion !== this.previewVersion || !this.form.isConnected) return;
    const preview = this.frame?.contentDocument;
    if (preview?.URL === "about:blank") return;
    if (!preview?.head?.querySelector("#np-styles")) {
      this.previewStatus("error");
      return;
    }

    preview.addEventListener("click", blockPreviewLink, { capture: true, signal: this.listeners.signal });
    preview.addEventListener("auxclick", blockPreviewLink, { capture: true, signal: this.listeners.signal });
    preview.addEventListener("contextmenu", blockPreviewLink, { capture: true, signal: this.listeners.signal });
    preview.addEventListener("click", (event) => {
      const element = event.target as Element | null;
      const type = element?.closest<HTMLElement>("[data-np-style-book-block]")?.dataset["npStyleBookBlock"];
      const group = element?.closest<HTMLElement>("[data-np-style-book-section]")?.dataset["npStyleBookSection"];
      const view = asBookView(element?.closest<HTMLElement>("[data-np-style-book-view]")?.dataset["npStyleBookView"]);
      if (type || group || view) this.rememberBookScroll();
      if (type) this.openBlock(type);
      else if (group) this.openTokenGroup(group);
      else if (view === "blocks") this.openBlockDirectory();
      else if (view === "overview") {
        if (this.outline) this.outline.open("overview", "", false);
        else this.showBook(view);
      }
      else if (view) this.openTokenGroup(view);
    }, { signal: this.listeners.signal });
    if (!this.revision) this.refreshColors(preview);
    const book = preview.querySelector<HTMLElement>("[data-np-style-book]");
    if (book) initStyleBookKeys(book);
    this.applyBookScope();
    book?.removeAttribute("inert");
    book?.removeAttribute("aria-busy");
    this.renderedTarget = this.target;
    const scroll = this.target !== "book" && this.scrollPositions.get(this.target);
    if (scroll) preview.defaultView?.scrollTo(0, scroll);
    this.previewStatus();
  }

  private showBook(view: BookView): void {
    this.bookView = view;
    this.applyBookScope(true);
  }

  private rememberBookScroll(): void {
    const document = this.frame?.contentDocument;
    const position = document?.querySelector<HTMLElement>("[data-np-style-book]")?.dataset["npStyleBookPosition"];
    if (position && document?.defaultView && this.frame?.getClientRects().length) {
      this.scrollPositions.set(position, document.defaultView.scrollY);
    }
  }

  private applyBookScope(animateScroll = false): void {
    if (this.bookVariant) {
      const { element, classes } = this.bookVariant;
      element.classList.remove(...[...element.classList].filter((name) => name.startsWith("is-style-")));
      element.classList.add(...classes);
      this.bookVariant = undefined;
    }
    const preview = this.frame?.contentDocument;
    const book = preview?.querySelector<HTMLElement>("[data-np-style-book]");
    if (!book || !preview?.defaultView) return;
    const samples = [...book.querySelectorAll<HTMLElement>("[data-np-style-book-sample]")];
    const { type, variant, state } = this.blockScope ?? { variant: "", state: "" };
    const active = this.bookView === "blocks" && samples.find((sample) => sample.dataset["npStyleBookSample"] === type);
    const position = active ? `book:blocks:${type}` : `book:${this.bookView}`;
    const previous = book.dataset["npStyleBookPosition"];
    if (previous && previous !== position) this.rememberBookScroll();
    book.dataset["npStyleBookPosition"] = position;

    for (const view of book.querySelectorAll<HTMLButtonElement>("[data-np-style-book-view]")) {
      view.setAttribute("aria-pressed", String(view.dataset["npStyleBookView"] === this.bookView));
    }
    for (const group of book.querySelectorAll<HTMLElement>("[data-np-style-book-group]")) {
      const kind = group.dataset["npStyleBookGroup"];
      group.hidden = this.bookView === "overview"
        ? kind !== "color-overview" && kind !== "fontFamily" && kind !== "overview-blocks"
        : kind !== (this.bookView === "fontFamily" ? "typography-samples" : this.bookView);
    }
    for (const sample of samples) {
      const selected = sample === active;
      sample.hidden = Boolean(active) && !selected;
      sample.toggleAttribute("data-np-style-book-selected", selected);
      const selectorButton = sample.querySelector("button[data-np-style-book-block]");
      if (selected) selectorButton?.setAttribute("aria-current", "true");
      else selectorButton?.removeAttribute("aria-current");
      if (selected && state) sample.dataset["npStyleBookState"] = state;
      else sample.removeAttribute("data-np-style-book-state");
      if (!selected || !variant || !/^[a-z0-9][a-z0-9-]*$/.test(variant)) continue;
      const example = sample.querySelector(".np-style-book__example");
      const selector = sample.dataset["npStyleBookTarget"];
      const element = selector ? example?.querySelector(selector) : example?.firstElementChild;
      if (!element) continue;
      const classes = [...element.classList].filter((name) => name.startsWith("is-style-"));
      element.classList.remove(...classes);
      element.classList.add(`is-style-${variant}`);
      this.bookVariant = { element, classes };
    }
    for (const category of book.querySelectorAll<HTMLElement>("[data-np-style-book-category]")) {
      category.hidden = Boolean(active) && !category.contains(active || null);
    }
    syncStyleBookKeys(book);
    if (previous !== position) {
      const remembered = this.scrollPositions.get(position);
      const win = preview.defaultView;
      const smooth = animateScroll && previous && remembered === undefined && win.scrollY > 0 &&
        win.matchMedia("(prefers-reduced-motion: no-preference)").matches;
      win.scrollTo({ top: remembered ?? 0, behavior: smooth ? "smooth" : "instant" });
    }
  }

  private revealBlocks(): boolean {
    const blocks = this.form.querySelector<HTMLElement>("[data-np-style-blocks]");
    const tab = this.form.querySelector<HTMLButtonElement>("#np-theme-design-tab-styles");
    if (!blocks || !tab) return false;
    this.selectTab(tab);
    const group = blocks.closest("details");
    if (group) group.open = true;
    return true;
  }

  private openBlockDirectory(): void {
    if (this.outline) this.outline.open("blocks");
    else if (this.revealBlocks()) this.form.dispatchEvent(new Event("np:theme-block-directory"));
  }

  private openBlock(type: string): void {
    if (this.outline) this.outline.open("blocks", type);
    else if (this.revealBlocks()) this.form.dispatchEvent(new CustomEvent("np:theme-open-block", { detail: { type } }));
  }

  private openTokenGroup(kind: string): void {
    if (this.outline && (kind === "color" || kind === "fontFamily" || kind === "fontSize")) {
      this.outline.open(kind === "color" ? "colors" : "typography", kind === "color" ? "palette" : kind === "fontSize" ? "sizes" : "");
      return;
    }
    const tab = this.form.querySelector<HTMLButtonElement>("#np-theme-design-tab-styles");
    const group = this.form.querySelector<HTMLDetailsElement>(`details[data-np-theme-token-group="${CSS.escape(kind)}"]`);
    if (!group) return;
    if (this.outline && group.dataset["siteStylePanel"]) this.outline.open(group.dataset["siteStylePanel"]);
    else if (tab) this.selectTab(tab);
    else return;
    group.open = true;
    const view = asBookView(kind);
    if (view) this.showBook(view);
    group.querySelector("summary")?.focus();
  }

  private refreshColors(preview: Document): void {
    const styles = preview.defaultView?.getComputedStyle(preview.body);
    if (!styles) return;
    refreshOverviewSample(this.form, preview, styles, this.writtenPreviewPalette);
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
    this.applySnapshot(snapshot);
    this.selectRevision(undefined);
    this.syncColorInputs();
    this.syncStyles();
    this.updateHistoryButtons(snapshot);
    this.preview();
  }

  private applySnapshot(snapshot: Snapshot): void {
    this.fields.forEach((field, index) => {
      const value = snapshot[index];
      if (typeof value === "string") field.value = value;
      else if (typeof value === "boolean" && field instanceof HTMLInputElement) field.checked = value;
      else if (Array.isArray(value) && field instanceof HTMLSelectElement) {
        [...field.options].forEach((option, position) => { option.selected = value[position] ?? false; });
      }
    });
  }

  private syncColorInputs(): void {
    for (const color of this.form.querySelectorAll<HTMLInputElement>(COLOR)) {
      const value = color.parentElement?.querySelector<HTMLInputElement>(COLOR_VALUE)?.value;
      color.value = value || color.dataset["default"] || color.defaultValue;
    }
  }

  private resetToken(button: HTMLButtonElement): void {
    const group = button.parentElement;
    const color = group?.querySelector<HTMLInputElement>(COLOR);
    const field = group?.querySelector<HTMLInputElement | HTMLTextAreaElement>(`${COLOR_VALUE}, input[name]:not([type="color"]), textarea[name]`);
    if (!field) return;

    this.selectRevision(undefined);
    field.value = "";
    if (color) color.value = color.dataset["default"] ?? color.defaultValue;
    this.record();
    this.preview();
  }

  private updateHistoryButtons(snapshot = this.snapshot()): void {
    const dirty = !same(snapshot, this.history[0]);
    this.form.toggleAttribute("data-np-dirty", dirty);
    this.updateRevisionChoices(snapshot);
    if (this.session) {
      const body = dirty ? new URLSearchParams() : undefined;
      if (body) {
        for (const [name, value] of new FormData(this.form)) {
          if (typeof value === "string") body.append(name, value);
        }
      }
      this.session.draft = dirty || this.history.length > 1 ? {
        fields: this.fieldKeys, current: snapshot, history: [...this.history], step: this.step,
        version: this.input("designVersion")?.value ?? "",
        styles: this.form.dataset["npThemeStyles"] ?? "{}",
        variation: this.form.dataset["npThemeStoredVariation"] ?? "",
        storedStyle: this.form.hasAttribute("data-np-theme-stored-style"), body,
      } : undefined;
      notifyWorkspace();
    }
    for (const indicator of this.form.querySelectorAll<HTMLElement>("[data-np-theme-dirty]")) {
      if (indicator instanceof HTMLInputElement) indicator.value = String(dirty);
      else indicator.hidden = !dirty;
    }

    const pending = !same(snapshot, this.history[this.step]);
    this.disable("undo", this.step === 0 && !pending);
    this.disable("redo", this.step === this.history.length - 1 || pending);
    this.disable("discard", !dirty && this.history.length === 1);
    const reset = this.form.querySelector<HTMLButtonElement>("[data-np-theme-reset-styles]");
    if (reset) {
      const hasStored = this.form.hasAttribute("data-np-theme-stored-style") && this.input(RESET)?.value !== "1";
      reset.disabled = !hasStored && !this.fields.some((field) => field.name === "variation"
        ? field instanceof HTMLInputElement && field.checked && field.value !== ""
        : isStyleValue(field.name) && field.name !== RESET && field.value !== "");
    }
  }

  private disable(action: "undo" | "redo" | "discard", disabled: boolean): void {
    for (const button of this.form.querySelectorAll<HTMLButtonElement>(`button[data-np-theme-${action}]`)) {
      button.disabled = disabled;
    }
  }

  private submit(event: SubmitEvent): void {
    if (this.session) {
      event.preventDefault();
      event.stopPropagation();
      openWorkspaceReview();
      return;
    }
    if (this.revision) {
      event.preventDefault();
      event.stopPropagation();
      return;
    }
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
  if (control.matches(COLOR) || control.closest("[data-np-theme-ui-only]")) return false;
  return control.name.length > 0 && !METADATA.has(control.name) &&
    !control.matches('input:is([type="button"], [type="submit"], [type="reset"], [type="image"], [type="file"])');
}

function isStyleValue(name: string): boolean {
  return name === REVISION || name === "css" || name.startsWith("token.") || PATCH_FIELDS.some((field) => field === name);
}

function isCheckable(input: HTMLInputElement): boolean {
  return input.type === "checkbox" || input.type === "radio";
}

function same(first: Snapshot, second: Snapshot | undefined): boolean {
  return JSON.stringify(first) === JSON.stringify(second);
}

function asTarget(value: string | undefined): Target | undefined {
  return value === "home" || value === "post" || value === "page" || value === "book" ? value : undefined;
}

function asBookView(value: string | undefined): BookView | undefined {
  return value === "overview" || value === "color" || value === "fontFamily" || value === "blocks" ? value : undefined;
}

function record(value: unknown): Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value) ? value as Record<string, unknown> : {};
}

function parseRecord(json: string | undefined): Record<string, unknown> {
  try {
    return json ? record(JSON.parse(json)) : {};
  } catch {
    return {};
  }
}

function stringValue(value: unknown): string {
  return typeof value === "string" ? value : "";
}

function revisionFieldValue(source: Record<string, unknown>, name: string, fallback: string): string {
  if (name === "css") return stringValue(record(source["styles"])["css"]);
  if (name.startsWith("token.")) return revisionToken(record(source["settings"]), name);
  return fallback;
}

function sameRevisionStyles(option: HTMLButtonElement, current: HTMLButtonElement | undefined): boolean {
  return option === current || Boolean(current?.matches(REVISION_OPTION) && option.matches(REVISION_OPTION) &&
    (option.dataset["variation"] ?? "") === (current.dataset["variation"] ?? "") &&
    JSON.stringify(parseRecord(option.dataset["styles"])) === JSON.stringify(parseRecord(current.dataset["styles"])));
}

function revisionToken(settings: Record<string, unknown>, field: string): string {
  const [, kind, slug] = field.split(".");
  if (!slug) return "";
  if (kind === "layout") return stringValue(record(settings["layout"])[slug]);
  const typography = record(settings["typography"]);
  const values = kind === "color" ? record(settings["color"])["palette"] :
    kind === "fontFamily" ? typography["fontFamilies"] : typography["fontSizes"];
  return Array.isArray(values) ? stringValue(record(values.find((entry) => record(entry)["slug"] === slug))["value"]) : "";
}

function asDevice(value: string | undefined): Device | undefined {
  return value === "desktop" || value === "tablet" || value === "mobile" ? value : undefined;
}

function blockPreviewLink(event: Event): void {
  // iframe 的元素属于另一份文档，不能用父窗口的 instanceof Element。
  const target = event.target as Element | null;
  if (target?.closest?.("a[href], area[href], a[xlink\\:href]")) event.preventDefault();
}
