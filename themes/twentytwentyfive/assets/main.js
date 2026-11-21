(() => {
  const root = document.documentElement;
  // 已聚焦的正文再次被点按时，浏览器可能保留 :focus-visible。
  document.addEventListener("pointerdown", () => {
    root.setAttribute("data-np-pointer-focus", "");
  }, { capture: true, passive: true });
  document.addEventListener("keydown", () => {
    root.removeAttribute("data-np-pointer-focus");
  }, { capture: true });
})();
