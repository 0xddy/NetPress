/** 文本适应的测量和访客生命周期；编辑器通过同一测量器生成临时装饰。 */
(() => {
  const key = Symbol.for("netpress.fit-text");
  if (window[key]) return;

  /** 测量时保留显式换行和空白，避免自动折行把过大的字号误判为适合容器。 */
  function measure(element, apply) {
    const whiteSpace = element.style.getPropertyValue("white-space");
    const priority = element.style.getPropertyPriority("white-space");
    try {
      element.style.setProperty("white-space", "pre", "important");
      return measureContent(element, apply);
    } finally {
      if (whiteSpace) element.style.setProperty("white-space", whiteSpace, priority);
      else element.style.removeProperty("white-space");
    }
  }

  /** 按文本范围、溢出及 flex 父容器约束，寻找 0–2400 的整数字号。 */
  function measureContent(element, apply) {
    const view = element.ownerDocument.defaultView;
    if (!view || !element.isConnected) return 0;
    apply(0);
    const overflowing = element.scrollHeight > element.clientHeight;
    const style = view.getComputedStyle(element);
    let left = parseFloat(style.paddingLeft) || 0;
    let right = parseFloat(style.paddingRight) || 0;
    let reference = element;
    const parent = element.parentElement;
    if (parent) {
      const parentStyle = view.getComputedStyle(parent);
      if (parentStyle.display === "flex") {
        reference = parent;
        left += parseFloat(parentStyle.paddingLeft) || 0;
        right += parseFloat(parentStyle.paddingRight) || 0;
      }
    }
    const range = element.ownerDocument.createRange();
    range.selectNodeContents(element);
    let height = reference.clientHeight;
    let low = 0,
      high = 2400,
      best = 0;
    try {
      while (low <= high) {
        const size = Math.floor((low + high) / 2);
        apply(size);
        const fitsWidth =
          element.scrollWidth <= reference.clientWidth &&
          range.getBoundingClientRect().width <=
            reference.clientWidth - left - right;
        const fitsHeight =
          overflowing ||
          element.scrollHeight <= reference.clientHeight ||
          element.scrollHeight <= height;
        height = Math.max(height, reference.clientHeight);
        if (fitsWidth && fitsHeight) {
          best = size;
          low = size + 1;
        } else high = size - 1;
      }
    } finally {
      range.detach();
    }
    apply(best);
    return best;
  }

  // 仅供同页编辑器内部使用；不增加插件 SDK 的公开 API。
  window[key] = { measure };
  const active = new Map();
  let pending = false;
  const frame = (callback) =>
    window.requestAnimationFrame
      ? window.requestAnimationFrame(callback)
      : window.setTimeout(callback, 0);
  const editor = (element) => element.closest(".ProseMirror") !== null;
  function update(entry) {
    if (entry.pending) return;
    entry.pending = true;
    frame(() => {
      entry.pending = false;
      if (
        !entry.element.isConnected ||
        !entry.element.classList.contains("has-fit-text") ||
        editor(entry.element)
      )
        return;
      if (!entry.element.getClientRects().length) return;
      measure(entry.element, (size) => {
        entry.element.style.fontSize = size ? `${size}px` : "";
      });
    });
  }
  function scan() {
    pending = false;
    for (const [element, entry] of active) {
      if (
        element.isConnected &&
        element.classList.contains("has-fit-text") &&
        !editor(element)
      )
        continue;
      entry.observer?.disconnect();
      if (entry.original)
        element.style.setProperty("font-size", entry.original, entry.priority);
      else element.style.removeProperty("font-size");
      active.delete(element);
    }
    for (const element of document.querySelectorAll(".has-fit-text")) {
      if (editor(element)) continue;
      let entry = active.get(element);
      if (!entry) {
        entry = {
          element,
          parent: null,
          observer: null,
          pending: false,
          original: element.style.getPropertyValue("font-size"),
          priority: element.style.getPropertyPriority("font-size"),
        };
        if (window.ResizeObserver)
          entry.observer = new window.ResizeObserver(() => update(entry));
        active.set(element, entry);
      }
      if (entry.parent !== element.parentElement) {
        entry.observer?.disconnect();
        entry.parent = element.parentElement;
        entry.observer?.observe(element);
        if (entry.parent) entry.observer?.observe(entry.parent);
      }
      update(entry);
    }
  }
  const observer = new MutationObserver((records) => {
    if (
      pending ||
      records.every((record) => {
        const target =
          record.target.nodeType === 1
            ? record.target
            : record.target.parentElement;
        return target && editor(target);
      })
    )
      return;
    pending = true;
    frame(scan);
  });
  observer.observe(document, {
    subtree: true,
    childList: true,
    characterData: true,
    attributes: true,
    attributeFilter: ["class"],
  });
  if (document.readyState === "loading")
    document.addEventListener("DOMContentLoaded", scan, { once: true });
  else scan();
})();
