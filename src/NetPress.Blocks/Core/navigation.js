// 渐进增强：脚本未运行时按钮保持 hidden，所有子项按普通嵌套列表可访问。
(() => {
  const runtime = Symbol.for("netpress.navigation");
  if (window[runtime]) return;
  window[runtime] = true;
  const menus = new Map();
  const initialized = new WeakSet();
  const overlays = new Map();
  let nextId = 0;
  const isOpen = (menu) => menu.click || menu.hover || menu.focus;
  const render = (menu) => {
    const open = menu.modal || isOpen(menu);
    menu.button.setAttribute("aria-expanded", String(open));
    menu.button.hidden = !!menu.modal && !menu.showToggleInModal;
    menu.list.hidden = !open;
    if (!open) {
      for (const child of menus.values()) {
        if (menu.list.contains(child.item)) close(child);
      }
    }
  };
  const close = (menu) => {
    menu.click = menu.hover = menu.focus = false;
    render(menu);
  };
  const initializeSubmenus = () => {
  for (const button of document.querySelectorAll(".np-navigation .np-navigation__toggle[hidden]")) {
    if (initialized.has(button)) continue;
    const item = button.parentElement;
    const list = button.nextElementSibling;
    if (!item.matches(".np-navigation-submenu") || !list?.matches(".np-navigation__submenu-list")) continue;
    initialized.add(button);
    const menu = { item, button, list, click: false, hover: false, focus: false };
    menus.set(item, menu);
    if (!list.id) {
      let id;
      do { id = `np-navigation-submenu-${++nextId}`; } while (document.getElementById(id));
      list.id = id;
    }
    button.setAttribute("aria-controls", list.id);
    button.addEventListener("click", () => {
      if (menu.modal) return;
      // 与 WP 一致：悬浮打开后首次点击固定展开，再次点击清除全部展开原因。
      button.focus({ preventScroll: true });
      if (menu.click || menu.focus) close(menu);
      else { menu.click = true; render(menu); }
    });
    item.addEventListener("pointerenter", (event) => {
      if (menu.modal || event.pointerType === "touch" || button.dataset.trigger === "click") return;
      menu.hover = true;
      render(menu);
    });
    item.addEventListener("pointerleave", (event) => {
      if (menu.modal || event.pointerType === "touch") return;
      menu.hover = false;
      render(menu);
    });
    item.addEventListener("focusin", (event) => {
      if (menu.modal) return;
      // 触发器只由点击（包括键盘原生激活）展开，子项中的焦点保持所在层展开。
      if (list.contains(event.target)) { menu.focus = true; render(menu); }
    });
    item.addEventListener("focusout", (event) => {
      if (menu.modal) return;
      if (event.relatedTarget instanceof Node && item.contains(event.relatedTarget)) return;
      menu.click = menu.focus = false;
      render(menu);
    });
    item.addEventListener("keydown", (event) => {
      if (menu.modal || event.key !== "Escape" || !isOpen(menu)) return;
      event.preventDefault();
      event.stopPropagation();
      // WP 仅处理点击展开且保留 hover；这里也允许键盘关闭悬浮展开的当前层。
      close(menu);
      button.focus({ preventScroll: true });
    });
    item.classList.add("np-navigation-submenu--interactive");
    render(menu);
    button.hidden = false;
  }
  };
  document.addEventListener("click", (event) => {
    if (!(event.target instanceof Node)) return;
    for (const menu of menus.values()) {
      if (!menu.modal && !menu.item.contains(event.target)) close(menu);
    }
  });
  // 仅支持原生模态对话框时增强；否则保留原位置的完整可导航列表。
  const mobile = window.matchMedia("(max-width: 599px)");
  const visible = (element) => !!element && !element.hidden && element.getClientRects().length > 0
    && getComputedStyle(element).visibility !== "hidden";
  const focusable = (container) => [...container.querySelectorAll("a[href],input:not([disabled]):not([type='hidden']),select:not([disabled]),textarea:not([disabled]),button:not([disabled]),[contenteditable],[tabindex]:not([tabindex^='-'])")]
    .filter((element) => (element.tabIndex >= 0 || (element.isContentEditable && !element.hasAttribute("tabindex")))
      && !element.matches(":disabled") && !element.closest("[inert],[aria-hidden='true']") && visible(element));
  const scrollLocks = new Set();
  let savedOverflow;
  const lockScroll = (dialog) => {
    if (scrollLocks.size === 0) {
      savedOverflow = [document.documentElement, document.body].map((element) => ({
        element, value: element.style.getPropertyValue("overflow"), priority: element.style.getPropertyPriority("overflow")
      }));
      for (const { element } of savedOverflow) element.style.setProperty("overflow", "hidden");
    }
    scrollLocks.add(dialog);
  };
  const unlockScroll = (dialog) => {
    scrollLocks.delete(dialog);
    if (scrollLocks.size || !savedOverflow) return;
    for (const { element, value, priority } of savedOverflow) {
      if (value) element.style.setProperty("overflow", value, priority);
      else element.style.removeProperty("overflow");
    }
    savedOverflow = undefined;
  };
  const initializeOverlays = () => {
  for (const nav of document.querySelectorAll(".np-navigation[data-np-overlay]")) {
    if (initialized.has(nav)) continue;
    if (!["mobile", "always"].includes(nav.dataset.npOverlay)) continue;
    const opener = nav.querySelector(":scope > .np-navigation__open[hidden]");
    const dialog = nav.querySelector(":scope > .np-navigation__dialog");
    const list = nav.querySelector(":scope > .np-navigation__list");
    const content = dialog?.querySelector(":scope > .np-navigation__overlay-content");
    const closers = dialog ? [...dialog.querySelectorAll("button.np-navigation__close,button.np-navigation__custom-close")] : [];
    if (!opener || !dialog || !list || !closers.length || typeof dialog.showModal !== "function") continue;
    initialized.add(nav);
    let active = false;
    let available = true;
    let previousMenus = [];
    // 标记原位置，关闭时移回同一个列表，保留作者顺序与链接状态。
    const home = document.createComment("导航列表原位置");
    list.before(home);
    if (!dialog.id) {
      let id;
      do { id = `np-navigation-dialog-${++nextId}`; } while (document.getElementById(id));
      dialog.id = id;
    }
    opener.setAttribute("aria-controls", dialog.id);
    opener.setAttribute("aria-expanded", "false");
    const update = () => {
      const overlay = available && (nav.dataset.npOverlay === "always" || mobile.matches);
      opener.hidden = !overlay;
      // 打开后跨越桌面断点也不关闭；自定义模板的背景列表始终隐藏。
      list.hidden = active ? !!content : overlay;
    };
    const restore = (returnFocus) => {
      if (!active) return;
      active = false;
      if (!content) home.after(list);
      for (const { menu, click, hover, focus } of previousMenus) {
        Object.assign(menu, { modal: false, click, hover, focus });
      }
      for (const { menu } of previousMenus) render(menu);
      previousMenus = [];
      opener.setAttribute("aria-expanded", "false");
      unlockScroll(dialog);
      update();
      if (returnFocus && opener.isConnected) (visible(opener) ? opener : focusable(list)[0])?.focus({ preventScroll: true });
    };
    const dismiss = (returnFocus = true) => {
      if (!active) return;
      dialog.close();
      restore(returnFocus);
    };
    opener.addEventListener("click", () => {
      if (active) return;
      // 覆盖层打开时，默认菜单和作者模板内的所有子菜单一并展开。
      previousMenus = [...menus.values()].filter((menu) => (content || list).contains(menu.item))
        .map((menu) => ({ menu, click: menu.click, hover: menu.hover, focus: menu.focus }));
      active = true;
      for (const { menu } of previousMenus) {
        menu.modal = true;
        menu.showToggleInModal = !!content || menu.button.dataset.trigger === "click";
        render(menu);
      }
      if (!content) dialog.append(list);
      update();
      try {
        dialog.showModal();
      } catch {
        // 浏览器拒绝增强时还原内联菜单，避免菜单不可达。
        available = false;
        restore(false);
        return;
      }
      opener.setAttribute("aria-expanded", "true");
      lockScroll(dialog);
      const first = content ? focusable(content)[0] : focusable(list).find((element) => element.matches("a[href]"));
      (first || focusable(dialog)[0] || dialog).focus({ preventScroll: true });
    });
    for (const closer of closers) closer.addEventListener("click", () => dismiss());
    dialog.addEventListener("click", (event) => {
      if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
      const link = event.target instanceof Element ? event.target.closest("a[href]") : null;
      if (!link || link.hasAttribute("download") || (link.target && link.target !== "_self")) return;
      const target = new URL(link.href, location.href);
      // 先解除模态限制，让浏览器正常跳到当前页面的锚点。
      if (target.hash && target.origin === location.origin && target.pathname === location.pathname && target.search === location.search)
        dismiss(false);
    });
    dialog.addEventListener("cancel", (event) => { event.preventDefault(); dismiss(); });
    dialog.addEventListener("close", () => {
      // 原生 close 事件异步触发；忽略上一次关闭后已重新打开的事件。
      if (!dialog.open) restore(true);
    });
    dialog.addEventListener("keydown", (event) => {
      if (event.key === "Escape") {
        event.preventDefault();
        event.stopPropagation();
        dismiss();
      } else if (event.key === "Tab") {
        const elements = focusable(dialog);
        if (!elements.length) { event.preventDefault(); dialog.focus(); return; }
        const index = elements.indexOf(document.activeElement);
        if (event.shiftKey && index <= 0) {
          event.preventDefault();
          elements.at(-1).focus();
        } else if (!event.shiftKey && (index === elements.length - 1 || index < 0)) {
          event.preventDefault();
          elements[0].focus();
        }
      }
    });
    mobile.addEventListener("change", update);
    overlays.set(nav, () => {
      if (dialog.open) dialog.close();
      restore(false);
      mobile.removeEventListener("change", update);
    });
    update();
  }
  };
  const refresh = () => {
    for (const [nav, dispose] of overlays) {
      if (nav.isConnected) continue;
      dispose(); overlays.delete(nav);
    }
    for (const [item] of menus) if (!item.isConnected) menus.delete(item);
    initializeSubmenus();
    initializeOverlays();
  };
  refresh();
  document.addEventListener("netpress:content-updated", refresh);
})();
