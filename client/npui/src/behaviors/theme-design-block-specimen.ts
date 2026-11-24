type BlockSelection = { type?: string; variant: string; state: string; viewport?: string };

/** 侧栏样例与网站画布共用草稿，独立渲染当前一个区块。 */
export function initBlockSpecimen(form: HTMLFormElement):
  ((scope: BlockSelection | undefined, fields?: URLSearchParams) => void) | undefined {
  const root = form.querySelector<HTMLElement>("[data-np-block-specimen]");
  const path = form.dataset["npThemeDesign"];
  if (!root || !path) return;
  const endpoint = new URL(path, location.href);
  if (endpoint.origin !== location.origin) return;

  const frame = root.querySelector<HTMLIFrameElement>("[data-np-block-specimen-frame]")!;
  const error = root.querySelector<HTMLElement>("[data-np-block-specimen-error]")!;
  const sizes = new Map([...form.querySelectorAll<HTMLElement>("[data-np-block-viewport][data-breakpoint]")]
    .map(device => [device.dataset["npBlockViewport"], pixels(device.dataset["breakpoint"] ?? "")]));
  let selected: BlockSelection | undefined;
  let active: AbortController | undefined;
  let requested = "";
  let renderedType: string | undefined;
  let original: { node: Element; classes: string[] } | undefined;

  const resize = () => {
    const available = root.clientWidth;
    if (!available) return;
    const mobile = sizes.get("mobile");
    const tablet = sizes.get("tablet");
    const desktop = Math.max(783, (tablet ?? mobile ?? 0) + 1);
    const viewport = selected?.viewport;
    const selectedWidth = viewport === "mobile" ? mobile :
      viewport === "tablet" && tablet ? mobile ? (mobile + tablet) / 2 : tablet : desktop;
    const width = Math.max(1, Math.floor(selectedWidth ?? desktop));
    const scale = Math.min(available / width, 1);
    frame.style.width = `${width}px`;
    frame.style.height = `${144 / scale}px`;
    frame.style.transform = `scale(${scale})`;
    const sample = frame.contentDocument?.querySelector<HTMLElement>("[data-np-style-block-specimen]");
    if (sample) sample.style.zoom = String(Math.max(1, width / 500));
  };
  const observer = new ResizeObserver(resize);
  observer.observe(root);

  function applyScope(): void {
    resize();
    const html = frame.contentDocument;
    const sample = html?.querySelector<HTMLElement>("[data-np-style-block-specimen]");
    if (!sample || !selected) return;
    if (selected.state) sample.dataset["npStyleBookState"] = selected.state;
    else sample.removeAttribute("data-np-style-book-state");
    const example = sample.querySelector(".np-style-block__example");
    const target = sample.dataset["npStyleBlockTarget"];
    const node = target ? example?.querySelector(target) : example?.firstElementChild;
    if (!node) return;
    const styles = Array.from(node.classList).filter((className) => className.startsWith("is-style-"));
    if (original?.node !== node) original = { node, classes: styles };
    node.classList.remove(...styles);
    if (selected.variant && /^[a-z0-9][a-z0-9-]*$/.test(selected.variant)) node.classList.add(`is-style-${selected.variant}`);
    else node.classList.add(...original.classes);
  }

  async function fetchExample(body: URLSearchParams, type: string, request: AbortController): Promise<void> {
    try {
      const reply = await fetch(endpoint, { method: "POST", body, signal: request.signal, redirect: "error" });
      if (!reply.ok) throw new Error(String(reply.status));
      const html = await reply.text();
      if (request.signal.aborted || active !== request || !form.isConnected) return;
      const doc = frame.contentDocument;
      if (!doc) return;
      const base = document.createElement("base");
      base.href = endpoint.href;
      doc.open();
      doc.write(html.replace(/<head(?:\s[^>]*)?>/i, (tag) => tag + base.outerHTML));
      doc.close();
      renderedType = type;
      original = undefined;
      applyScope();
      frame.style.removeProperty("visibility");
    } catch {
      if (request.signal.aborted || active !== request) return;
      requested = "";
      frame.style.visibility = "hidden";
      error.hidden = false;
    } finally {
      if (active === request) {
        active = undefined;
        frame.removeAttribute("aria-busy");
      }
    }
  }

  return (scope, fields) => {
    if (!scope && !fields) {
      observer.disconnect();
      active?.abort();
      active = undefined;
      requested = "";
      return;
    }
    selected = scope;
    const type = scope?.type;
    root.hidden = !type;
    if (!type || !fields) {
      active?.abort();
      active = undefined;
      requested = "";
      return;
    }
    resize();
    const body = new URLSearchParams(fields);
    body.set("target", "specimen");
    body.set("previewBlockType", type);
    for (const name of ["styleSection", "styleDetail", "stylePreview"]) body.delete(name);
    const key = body.toString();
    if (renderedType === type) applyScope();
    if (key === requested) return;
    requested = key;
    active?.abort();
    active = new AbortController();
    frame.setAttribute("aria-busy", "true");
    if (renderedType !== type) frame.style.visibility = "hidden";
    error.hidden = true;
    void fetchExample(body, type, active);
  };
}

function pixels(value: string): number | undefined {
  const size = /^(\d+(?:\.\d+)?|\.\d+)(px|em|rem)$/.exec(value);
  return size ? Number(size[1]) * (size[2] === "px" ? 1 : 16) : undefined;
}
