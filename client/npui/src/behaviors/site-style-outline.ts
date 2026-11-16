import { changeStyleScreen } from "./site-style-motion";

interface StyleOutline {
  open(section: string, detail?: string, showControls?: boolean): void;
  syncBook(active: boolean): void;
  destroy(): void;
}

let outlineDocumentKey: string | undefined;

/** 在同一个表单里切换样式分面。URL 可直接打开，前进和后退保留当前草稿。 */
export function initStyleOutline(form: HTMLFormElement, navigate: (section: string, book: boolean) => void): StyleOutline | undefined {
  const route = form.dataset["siteStyleShell"];
  const field = form.querySelector<HTMLInputElement>('input[name="styleSection"]');
  const detailField = form.querySelector<HTMLInputElement>('input[name="styleDetail"]');
  const previewField = form.querySelector<HTMLInputElement>('input[name="stylePreview"]');
  const subheader = form.querySelector<HTMLElement>("[data-site-style-subheader]");
  const heading = form.querySelector<HTMLElement>("[data-site-style-title]");
  if (!route || !field || !subheader || !heading) return;

  const panels = [...form.querySelectorAll<HTMLElement>("[data-site-style-panel]")];
  const links = [...form.querySelectorAll<HTMLAnchorElement>("[data-site-style-link][data-style-label]")];
  const more = form.querySelector<HTMLDetailsElement>("[data-site-style-more]");
  const bookButton = form.querySelector<HTMLButtonElement>("[data-site-style-book]");
  const controlsButton = form.querySelector<HTMLButtonElement>("[data-site-style-controls]");
  const previewButton = form.querySelector<HTMLButtonElement>("[data-site-style-preview]");
  const preview = form.querySelector<HTMLIFrameElement>("[data-np-theme-frame]");
  const blocks = new Map([...form.querySelectorAll<HTMLButtonElement>("[data-np-block-type]")].map((item) => [
    item.dataset["npBlockType"], item,
  ]));
  let previewFocus: HTMLElement | undefined;
  const isMobile = () => window.matchMedia("(max-width: 782px)").matches;
  const documentKey = outlineDocumentKey ??= crypto.getRandomValues(new Uint32Array(2)).join(":");
  let book = false;
  let detail = "";
  const sectionOpeners = new Map<string, HTMLAnchorElement>();

  const address = () => new URL(location.href);
  const entry = () => ({
    ...history.state, npStyleOutline: documentKey, npStylePreviewPane: form.classList.contains("is-style-preview"),
  });
  const rememberPane = () => {
    if (location.pathname === route) history.replaceState(entry(), "", location.href);
  };
  const push = (replace = false) => {
    const url = address();
    if (url.pathname !== route) return;
    if (field.value === "overview") url.searchParams.delete("section");
    else url.searchParams.set("section", field.value);
    if (detail) url.searchParams.set("detail", detail);
    else url.searchParams.delete("detail");
    if (book) url.searchParams.set("preview", "stylebook");
    else url.searchParams.delete("preview");
    if (url.href !== location.href) {
      if (replace) history.replaceState(entry(), "", url);
      else history.pushState(entry(), "", url);
    }
  };
  const syncBook = (active: boolean) => {
    book = active;
    bookButton?.setAttribute("aria-pressed", String(active));
    form.toggleAttribute("data-site-style-book-open", active);
    if (previewField) previewField.value = active ? "stylebook" : "";
  };

  const normalizeDetail = (section: string, next: unknown): string => {
    if (typeof next !== "string") return "";
    if (section === "colors") return next === "palette" ? next : "";
    if (section === "shadows") return /^edit\/(default|theme|custom)\/[a-z0-9][a-z0-9-]{0,63}$/.test(next) ? next : "";
    if (section === "typography") {
      return /^(?:text|link|heading|caption|button|sizes(?:\/[a-z0-9][a-z0-9-]{0,63})?)$/.test(next) ? next : "";
    }
    if (section !== "blocks") return "";
    const [type, variant] = next.split("/variations/");
    if (!type) return "";
    const block = blocks.get(type);
    if (!block) return "";
    return variant && next === `${type}/variations/${variant}` &&
      block.dataset["properties"]?.split(" ").some((property) => property.startsWith(`variant.${variant}.`)) &&
      Object.hasOwn(JSON.parse(block.dataset["npBlockVariants"] || "{}"), variant) ? next : type;
  };

  const setDetail = (next: unknown) => {
    detail = normalizeDetail(field.value, next);
    if (detailField) detailField.value = detail;
  };

  const isReturn = (section: string, nextDetail: string) => section === "overview" ||
    section === field.value && (!nextDetail || detail.startsWith(`${nextDetail}/`));

  const focusOverview = (previous: string) => {
    const destinationFor = (opener: HTMLAnchorElement | undefined) =>
      opener && more?.contains(opener) ? more.querySelector("summary") : opener;
    const remembered = destinationFor(sectionOpeners.get(previous));
    const destinations = links.filter((item) => item.dataset["siteStyleLink"] === previous).map(destinationFor);
    const destination = remembered?.getClientRects().length ? remembered :
      destinations.find((item) => item?.getClientRects().length) ?? destinations[0] ??
      links.find((item) => item.getClientRects().length);
    destination?.focus();
  };

  const show = (requested: string, updateUrl: boolean, focus: boolean, requestedDetail = "") => {
    const previous = field.value;
    const link = links.find((item) => item.dataset["siteStyleLink"] === requested);
    const section = link ? requested : "overview";
    field.value = section;
    setDetail(requestedDetail);
    form.dataset["siteStyleSection"] = section;
    for (const panel of panels) panel.hidden = !panel.dataset["siteStylePanel"]?.split(" ").includes(section);
    subheader.hidden = section === "overview";
    if (link) heading.textContent = link.dataset["styleLabel"] ?? "";
    if (more) more.open = false;
    if (updateUrl) push();
    const nestedFocus = focus && detail !== "" && section !== "typography";
    form.dispatchEvent(new CustomEvent("np:theme-style-detail-restore", { detail: {
      section, detail: section === "typography" ? detail : "", routeDetail: detail, focus: nestedFocus,
    } }));
    navigate(section, book);
    if (focus) {
      if (section === "overview") focusOverview(previous);
      else if (!nestedFocus) heading.focus({ preventScroll: true });
    }
  };

  form.addEventListener("np:theme-style-detail", (event) => {
    if (!(event instanceof CustomEvent)) return;
    setDetail(event.detail?.detail);
    push(event.detail?.replace === true);
  });

  form.addEventListener("click", (event) => {
    if (!(event.target instanceof Element)) return;
    const link = event.target.closest<HTMLAnchorElement>("a[data-site-style-link]");
    if (link && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey) {
      event.preventDefault();
      const section = link.dataset["siteStyleLink"] ?? "overview";
      if (section !== "overview") sectionOpeners.set(section, link);
      changeStyleScreen(form, section === "overview", () => show(section, true, true), section !== field.value);
    } else if (event.target.closest("[data-site-style-book]")) {
      syncBook(!book);
      form.classList.toggle("is-style-preview", book);
      push();
      navigate(field.value, book);
      if (book && isMobile()) controlsButton?.focus();
    } else if (event.target.closest("[data-site-style-preview]")) {
      form.classList.add("is-style-preview");
      rememberPane();
      controlsButton?.focus();
      if (book && previewFocus) {
        const opener = previewFocus.isConnected && previewFocus.getClientRects().length ? previewFocus :
          [...preview?.contentDocument?.querySelectorAll<HTMLElement>("[data-np-style-book-block]") ?? []]
            .find((item) => item.dataset["npStyleBookBlock"] === previewFocus?.dataset["npStyleBookBlock"] &&
              item.getClientRects().length);
        opener?.focus({ preventScroll: true });
      }
    } else if (event.target.closest("[data-site-style-controls]")) {
      form.classList.remove("is-style-preview");
      rememberPane();
      previewButton?.focus();
    } else if (more?.open && !more.contains(event.target)) {
      more.open = false;
    }
  });
  form.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && more?.open && more.contains(document.activeElement)) {
      event.preventDefault();
      more.open = false;
      more.querySelector("summary")?.focus();
    }
  });

  const restoreAddress = (traversal = false) => {
    const url = address();
    if (url.pathname !== route) return;
    const active = url.searchParams.get("preview") === "stylebook";
    const section = url.searchParams.get("section") ?? "overview";
    const rawDetail = url.searchParams.get("detail") ?? "";
    const requestedDetail = normalizeDetail(section, rawDetail);
    const previous = field.value;
    const previousDetail = detail;
    const changed = section !== previous || requestedDetail !== previousDetail;
    const bookChanged = active !== book;
    const savedPane: unknown = history.state?.npStylePreviewPane;
    const showPreview = traversal && isMobile() && typeof savedPane === "boolean" ? savedPane : active;
    const paneChanged = showPreview !== form.classList.contains("is-style-preview");
    const update = () => {
      syncBook(active);
      form.classList.toggle("is-style-preview", showPreview);
      show(section, false, false, requestedDetail);
      if (requestedDetail !== rawDetail) {
        if (requestedDetail) url.searchParams.set("detail", requestedDetail);
        else url.searchParams.delete("detail");
        history.replaceState(entry(), "", url);
      }
      if (!traversal || (!changed && !bookChanged && !paneChanged)) return;
      if (showPreview && isMobile()) controlsButton?.focus({ preventScroll: true });
      else if (!changed && bookChanged) bookButton?.focus({ preventScroll: true });
      else if (field.value === "overview") focusOverview(previous);
      else {
        let returnTarget: HTMLElement | null | undefined;
        if (section === previous && section === "blocks") {
          if (!requestedDetail) returnTarget = blocks.get(previousDetail.split("/variations/")[0]);
          else if (previousDetail.startsWith(`${requestedDetail}/variations/`)) {
            const previousVariant = previousDetail.slice(`${requestedDetail}/variations/`.length);
            returnTarget = [...form.querySelectorAll<HTMLButtonElement>("[data-np-block-variant-choice]")]
              .find((button) => button.dataset["npBlockVariantChoice"] === previousVariant);
          }
        } else if (section === previous && section === "colors" && previousDetail === "palette" && !requestedDetail) {
          returnTarget = form.querySelector<HTMLElement>("[data-elements-open-palette]");
        } else if (section === "shadows") {
          returnTarget = detail ? form.querySelector<HTMLElement>("[data-np-shadow-title]") :
            [...form.querySelectorAll<HTMLButtonElement>("[data-np-shadow-open]")]
              .find((button) => button.dataset["npShadowOpen"] === previousDetail);
        }
        const back = [...form.querySelectorAll<HTMLElement>(
          "[data-fonts-leaf-back], [data-font-size-back], [data-elements-back], [data-np-block-back]",
        )].find((item) => item.getClientRects().length);
        const blockHeading = section === "blocks" && requestedDetail ? form.querySelector<HTMLElement>("[data-np-block-title]") : null;
        (returnTarget?.getClientRects().length ? returnTarget : blockHeading ?? back ?? subheader.querySelector("a") ?? heading).focus();
      }
    };
    if (traversal) {
      changeStyleScreen(form, isReturn(section, requestedDetail), update, changed && !bookChanged);
    } else update();
  };
  // 同文档分面由此处还原，避免 Blazor 增强导航用服务端表单值覆盖草稿。
  const onHistory = (event: PopStateEvent) => {
    if (!form.isConnected) {
      window.removeEventListener("popstate", onHistory, true);
      return;
    }
    if (location.pathname !== route || event.state?.npStyleOutline !== documentKey) return;
    event.stopImmediatePropagation();
    restoreAddress(true);
  };
  window.addEventListener("popstate", onHistory, true);
  restoreAddress();
  rememberPane();
  resizePanel(form);

  return {
    open(section, requestedDetail = "", showControls = true) {
      const next = links.some((item) => item.dataset["siteStyleLink"] === section) ? section : "overview";
      const nextDetail = normalizeDetail(next, requestedDetail);
      const changed = next !== field.value || nextDetail !== detail;
      changeStyleScreen(form, isReturn(next, nextDetail), () => {
        if (showControls) {
          const focused = preview?.contentDocument?.activeElement;
          previewFocus = focused?.matches("[data-np-style-book] button") ? focused as HTMLElement : undefined;
          form.classList.remove("is-style-preview");
        }
        show(next, true, showControls, nextDetail);
      }, changed && !isMobile());
    },
    syncBook(active) {
      syncBook(active);
      push();
      if (active) (isMobile() ? controlsButton : bookButton)?.focus();
    },
    destroy() {
      window.removeEventListener("popstate", onHistory, true);
    },
  };
}

function resizePanel(form: HTMLFormElement): void {
  const handle = form.querySelector<HTMLElement>("[data-site-style-resize]");
  if (!handle) return;
  const min = Number(handle.getAttribute("aria-valuemin"));
  const max = Number(handle.getAttribute("aria-valuemax"));
  let width = Number(handle.getAttribute("aria-valuenow"));
  let drag: { id: number; start: number; width: number } | undefined;
  const size = (next: number) => {
    width = Math.round(Math.min(max, Math.max(min, next)));
    handle.setAttribute("aria-valuenow", String(width));
    form.style.setProperty("--np-style-width", `${width}px`);
  };
  handle.addEventListener("pointerdown", (event) => {
    if (event.button !== 0) return;
    drag = { id: event.pointerId, start: event.clientX, width };
    handle.setPointerCapture(event.pointerId);
  });
  handle.addEventListener("pointermove", (event) => {
    if (drag?.id === event.pointerId) size(drag.width + event.clientX - drag.start);
  });
  handle.addEventListener("lostpointercapture", () => { drag = undefined; });
  handle.addEventListener("keydown", (event) => {
    const delta = event.shiftKey ? 40 : 10;
    const next = { ArrowLeft: width - delta, ArrowRight: width + delta, Home: min, End: max }[event.key];
    if (next === undefined) return;
    event.preventDefault();
    size(next);
  });
}
