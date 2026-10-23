function t() {
  document.addEventListener("keydown", (e) => {
    (e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k" && (e.preventDefault(), document.dispatchEvent(new CustomEvent("np:command-palette")));
  });
}
t();
//# sourceMappingURL=admin.js.map
