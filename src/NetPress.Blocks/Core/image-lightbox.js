// 原生 dialog 提供模态与背景惰性；每张独立图片只打开自己的原件。
(() => {
  const runtime = Symbol.for("netpress.image-lightbox");
  if (window[runtime]) return;
  window[runtime] = true;
  let activeDialog;
  let activeSource;
  const motion = window.matchMedia("(prefers-reduced-motion: reduce)");
  const triggers = new Set();
  const groups = new Map();
  const format = (pattern, ...values) => pattern.replace(/\{(\d+)\}/g, (_, index) => values[index]);
  const icon = (size, drawing) => {
    const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    svg.setAttribute("viewBox", "0 0 24 24");
    svg.setAttribute("width", size);
    svg.setAttribute("height", size);
    svg.setAttribute("aria-hidden", "true");
    svg.setAttribute("focusable", "false");
    const path = document.createElementNS(svg.namespaceURI, "path");
    path.setAttribute("d", drawing);
    svg.append(path);
    return svg;
  };
  const positionTrigger = (trigger) => {
    const image = trigger.parentElement.querySelector(":scope > img");
    if (!image) return;
    const figure = trigger.parentElement.getBoundingClientRect();
    const bounds = image.getBoundingClientRect();
    trigger.style.top = `${bounds.top - figure.top + 16}px`;
    trigger.style.left = `${bounds.right - figure.left - 36}px`;
  };
  const observer = new ResizeObserver(() => triggers.forEach(positionTrigger));
  const refresh = () => {
  for (const trigger of triggers) {
    if (trigger.isConnected) continue;
    const image = trigger.parentElement?.querySelector(":scope > img");
    if (image) observer.unobserve(image);
    if (trigger.parentElement) observer.unobserve(trigger.parentElement);
    triggers.delete(trigger);
  }
  for (const trigger of document.querySelectorAll("figure.np-image > button.np-image__enlarge")) {
    if (triggers.has(trigger)) continue;
    const image = trigger.parentElement.querySelector(":scope > img");
    if (!image) continue;
    triggers.add(trigger);
    image.addEventListener("load", () => positionTrigger(trigger));
    observer.observe(image);
    observer.observe(trigger.parentElement);
    positionTrigger(trigger);
  }
  groups.clear();
  for (const trigger of triggers) {
    const gallery = trigger.closest("figure[data-np-gallery-nav]");
    if (!gallery) continue;
    if (!groups.has(gallery)) groups.set(gallery, []);
    groups.get(gallery).push(trigger);
  }
  for (const [gallery, buttons] of groups) {
    buttons.forEach((button, index) => button.setAttribute("aria-label", format(gallery.dataset.enlargeLabel, index + 1, buttons.length)));
  }
  if (activeDialog && !activeSource?.isConnected) activeDialog.close();
  };
  refresh();
  document.addEventListener("netpress:content-updated", refresh);

  document.addEventListener("click", (event) => {
    if (!(event.target instanceof Element)) return;
    const trigger = event.target.closest("button.np-image__enlarge");
    const source = trigger || (event.target.matches("figure.np-image > img") && event.target.parentElement.querySelector(":scope > button.np-image__enlarge"));
    if (!source || activeDialog || !source.dataset.fullSrc) return;
    let original = source.parentElement.querySelector(":scope > img");
    if (!original) return;
    const gallery = source.closest("figure[data-np-gallery-nav]");
    const slides = groups.get(gallery) || [];
    let current = slides.indexOf(source);
    const mode = gallery?.dataset.npGalleryNav ?? "icon";
    const showText = mode !== "icon";
    const showIcon = mode !== "text";
    const dialog = document.createElement("dialog");
    activeDialog = dialog;
    activeSource = source;
    dialog.className = "np-image-lightbox";
    dialog.dataset.galleryControls = mode;
    dialog.tabIndex = -1;
    const image = document.createElement("img");
    image.className = "np-image-lightbox__image";
    image.alt = original.alt;
    image.src = source.dataset.fullSrc;
    image.decoding = "async";
    const originalStyle = getComputedStyle(original);
    image.style.borderRadius = originalStyle.borderRadius;
    image.style.filter = originalStyle.filter;
    const close = document.createElement("button");
    close.className = "np-image-lightbox__close";
    close.type = "button";
    if (showIcon) close.append(icon("20", "m13.06 12 6.47-6.47-1.06-1.06L12 10.94 5.53 4.47 4.47 5.53 10.94 12l-6.47 6.47 1.06 1.06L12 13.06l6.47 6.47 1.06-1.06L13.06 12Z"));
    if (showText) close.append(source.dataset.closeLabel);
    else close.setAttribute("aria-label", source.dataset.closeLabel);
    const status = document.createElement("div");
    status.className = "screen-reader-text";
    status.setAttribute("aria-live", "polite");
    status.setAttribute("aria-atomic", "true");
    dialog.append(close, image, status);
    const controls = [close];
    const updateLabel = () => {
      let label = source.dataset.dialogLabel;
      if (current >= 0) {
        label = original.alt
          ? format(gallery.dataset.enlargedAltLabel, current + 1, slides.length, original.alt)
          : format(gallery.dataset.enlargedLabel, current + 1, slides.length);
      }
      dialog.setAttribute("aria-label", label);
      status.textContent = label;
    };
    updateLabel();
    const navigate = (direction) => {
      if (closing || slides.length < 2) return;
      animation?.cancel();
      original.classList.remove("np-image__lightbox-source");
      current = (current + direction + slides.length) % slides.length;
      const selected = slides[current];
      const nextImage = selected.isConnected && selected.parentElement.querySelector(":scope > img");
      if (!nextImage) {
        dialog.close();
        return;
      }
      original = nextImage;
      activeSource = selected;
      image.alt = original.alt;
      image.src = selected.dataset.fullSrc;
      const style = getComputedStyle(original);
      image.style.borderRadius = style.borderRadius;
      image.style.filter = style.filter;
      if (!motion.matches) original.classList.add("np-image__lightbox-source");
      updateLabel();
      layout();
    };
    if (slides.length > 1) {
      for (const [step, name, label] of [[-1, "prev", gallery.dataset.previousLabel], [1, "next", gallery.dataset.nextLabel]]) {
        const button = document.createElement("button");
        button.type = "button";
        button.className = "np-image-lightbox__nav is-" + name;
        if (showIcon) button.append(icon("28", step < 0 ? "M14.6 7l-1.2-1L8 12l5.4 6 1.2-1-4.6-5z" : "M10.6 6L9.4 7l4.6 5-4.6 5 1.2 1 5.4-6z"));
        if (showText) button.append(label);
        else button.setAttribute("aria-label", label);
        button.addEventListener("click", () => navigate(step));
        controls.push(button);
        dialog.append(button);
      }
    }

    const root = document.documentElement;
    const scrollX = window.scrollX;
    const scrollY = window.scrollY;
    const overflow = root.style.getPropertyValue("overflow");
    const overflowPriority = root.style.getPropertyPriority("overflow");
    const padding = root.style.getPropertyValue("padding-right");
    const paddingPriority = root.style.getPropertyPriority("padding-right");
    const scrollbar = window.innerWidth - root.clientWidth;
    if (scrollbar > 0 && !getComputedStyle(root).scrollbarGutter.includes("stable"))
      root.style.setProperty("padding-right", `${parseFloat(getComputedStyle(root).paddingRight) + scrollbar}px`);
    root.style.setProperty("overflow", "hidden");
    document.body.append(dialog);
    dialog.showModal();
    dialog.focus({ preventScroll: true });

    let closing = false;
    let animation;
    const layout = () => {
      const width = image.naturalWidth || original.naturalWidth || original.width || 1;
      const height = image.naturalHeight || original.naturalHeight || original.height || 1;
      const horizontalPadding = window.innerWidth > 480 ? 80 : 0;
      const verticalPadding = window.innerWidth > 960 ? 80 : 160;
      const scale = Math.min(1, Math.max(1, dialog.clientWidth - horizontalPadding) / width,
        Math.max(1, dialog.clientHeight - verticalPadding) / height);
      image.style.width = `${width * scale}px`;
      image.style.height = `${height * scale}px`;
    };
    const sourceTransform = () => {
      const from = original.getBoundingClientRect();
      const to = image.getBoundingClientRect();
      return `translate(${from.left + from.width / 2 - to.left - to.width / 2}px, ${from.top + from.height / 2 - to.top - to.height / 2}px) scale(${from.width / to.width}, ${from.height / to.height})`;
    };
    const resize = () => { animation?.cancel(); layout(); };
    image.addEventListener("load", () => { if (!closing) layout(); });
    window.addEventListener("resize", resize);
    layout();
    if (!motion.matches) {
      animation = image.animate([{ transform: sourceTransform() }, { transform: "none" }], { duration: 400, easing: "ease" });
      original.classList.add("np-image__lightbox-source");
    }

    const requestClose = () => {
      if (closing) return;
      closing = true;
      animation?.cancel();
      dialog.classList.add("is-closing");
      if (motion.matches) dialog.close();
      else {
        animation = image.animate([{ transform: "none" }, { transform: sourceTransform() }], { duration: 400, easing: "ease", fill: "forwards" });
        animation.finished.then(() => dialog.close(), () => dialog.close());
      }
    };
    close.addEventListener("click", requestClose);
    dialog.addEventListener("click", (click) => { if (!controls.some(button => button.contains(click.target))) requestClose(); });
    dialog.addEventListener("cancel", (cancel) => { cancel.preventDefault(); requestClose(); });
    dialog.addEventListener("keydown", (key) => {
      if (key.key === "Tab") {
        key.preventDefault();
        const index = controls.indexOf(document.activeElement);
        const next = index < 0 ? (key.shiftKey ? controls.length - 1 : 0)
          : (index + (key.shiftKey ? -1 : 1) + controls.length) % controls.length;
        controls[next].focus();
      } else if (slides.length > 1 && (key.key === "ArrowLeft" || key.key === "ArrowRight")) {
        key.preventDefault();
        navigate(key.key === "ArrowLeft" ? -1 : 1);
      }
    });
    if (slides.length > 1) {
      let swipe;
      dialog.addEventListener("touchstart", event => {
        const touch = event.touches.length === 1 ? event.touches[0] : null;
        swipe = touch ? { id: touch.identifier, x: touch.clientX, y: touch.clientY, time: event.timeStamp } : null;
      }, { passive: true });
      dialog.addEventListener("touchmove", event => event.preventDefault(), { passive: false });
      dialog.addEventListener("touchcancel", () => { swipe = null; }, { passive: true });
      dialog.addEventListener("touchend", event => {
        const start = swipe;
        swipe = null;
        if (!start || closing) return;
        const end = Array.from(event.changedTouches).find(touch => touch.identifier === start.id);
        if (!end) return;
        const x = end.clientX - start.x;
        const y = end.clientY - start.y;
        if (Math.abs(x) > 50 && Math.abs(x) > Math.abs(y) * 1.5 && event.timeStamp - start.time < 800) {
          event.preventDefault();
          navigate(x < 0 ? 1 : -1);
        }
      }, { passive: false });
    }
    dialog.addEventListener("close", () => {
      window.removeEventListener("resize", resize);
      original.classList.remove("np-image__lightbox-source");
      if (overflow) root.style.setProperty("overflow", overflow, overflowPriority);
      else root.style.removeProperty("overflow");
      if (padding) root.style.setProperty("padding-right", padding, paddingPriority);
      else root.style.removeProperty("padding-right");
      dialog.remove();
      const focus = activeSource?.isConnected ? activeSource : source;
      activeDialog = null;
      activeSource = null;
      if (focus.isConnected) {
        focus.focus({ preventScroll: true });
        window.scrollTo({ left: scrollX, top: scrollY, behavior: "instant" });
      }
    }, { once: true });
  });
})();
