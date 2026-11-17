import { __, sprintf } from "@netpress/i18n";
import {
  canReviewWorkspace,
  isWorkspaceUrl,
  notifyWorkspace,
  openWorkspaceReview,
  pendingWorkspaceChanges,
  relatedPatternOwner,
  siteWorkspace,
} from "../../../site-workspace";
import { closestFrom, make } from "./util";
import { animateSiteCanvas, siteCanvasMotionActive } from "./site-canvas-motion";

const DESIGN_PATH = "/admin/site-editor";
const SURFACES: Readonly<Record<string, string>> = {
  [DESIGN_PATH]: "[data-site-editor].is-design",
  "/admin/site-editor/identity": "[data-site-identity]",
  "/admin/site-editor/pages": "[data-site-editor].is-pages:has([data-site-pages])",
  "/admin/site-editor/styles": "[data-site-style-shell]",
  "/admin/site-editor/patterns": "[data-site-directory]:has(.pg-pattern-workspace)",
  "/admin/site-editor/templates": "[data-site-directory]:has(.pg-template-workspace)",
  "/admin/site-editor/navigation": "[data-np-navigation-manager]",
};
const MOTION = /^\/admin\/site-editor\/(?:pages|patterns|templates|navigation)\/?$/;
const PAGES_PATH = "/admin/site-editor/pages";
const PATTERNS_PATH = "/admin/site-editor/patterns";
const TEMPLATES_PATH = "/admin/site-editor/templates";
const PATTERN_LOCATION_FIELDS = ["kind", "category", "name", "page"];
let installed = false;
const surfacePath = (pathname: string) => pathname.replace(/\/$/, "") || "/";
let previousPath = surfacePath(location.pathname);
let previousSearch = location.search;
let pageReturnRequested = false;
let review: HTMLDialogElement | undefined;
let writing = false;

export function init(): void {
  if (relatedPatternOwner()) return;
  if (!installed) {
    installed = true;
    document.addEventListener("click", navigate);
    document.addEventListener("submit", submit);
    window.addEventListener("popstate", () => {
      const from = new URL(previousPath + previousSearch, location.origin);
      const to = new URL(location.href);
      if (isWorkspaceUrl(from) && isWorkspaceUrl(to) && !pendingWorkspaceChanges().length) animateSiteCanvas(from, to);
    }, true);
    siteWorkspace().events.addEventListener("change", updateControls);
    siteWorkspace().events.addEventListener("review", showReview);
    window.addEventListener("beforeunload", (event) => {
      if (!pendingWorkspaceChanges().length) return;
      event.preventDefault();
      event.returnValue = "";
    });
  }

  const current = new URL(location.href);
  const path = surfacePath(current.pathname);
  const mobile = matchMedia("(max-width: 782px)").matches;
  const surfaceSelector = SURFACES[path];
  const surface = surfaceSelector ? document.querySelector<HTMLElement>(surfaceSelector) : null;
  const returningToPages = surface && path === PAGES_PATH
    && (pageReturnRequested || previousPath !== PAGES_PATH && editorReturnsToPages(previousSearch));
  const returningToTemplates = surface && path === TEMPLATES_PATH
    && previousPath === TEMPLATES_PATH + "/edit" && current.searchParams.get("view") === "list";
  if (returningToPages || returningToTemplates) {
    pageReturnRequested = false;
    const backTarget = surface.querySelector<HTMLElement>(mobile
      ? "[data-site-sidebar-toggle], [data-site-directory-back]" : "aside header a");
    focusSurface(surface, backTarget ?? undefined, true);
  }
  if (previousPath !== path && surface) {
    const entering = MOTION.test(path);
    const returning = path === DESIGN_PATH && MOTION.test(previousPath);
    if (
      (entering || returning) &&
      !siteCanvasMotionActive() &&
      matchMedia("(min-width: 783px) and (prefers-reduced-motion: no-preference)").matches
    ) {
      const sidebar = surface.querySelector<HTMLElement>("aside");
      sidebar?.animate?.(
        [
          { transform: `translateX(${entering ? 50 : -50}px)`, opacity: 0 },
          { transform: "none", opacity: 1 },
        ],
        { duration: 140, easing: "ease-out", id: "np-site-section-slide" },
      );
    }
    if (!returningToPages && !returningToTemplates) {
      const section = path === DESIGN_PATH
        ? /^\/admin\/site-editor\/(identity|styles|pages|navigation|patterns|templates)$/.exec(previousPath)?.[1]
        : undefined;
      const opener = section ? surface.querySelector<HTMLElement>(`[data-site-design-destination="${section}"]`) : null;
      const entry = previousPath === DESIGN_PATH && entering && (!mobile || path.endsWith("/navigation") || path === PATTERNS_PATH)
        ? surface.querySelector<HTMLElement>("aside header a") : null;
      focusSurface(surface, opener ?? entry ?? undefined, !!opener);
    }
  } else if (surface && path === PATTERNS_PATH && previousSearch !== current.search) {
    const from = new URLSearchParams(previousSearch);
    if (PATTERN_LOCATION_FIELDS.some((key) => from.get(key) !== current.searchParams.get(key))) {
      focusSurface(surface, patternFocusTarget(surface, from, current.searchParams));
    }
  } else if (surface && path === PAGES_PATH && previousSearch !== current.search) {
    const previousPage = new URLSearchParams(previousSearch).get("pageId");
    const page = current.searchParams.get("pageId");
    if (previousPage !== page) {
      const rows = surface.querySelectorAll<HTMLElement>("[data-page-id]");
      const row = [...rows].find((item) => item.dataset.pageId === (page ?? previousPage));
      focusSurface(surface, row?.querySelector<HTMLElement>("[data-site-page-pick]") ?? undefined);
    }
  } else if (surface && path === TEMPLATES_PATH && current.searchParams.get("view") === "list") {
    const previousSelection = new URLSearchParams(previousSearch).get("selected");
    const selection = current.searchParams.get("selected");
    if (previousSelection !== selection) {
      const links = surface.querySelectorAll<HTMLElement>("[data-np-template-item]");
      focusSurface(surface, [...links].find((link) => link.dataset.npTemplateItem === (selection ?? previousSelection)));
    }
  }
  if (surface || !surfaceSelector) {
    previousPath = path;
    previousSearch = current.search;
  }
  updateControls();
}

function patternFocusTarget(surface: HTMLElement, from: URLSearchParams, to: URLSearchParams): HTMLElement | undefined {
  const previousName = from.get("name");
  if (previousName && !to.has("name")) {
    const links = surface.querySelectorAll<HTMLElement>("[data-np-pattern-item]");
    const origin = [...links].find((link) => link.dataset.npPatternItem === previousName);
    if (origin) return origin;
  }
  if (surface.classList.contains("is-mobile-navigation") && matchMedia("(max-width: 782px)").matches) {
    const links = surface.querySelectorAll<HTMLAnchorElement>("[data-pattern-category]");
    return [...links].find((link) => {
      const query = new URL(link.href).searchParams;
      return query.get("kind") === from.get("kind") && query.get("category") === from.get("category");
    }) ?? surface.querySelector<HTMLElement>("aside h1") ?? undefined;
  }
  return surface.querySelector<HTMLElement>(".pg-pattern-workspace .np-page-head h1") ?? undefined;
}

function editorReturnsToPages(search: string): boolean {
  return new URLSearchParams(search).get("siteEditorBack")?.split("?", 1)[0] === PAGES_PATH;
}

function focusSurface(surface: HTMLElement, preferred?: HTMLElement, forcePreferred = false): void {
  requestAnimationFrame(() => {
    if (!surface.isConnected) return;
    const active = document.activeElement;
    if (
      !forcePreferred && active &&
      surface.contains(active) &&
      active.getClientRects().length &&
      getComputedStyle(active).visibility === "visible"
    )
      return;
    const selector = matchMedia("(max-width: 782px)").matches
      ? "input[type=search], h1, h2"
      : "h1, h2";
    const target = [preferred, ...surface.querySelectorAll<HTMLElement>(selector)].find(
      (item) => item?.getClientRects().length && getComputedStyle(item).visibility === "visible",
    );
    if (target) {
      if (target.matches("h1, h2") && !target.hasAttribute("tabindex")) target.tabIndex = -1;
      target.focus({ preventScroll: target !== preferred || !target.matches("a") });
    }
  });
}

function navigate(event: MouseEvent): void {
  if (
    event.defaultPrevented ||
    event.button !== 0 ||
    event.ctrlKey ||
    event.metaKey ||
    event.altKey ||
    event.shiftKey
  )
    return;
  const link = closestFrom<HTMLAnchorElement>(event.target, "a[href]");
  if (
    !link ||
    (link.target && link.target !== "_self") ||
    link.hasAttribute("download") ||
    link.closest("[contenteditable=true], [data-site-style-link]") ||
    link.getAttribute("href")?.startsWith("#")
  )
    return;
  const current = new URL(location.href);
  if (!canReviewWorkspace()) return;
  const next = new URL(link.href);
  if (
    next.origin !== current.origin ||
    (next.pathname === current.pathname && next.search === current.search)
  )
    return;
  const blazor = window.Blazor;
  if (!blazor?.navigateTo) return;
  const within = isWorkspaceUrl(current) && isWorkspaceUrl(next);
  if (!within && !pendingWorkspaceChanges().length) return;
  pageReturnRequested = next.pathname === PAGES_PATH && editorReturnsToPages(current.search);
  event.preventDefault();
  const go = () => blazor.navigateTo?.(next.href, { forceLoad: !within });
  if (!within || pendingWorkspaceChanges().length ||
    !animateSiteCanvas(current, next, go, link.hasAttribute("data-site-page-canvas-edit"))) go();
}

function submit(event: SubmitEvent): void {
  if (event.defaultPrevented || !(event.target instanceof HTMLFormElement)) return;
  const form = event.target;
  const submitter = event.submitter;
  const method = submitter?.getAttribute("formmethod") ?? form.method;
  const target = submitter?.getAttribute("formtarget") ?? form.target;
  if (
    method.toLowerCase() !== "get" ||
    (target && target !== "_self") ||
    !isWorkspaceUrl(new URL(location.href))
  )
    return;
  const url = new URL(submitter?.getAttribute("formaction") ?? form.action, location.href);
  const blazor = window.Blazor;
  if (!isWorkspaceUrl(url) || !blazor?.navigateTo) return;
  const params = new URLSearchParams();
  for (const [name, value] of new FormData(form, submitter))
    params.append(name, typeof value === "string" ? value : value.name);
  url.search = params.toString();
  event.preventDefault();
  blazor.navigateTo(url.href, { forceLoad: false });
}

function updateControls(): void {
  if (!isWorkspaceUrl(new URL(location.href))) return;
  const count = pendingWorkspaceChanges().length;
  for (const button of document.querySelectorAll<HTMLButtonElement>(
    "[data-site-workspace-review]",
  )) {
    button.disabled = count === 0 || writing;
    button.textContent =
      count === 0
        ? __("SavedState.Saved")
        : count === 1
          ? __("SiteEditor.ReviewOne")
          : sprintf(__("SiteEditor.ReviewCount"), count);
    button.setAttribute("aria-haspopup", "dialog");
    button.onclick = openWorkspaceReview;
  }
}

function showReview(event: Event): void {
  if ((review?.open && review.isConnected) || writing || !canReviewWorkspace())
    return;
  const changes = pendingWorkspaceChanges();
  if (!changes.length) return;
  const trigger = (event as CustomEvent<HTMLElement | null>).detail;
  const previous = trigger?.isConnected ? trigger : document.activeElement as HTMLElement | null;
  const dialog = make("dialog", "np-dialog np-scope");
  review = dialog;
  dialog.dataset.siteWorkspaceDialog = "";
  const form = document.createElement("form");
  const head = make("header", "np-dialog__head");
  const title = make("h2", "np-dialog__title", __("SiteChanges.ReadyToSave"));
  title.id = "np-workspace-review-title";
  dialog.setAttribute("aria-labelledby", title.id);
  head.append(title);
  const body = make("div", "np-dialog__body");
  body.append(make("p", "", sprintf(__("SiteChanges.PendingCount"), changes.length)));
  const foot = make("footer", "np-dialog__foot");
  const cancel = make("button", "np-btn", __("Common.Cancel"));
  cancel.type = "button";
  const save = make("button", "np-btn np-btn--primary", __("Common.Save"));
  save.type = "submit";
  const rows = changes.map((change) => {
    const row = make("label", "np-check");
    const input = document.createElement("input");
    input.type = "checkbox";
    input.checked = true;
    row.append(
      input,
      make(
        "span",
        "",
        change.title() === change.label ? change.label : `${change.title()} · ${change.label}`,
      ),
    );
    body.append(row);
    const overwrite = change.conflictResolution
      ? make("button", "np-btn np-btn--sm np-btn--danger-quiet", __("ConflictDialog.Overwrite"))
      : null;
    if (overwrite) {
      overwrite.type = "button";
      overwrite.hidden = true;
      body.append(overwrite);
    }
    return { change, row, input, overwrite, failure: null as string | null };
  });
  const error = make("p", "np-inline-alert np-inline-alert--danger");
  error.setAttribute("role", "alert");
  foot.append(cancel, save);
  form.append(head, body, foot);
  dialog.append(form);
  document.body.append(dialog);

  const sync = () => {
    for (const item of rows) {
      item.input.disabled = writing;
      if (item.overwrite) {
        item.overwrite.disabled = writing;
        item.overwrite.hidden = !item.failure || !item.change.conflictResolution?.available();
      }
    }
    cancel.disabled = writing;
    save.disabled = writing || !rows.some(({ change, input }) => input.checked && change.dirty());
    save.textContent = writing ? __("PublishButton.Saving") : __("Common.Save");
  };
  form.addEventListener("change", sync);
  cancel.addEventListener("click", () => dialog.close());
  dialog.addEventListener("cancel", (event) => {
    if (writing) event.preventDefault();
  });
  dialog.addEventListener(
    "close",
    () => {
      dialog.remove();
      if (review === dialog) review = undefined;
      siteWorkspace().reviewing = false;
      notifyWorkspace();
      requestAnimationFrame(() => {
        if (!review?.open && previous?.isConnected) previous.focus({ preventScroll: true });
      });
    },
    { once: true },
  );
  form.addEventListener("submit", (event) => {
    event.preventDefault();
    if (writing || save.disabled) return;
    for (const item of rows) item.failure = null;
    void writeChanges(rows.filter(({ input, change }) => input.checked && change.dirty()));
  });
  for (const item of rows) {
    item.overwrite?.addEventListener("click", () => {
      if (!writing && item.change.conflictResolution?.available()) void writeChanges([item], true);
    });
  }
  async function writeChanges(selected: typeof rows, overwrite = false): Promise<void> {
    writing = true;
    error.remove();
    sync();
    updateControls();
    try {
      for (const item of selected) {
        const { change } = item;
        if (!change.dirty()) continue;
        item.failure = null;
        try {
          const saved = overwrite ? await change.conflictResolution?.overwrite() : await change.save();
          if (!saved) throw new Error(__("Actions.SavingFailed"));
          if (!change.dirty()) {
            item.row.remove();
            item.overwrite?.remove();
          }
        } catch (reason) {
          item.failure = `${change.title()} · ${reason instanceof Error ? reason.message : __("Actions.SavingFailed")}`;
        }
      }
      const failures = rows.flatMap(({ failure }) => failure ? [failure] : []);
      if (failures.length) {
        error.textContent = failures.join("\n");
        body.append(error);
      } else if (!overwrite || !rows.some(({ change }) => change.dirty())) dialog.close();
    } finally {
      writing = false;
      sync();
      updateControls();
      if (dialog.open && !dialog.contains(document.activeElement)) {
        (save.disabled ? cancel : save).focus();
      }
    }
  }
  dialog.showModal();
  siteWorkspace().reviewing = true;
  notifyWorkspace();
}
