// 渐进增强：脚本未运行时按钮保持 hidden，所有子项按普通嵌套列表可访问。
(() => {
  const menus = new Map();
  let nextId = 0;
  const isOpen = (menu) => menu.click || menu.hover || menu.focus;
  const render = (menu) => {
    const open = isOpen(menu);
    menu.button.setAttribute("aria-expanded", String(open));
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
  for (const button of document.querySelectorAll(".np-navigation .np-navigation__toggle[hidden]")) {
    const item = button.parentElement;
    const list = button.nextElementSibling;
    if (!item.matches(".np-navigation-submenu") || !list?.matches(".np-navigation__submenu-list")) continue;
    const menu = { item, button, list, click: false, hover: false, focus: false };
    menus.set(item, menu);
    if (!list.id) {
      let id;
      do { id = `np-navigation-submenu-${++nextId}`; } while (document.getElementById(id));
      list.id = id;
    }
    button.setAttribute("aria-controls", list.id);
    button.addEventListener("click", () => {
      // 与 WP 一致：悬浮打开后首次点击固定展开，再次点击清除全部展开原因。
      button.focus({ preventScroll: true });
      if (menu.click || menu.focus) close(menu);
      else { menu.click = true; render(menu); }
    });
    item.addEventListener("pointerenter", (event) => {
      if (event.pointerType === "touch") return;
      menu.hover = true;
      render(menu);
    });
    item.addEventListener("pointerleave", (event) => {
      if (event.pointerType === "touch") return;
      menu.hover = false;
      render(menu);
    });
    item.addEventListener("focusin", (event) => {
      // 触发器只由点击（包括键盘原生激活）展开，子项中的焦点保持所在层展开。
      if (list.contains(event.target)) { menu.focus = true; render(menu); }
    });
    item.addEventListener("focusout", (event) => {
      if (event.relatedTarget instanceof Node && item.contains(event.relatedTarget)) return;
      menu.click = menu.focus = false;
      render(menu);
    });
    item.addEventListener("keydown", (event) => {
      if (event.key !== "Escape" || !isOpen(menu)) return;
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
  document.addEventListener("click", (event) => {
    if (!(event.target instanceof Node)) return;
    for (const menu of menus.values()) {
      if (!menu.item.contains(event.target)) close(menu);
    }
  });
})();
