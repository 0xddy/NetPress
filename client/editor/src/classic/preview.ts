/** 从惰性解析树重建展示白名单；原始 HTML 始终只保存在文档属性中。 */
export function classicPreview(html: string): HTMLDivElement {
  const box = document.createElement("div");
  box.className = "npc-safe-preview";
  box.contentEditable = "false";
  const parsed = document.createElement("template");
  parsed.innerHTML = html;
  const allowed = new Set(
    "p h1 h2 h3 h4 h5 h6 blockquote pre code strong b em i del s ins u sub sup ul ol li hr br img a table thead tbody tfoot tr th td caption figure figcaption div span dl dt dd details summary".split(
      " ",
    ),
  );
  const excluded = new Set(
    "script style link meta base iframe object embed form input button textarea select svg math template noscript".split(
      " ",
    ),
  );
  const copy = (source: Node, target: Node): void => {
    if (source.nodeType === Node.TEXT_NODE) {
      target.appendChild(document.createTextNode(source.textContent ?? ""));
      return;
    }
    if (!(source instanceof HTMLElement)) return;
    const name = source.tagName.toLowerCase();
    if (excluded.has(name)) return;
    if (!allowed.has(name)) {
      for (const child of [...source.childNodes]) copy(child, target);
      return;
    }
    const clean = document.createElement(name);
    // 图片只接受网络地址；链接仅显示文字，既不激活 URL，也不抢画布焦点。
    if (name === "img") {
      const src = source.getAttribute("src") ?? "";
      try {
        const url = new URL(src, document.baseURI);
        if (src && (url.protocol === "http:" || url.protocol === "https:")) {
          clean.setAttribute("src", url.href);
          clean.setAttribute("referrerpolicy", "no-referrer");
        }
      } catch {
        /* 无效旧地址只显示替代文字。 */
      }
      clean.setAttribute("alt", source.getAttribute("alt") ?? "");
      for (const key of ["width", "height"]) {
        const value = Number(source.getAttribute(key));
        if (value > 0 && value <= 4096) clean.setAttribute(key, String(value));
      }
    }
    if (name === "ol" && /^\d+$/.test(source.getAttribute("start") ?? ""))
      clean.setAttribute("start", source.getAttribute("start")!);
    if (name === "td" || name === "th") {
      for (const key of ["colspan", "rowspan"]) {
        const value = Number(source.getAttribute(key));
        if (value > 0 && value <= 100) clean.setAttribute(key, String(value));
      }
    }
    for (const align of ["left", "center", "right"] as const) {
      if (source.classList.contains(`has-text-align-${align}`) || source.style.textAlign === align)
        clean.style.textAlign = align;
    }
    for (const child of [...source.childNodes]) copy(child, clean);
    target.appendChild(clean);
  };
  for (const child of [...parsed.content.childNodes]) copy(child, box);
  return box;
}
