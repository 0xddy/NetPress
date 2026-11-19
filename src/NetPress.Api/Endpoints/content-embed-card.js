(() => {
  const card = document.querySelector(".wp-embed");
  const dialog = document.getElementById("embed-sharing");
  const opener = card.querySelector(".wp-embed-share-dialog-open");
  const closer = dialog.querySelector(".wp-embed-share-dialog-close");
  const tabs = [...dialog.querySelectorAll('[role="tab"]')];
  const selectedTab = () => tabs.find(tab => tab.getAttribute("aria-selected") === "true");

  const selectTab = selected => {
    for (const tab of tabs) {
      const active = tab === selected;
      tab.tabIndex = active ? 0 : -1;
      tab.setAttribute("aria-selected", String(active));
      document.getElementById(tab.getAttribute("aria-controls")).hidden = !active;
    }
    selected.focus();
  };

  opener.hidden = false;
  opener.addEventListener("click", () => {
    card.inert = true;
    dialog.inert = false;
    dialog.setAttribute("aria-hidden", "false");
    opener.setAttribute("aria-expanded", "true");
    selectedTab().focus();
  });

  const close = () => {
    dialog.inert = true;
    dialog.setAttribute("aria-hidden", "true");
    card.inert = false;
    opener.setAttribute("aria-expanded", "false");
    opener.focus();
  };

  closer.addEventListener("click", close);
  for (const tab of tabs) tab.addEventListener("click", () => selectTab(tab));
  for (const input of dialog.querySelectorAll(".wp-embed-share-input")) {
    input.addEventListener("click", () => input.select());
  }

  dialog.addEventListener("keydown", event => {
    if (event.key === "Escape") {
      event.preventDefault();
      close();
    } else if (event.key === "Tab") {
      const first = selectedTab();
      if (event.shiftKey && event.target === first) {
        event.preventDefault();
        closer.focus();
      } else if (!event.shiftKey && event.target === closer) {
        event.preventDefault();
        first.focus();
      }
    } else if ((event.key === "ArrowLeft" || event.key === "ArrowRight") && tabs.includes(event.target)) {
      event.preventDefault();
      const step = (event.key === "ArrowRight") !== (document.dir === "rtl") ? 1 : -1;
      const next = tabs[tabs.indexOf(event.target) + step];
      if (next) selectTab(next);
    }
  });

  const secret = new URLSearchParams(location.hash.replace(/^#\??/, "")).get("secret");
  if (window.parent === window || !secret || !/^[a-z0-9]+$/i.test(secret)) return;

  const send = (message, value) => parent.postMessage({ secret, message, value }, "*");
  const resize = () => send("height", Math.ceil(card.getBoundingClientRect().height));
  window.addEventListener("message", event => {
    if (event.source === parent && event.data?.secret === secret && event.data.message === "ready") resize();
  });
  card.addEventListener("click", event => {
    const link = event.target.closest?.("a[href]");
    if (!link) return;
    event.preventDefault();
    if (!event.isTrusted) return;
    const target = new URL(link.href);
    if (target.origin === location.origin && /^https?:$/.test(target.protocol)) send("link", target.href);
  });
  new ResizeObserver(resize).observe(card);
  window.addEventListener("load", resize);
  resize();
})();
