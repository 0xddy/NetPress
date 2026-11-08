interface StyleOutline {
  open(section: string): void;
  syncBook(active: boolean): void;
}

/** 在同一个表单里切换样式分面。URL 可直接打开，前进和后退保留当前草稿。 */
export function initStyleOutline(form: HTMLFormElement, navigate: (section: string, book: boolean) => void): StyleOutline | undefined {
  const route = form.dataset["siteStyleShell"];
  const field = form.querySelector<HTMLInputElement>('input[name="styleSection"]');
  const detailField = form.querySelector<HTMLInputElement>('input[name="styleDetail"]');
  const subheader = form.querySelector<HTMLElement>("[data-site-style-subheader]");
  const heading = form.querySelector<HTMLElement>("[data-site-style-title]");
  if (!route || !field || !subheader || !heading) return;

  const panels = [...form.querySelectorAll<HTMLElement>("[data-site-style-panel]")];
  const links = [...form.querySelectorAll<HTMLAnchorElement>("[data-site-style-link][data-style-label]")];
  const more = form.querySelector<HTMLDetailsElement>("[data-site-style-more]");
  const bookButton = form.querySelector<HTMLButtonElement>("[data-site-style-book]");
  const documentKey = crypto.getRandomValues(new Uint32Array(2)).join(":");
  let book = false;
  let detail = "";

  const address = () => new URL(location.href);
  const entry = () => ({ ...history.state, npStyleOutline: documentKey });
  const push = () => {
    const url = address();
    if (url.pathname !== route) return;
    if (field.value === "overview") url.searchParams.delete("section");
    else url.searchParams.set("section", field.value);
    if (detail) url.searchParams.set("detail", detail);
    else url.searchParams.delete("detail");
    if (book) url.searchParams.set("preview", "stylebook");
    else url.searchParams.delete("preview");
    if (url.href !== location.href) history.pushState(entry(), "", url);
  };
  const syncBook = (active: boolean) => {
    book = active;
    bookButton?.setAttribute("aria-pressed", String(active));
  };

  const setDetail = (next: unknown) => {
    detail = field.value === "typography" && typeof next === "string" &&
      /^(?:text|link|heading|caption|button|sizes(?:\/[a-z0-9][a-z0-9-]{0,63})?)$/.test(next) ? next : "";
    if (detailField) detailField.value = detail;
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
    if (focus) {
      const destination = section === "overview" ? links.find((item) => item.dataset["siteStyleLink"] === previous) : heading;
      destination?.focus({ preventScroll: true });
    }
    navigate(section, book);
    form.dispatchEvent(new CustomEvent("np:theme-style-detail-restore", { detail: { detail } }));
  };

  form.addEventListener("np:theme-style-detail", (event) => {
    if (field.value !== "typography" || !(event instanceof CustomEvent)) return;
    setDetail(event.detail?.detail);
    push();
  });

  form.addEventListener("click", (event) => {
    if (!(event.target instanceof Element)) return;
    const link = event.target.closest<HTMLAnchorElement>("a[data-site-style-link]");
    if (link && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey) {
      event.preventDefault();
      show(link.dataset["siteStyleLink"] ?? "overview", true, true);
    } else if (event.target.closest("[data-site-style-book]")) {
      syncBook(!book);
      form.classList.toggle("is-style-preview", book);
      push();
      navigate(field.value, book);
      if (book && window.matchMedia("(max-width: 782px)").matches) {
        form.querySelector<HTMLButtonElement>("[data-site-style-controls]")?.focus();
      }
    } else if (event.target.closest("[data-site-style-preview]")) {
      form.classList.add("is-style-preview");
      form.querySelector<HTMLButtonElement>("[data-site-style-controls]")?.focus();
    } else if (event.target.closest("[data-site-style-controls]")) {
      form.classList.remove("is-style-preview");
      form.querySelector<HTMLButtonElement>("[data-site-style-preview]")?.focus();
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

  const restoreAddress = () => {
    const url = address();
    if (url.pathname !== route) return;
    const active = url.searchParams.get("preview") === "stylebook";
    syncBook(active);
    form.classList.toggle("is-style-preview", active);
    show(url.searchParams.get("section") ?? "overview", false, false, url.searchParams.get("detail") ?? "");
  };
  // 同文档分面由此处还原，避免 Blazor 增强导航用服务端表单值覆盖草稿。
  const onHistory = (event: PopStateEvent) => {
    if (!form.isConnected) {
      window.removeEventListener("popstate", onHistory, true);
      return;
    }
    if (location.pathname !== route || event.state?.npStyleOutline !== documentKey) return;
    event.stopImmediatePropagation();
    restoreAddress();
  };
  history.replaceState(entry(), "", location.href);
  window.addEventListener("popstate", onHistory, true);
  restoreAddress();
  resizePanel(form);

  return {
    open(section) {
      form.classList.remove("is-style-preview");
      show(section, true, true);
    },
    syncBook(active) {
      syncBook(active);
      push();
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
