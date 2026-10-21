import "./admin.css";

/** 命令面板快捷键（Ctrl+K / ⌘K）。阶段 6 接到命令面板组件；现在只派发事件。 */
function bindCommandPalette(): void {
  document.addEventListener("keydown", (event) => {
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") {
      event.preventDefault();
      document.dispatchEvent(new CustomEvent("np:command-palette"));
    }
  });
}

bindCommandPalette();
