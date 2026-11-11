// 访客操作只改变当前容器的呈现；原生保存的默认打开项和活动标签保持不变。
(() => {
  const key = Symbol.for("netpress.finite-blocks");
  if (window[key]) return;
  window[key] = true;
  const rootTabs = "[data-np-tabs]";
  const tabButtons = root => Array.from(root.querySelectorAll('.wp-block-tab-list [role="tab"]')).filter(button => button.closest(rootTabs) === root);
  const tabPanels = root => Array.from(root.querySelectorAll('.wp-block-tab-panel')).filter(panel => panel.closest(rootTabs) === root);
  const activate = (root, value) => {
    const buttons = tabButtons(root);
    if (!buttons.length) { tabPanels(root).forEach(panel => panel.hidden = false); return; }
    const index = Math.max(0, Math.min(buttons.length - 1, value));
    const selected = buttons[index];
    buttons.forEach((button, position) => { button.setAttribute("aria-selected", String(position === index)); button.tabIndex = position === index ? 0 : -1; });
    tabPanels(root).forEach(panel => panel.hidden = panel.id !== selected.getAttribute("aria-controls"));
    root.dataset.npActiveTab = String(index);
  };
  const setItemOpen = (item, opened) => {
    const heading = Array.from(item.children).find(child => child.classList.contains("wp-block-accordion-heading"));
    const button = heading?.querySelector(".wp-block-accordion-heading__toggle");
    const panel = Array.from(item.children).find(child => child.classList.contains("wp-block-accordion-panel"));
    if (!button || !panel) return;
    button.setAttribute("aria-expanded", String(opened));
    item.classList.toggle("is-open", opened);
    if (opened) panel.removeAttribute("hidden"); else panel.setAttribute("hidden", "until-found");
  };
  const openItem = (item, opened) => {
    setItemOpen(item, opened);
    const root = item.closest(".wp-block-accordion");
    if (root?.dataset.npAccordionAutoclose === "true") {
      for (const other of root.querySelectorAll(".wp-block-accordion-item.is-open"))
        if (other !== item && other.closest(".wp-block-accordion") === root) setItemOpen(other, false);
    }
  };
  const reveal = target => {
    let opened;
    let child;
    for (let element = target; element; child = element, element = element.parentElement) {
      if (element.classList?.contains("wp-block-accordion-panel")) {
        const item = element.parentElement;
        if (item?.classList.contains("wp-block-accordion-item")) {
          if (element.hidden) opened ??= "disclosure";
          openItem(item, true);
        }
      } else if (element.matches?.(".wp-block-tab-panel[hidden]")) {
        const root = element.closest(rootTabs);
        const index = root ? tabButtons(root).findIndex(button => button.getAttribute("aria-controls") === element.id) : -1;
        if (index >= 0) { activate(root, index); opened = "tab"; }
      } else if (element.matches?.("details.wp-block-details:not([open])") && child && child !== element.querySelector(":scope > summary")) {
        element.open = true;
        opened ??= "disclosure";
      }
    }
    return opened;
  };
  const hashTarget = () => {
    if (location.hash.length <= 1) return;
    let id;
    try { id = decodeURIComponent(location.hash.slice(1)); } catch { return; }
    return document.getElementById(id);
  };
  const hash = () => {
    const target = hashTarget();
    const opened = target && reveal(target);
    if (!opened) return;
    const smooth = opened === "tab" && !window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    target.scrollIntoView({ behavior: smooth ? "smooth" : "instant" });
  };
  document.addEventListener("click", event => {
    const toggle = event.target.closest?.(".wp-block-accordion-heading__toggle");
    if (toggle) {
      const item = toggle.closest(".wp-block-accordion-item");
      if (item) { event.preventDefault(); openItem(item, toggle.getAttribute("aria-expanded") !== "true"); }
      return;
    }
    const tab = event.target.closest?.('.wp-block-tab-list [role="tab"]');
    const root = tab?.closest(rootTabs);
    if (root) { event.preventDefault(); activate(root, tabButtons(root).indexOf(tab)); return; }
    if (event.defaultPrevented || event.button !== 0 || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
    // 重复访问同一片段没有 hashchange。先揭开目标，让浏览器完成默认的链接导航。
    const link = event.target.closest?.("a[href]:not([download])");
    if (link?.hash && link.href === location.href && (!link.target || link.target === "_self")) {
      const target = hashTarget();
      if (target) reveal(target);
    }
  });
  document.addEventListener("keydown", event => {
    const tab = event.target.closest?.('.wp-block-tab-list [role="tab"]');
    const root = tab?.closest(rootTabs);
    const heading = event.target.closest?.(".wp-block-accordion-heading__toggle");
    let buttons;
    let current;
    let delta;
    if (root) {
      buttons = tabButtons(root); current = buttons.indexOf(tab);
      const direction = getComputedStyle(tab.closest(".wp-block-tab-list")).direction === "rtl" ? -1 : 1;
      delta = event.key === "ArrowRight" ? direction : event.key === "ArrowLeft" ? -direction : 0;
    } else if (heading) {
      const accordion = heading.closest(".wp-block-accordion");
      if (!accordion) return;
      buttons = Array.from(accordion.querySelectorAll(".wp-block-accordion-heading__toggle")).filter(button => button.closest(".wp-block-accordion") === accordion);
      current = buttons.indexOf(heading);
      delta = event.key === "ArrowDown" ? 1 : event.key === "ArrowUp" ? -1 : 0;
    } else return;
    if (!buttons.length || current < 0 || (!delta && event.key !== "Home" && event.key !== "End")) return;
    event.preventDefault();
    const index = event.key === "Home" ? 0 : event.key === "End" ? buttons.length - 1 : (current + delta + buttons.length) % buttons.length;
    buttons[index].focus();
  });
  document.addEventListener("beforematch", event => reveal(event.target), true);
  const refresh = () => { document.querySelectorAll(rootTabs).forEach(root => activate(root, Number.parseInt(root.dataset.npActiveTab, 10) || 0)); hash(); };
  window.addEventListener("hashchange", hash);
  document.addEventListener("netpress:content-updated", refresh);
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", refresh, { once: true }); else refresh();
})();
