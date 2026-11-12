// 站内和分享片段共用父页协议，只有对应 iframe 可以调整自身高度或请求同源导航。
(() => {
  const key = Symbol.for("netpress.content-embed");
  if (window[key]) return;
  window[key] = true;
  const selector = "iframe.wp-embedded-content[data-secret]";
  const ready = frame => frame.contentWindow?.postMessage({ message: "ready", secret: frame.dataset.secret }, "*");
  const refresh = () => document.querySelectorAll(selector).forEach(ready);
  window.addEventListener("message", event => {
    const data = event.data;
    if (!data || typeof data !== "object" || typeof data.secret !== "string" || !/^[a-z0-9]+$/i.test(data.secret)) return;
    for (const frame of document.querySelectorAll(selector)) {
      if (data.secret !== frame.dataset.secret || event.source !== frame.contentWindow) continue;
      if (data.message === "height") {
        const height = Number.parseInt(data.value, 10);
        if (Number.isFinite(height)) {
          frame.height = String(Math.max(200, Math.min(1000, height)));
          const quote = frame.previousElementSibling;
          if (frame.dataset.npEmbedFallback === "true" && quote?.matches("blockquote.wp-embedded-content") &&
              quote.dataset.secret === data.secret) {
            frame.style.removeProperty("position");
            frame.style.removeProperty("visibility");
            quote.hidden = true;
          }
        }
      } else if (data.message === "link" && typeof data.value === "string" && document.activeElement === frame) {
        try {
          const source = new URL(frame.src, location.href);
          const target = new URL(data.value);
          if (/^https?:$/.test(target.protocol) && target.origin === source.origin && !target.username && !target.password) location.assign(target.href);
        } catch { /* 非地址消息不影响其它嵌入。 */ }
      }
    }
  });
  window.addEventListener("load", event => { if (event.target?.matches?.(selector)) ready(event.target); }, true);
  document.addEventListener("netpress:content-updated", refresh);
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", refresh, { once: true });
  else refresh();
})();
