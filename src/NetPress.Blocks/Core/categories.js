// 原生下拉选择延后处理，以便 Escape 关闭选择器时取消跳转。
(() => {
  if (document.documentElement.dataset.npCategoriesReady) return;
  document.documentElement.dataset.npCategoriesReady = "true";
  const pending = new WeakMap();
  const escape = new WeakSet();
  const selectOf = (event) => event.target instanceof HTMLSelectElement && event.target.matches(".np-categories-select,.np-archives-select") ? event.target : null;
  document.addEventListener("keyup", (event) => {
    const select = selectOf(event);
    if (!select) return;
    if (event.key === "Escape") escape.add(select);
    else escape.delete(select);
  });
  document.addEventListener("click", (event) => {
    const select = selectOf(event);
    if (select) escape.delete(select);
  });
  document.addEventListener("change", (event) => {
    const select = selectOf(event);
    if (!select) return;
    clearTimeout(pending.get(select));
    pending.set(select, setTimeout(() => {
      if (escape.has(select) || !select.isConnected || !select.value) return;
      const url = new URL(select.value, location.href);
      if (url.origin === location.origin && ["http:", "https:"].includes(url.protocol)) location.assign(url.href);
    }, 250));
  });
})();
