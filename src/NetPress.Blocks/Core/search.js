// 委托事件兼容同页多个搜索表单；展开后的按钮才提交。
(() => {
  if (document.documentElement.dataset.npSearchReady) return;
  document.documentElement.dataset.npSearchReady = "true";
  const rootOf = (event) => event.target instanceof Element ? event.target.closest("[data-np-expandable-search]") : null;
  const setOpen = (root, open) => {
    const input = root.querySelector(".wp-block-search__input");
    const button = root.querySelector(".wp-block-search__button");
    if (!input || !button) return;
    if (!open && !root.classList.contains("wp-block-search__searchfield-hidden")) input.value = input.defaultValue;
    root.classList.toggle("wp-block-search__searchfield-hidden", !open);
    input.setAttribute("aria-hidden", String(!open));
    input.tabIndex = open ? 0 : -1;
    button.type = open ? "submit" : "button";
    button.setAttribute("aria-expanded", String(open));
    button.setAttribute("aria-label", open ? root.dataset.npSearchSubmit : root.dataset.npSearchExpand);
    if (open) button.removeAttribute("aria-controls");
    else button.setAttribute("aria-controls", input.id);
  };
  document.addEventListener("click", (event) => {
    const root = rootOf(event);
    if (!root || !event.target.closest(".wp-block-search__button") || !root.classList.contains("wp-block-search__searchfield-hidden")) return;
    event.preventDefault();
    setOpen(root, true);
    root.querySelector(".wp-block-search__input").focus();
  });
  document.addEventListener("keydown", (event) => {
    const root = rootOf(event);
    if (root && event.key === "Escape") {
      setOpen(root, false);
      root.querySelector(".wp-block-search__button").focus();
    }
  });
  document.addEventListener("focusout", (event) => {
    const root = rootOf(event);
    if (root && !root.contains(event.relatedTarget) && event.target !== document.activeElement) setOpen(root, false);
  });
})();
