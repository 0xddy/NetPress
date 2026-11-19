// 沿原生 core/file 的浏览器检测，能力不足时保留下载及文件名链接。
(() => {
  const key = Symbol.for("netpress.file-preview");
  if (window[key]) return;
  window[key] = true;
  const supportsPdf = () => {
    const browser = window.navigator;
    if (browser.pdfViewerEnabled) return true;
    if (browser.userAgent.includes("Mobi") || browser.userAgent.includes("Android") ||
      (browser.userAgent.includes("Macintosh") && browser.maxTouchPoints > 2)) return false;
    if ("ActiveXObject" in window) {
      for (const type of ["AcroPDF.PDF", "PDF.PdfCtrl"]) {
        try { if (new window.ActiveXObject(type)) return true; } catch { /* 继续检查另一个阅读器。 */ }
      }
      return false;
    }
    return true;
  };
  const refresh = () => {
    const hidden = !supportsPdf();
    document.querySelectorAll(".wp-block-file__embed[data-np-file-preview]").forEach(preview => { preview.hidden = hidden; });
  };
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", refresh, { once: true });
  else refresh();
  window.addEventListener("netpress:content-updated", refresh);
})();
