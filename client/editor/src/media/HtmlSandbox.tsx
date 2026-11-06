import { useLayoutEffect, useMemo, useRef, useState } from "preact/hooks";
import "./HtmlSandbox.css";

/** 作者内容只写入无同源权限的 srcdoc；nonce 仅复制给隔离预览。 */
export function sandboxDocument(content: string): string {
  const doc = document.implementation.createHTMLDocument("");
  doc.body.innerHTML = content;
  const nonce = document.querySelector<HTMLScriptElement | HTMLStyleElement>(
    "script[nonce],style[nonce]",
  )?.nonce;
  if (nonce)
    doc.querySelectorAll("script,style").forEach((element) => element.setAttribute("nonce", nonce));
  const resize = doc.createElement("script");
  if (nonce) resize.nonce = nonce;
  resize.textContent = `(()=>{const send=()=>parent.postMessage({type:"npe:html-resize",height:Math.max(document.body.scrollHeight,document.documentElement.scrollHeight)},"*");new ResizeObserver(send).observe(document.body);addEventListener("load",send);send()})()`;
  doc.body.append(resize);
  return `<!doctype html>${doc.documentElement.outerHTML}`;
}

export function HtmlSandbox({
  content,
  title,
}: {
  readonly content: string;
  readonly title: string;
}) {
  const frame = useRef<HTMLIFrameElement>(null);
  const [height, setHeight] = useState(100);
  const srcDoc = useMemo(() => sandboxDocument(content), [content]);
  useLayoutEffect(() => {
    const receive = (event: MessageEvent) => {
      if (!frame.current || event.source !== frame.current.contentWindow) return;
      const data: unknown = event.data;
      if (
        !data ||
        typeof data !== "object" ||
        !("type" in data) ||
        data.type !== "npe:html-resize" ||
        !("height" in data)
      )
        return;
      const value = data.height;
      if (typeof value === "number" && Number.isFinite(value) && value > 0 && value <= 100000)
        setHeight(Math.ceil(value));
    };
    window.addEventListener("message", receive);
    return () => window.removeEventListener("message", receive);
  }, []);
  return (
    <iframe
      ref={frame}
      class="npe-html-sandbox"
      title={title}
      sandbox="allow-scripts"
      referrerPolicy="no-referrer"
      srcDoc={srcDoc}
      height={height}
    />
  );
}
