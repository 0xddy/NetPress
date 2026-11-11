// 只接受对应提供者 iframe 发来的尺寸。卡片确认显示后隐藏备用的原帖链接。
(() => {
  const key = Symbol.for("netpress.social-embed");
  if (window[key]) return;
  window[key] = true;

  const origins = {
    reddit: "https://embed.reddit.com",
    bluesky: "https://embed.bsky.app",
    tumblr: "https://embed.tumblr.com",
    twitter: "https://platform.twitter.com",
  };
  const tumblrObserved = new WeakSet();

  function heightOf(provider, data, frame) {
    switch (provider) {
      case "reddit":
        return data.type === "resize.embed" ? data.data : null;
      case "bluesky":
        return data.id === "netpress" ? data.height : null;
      case "tumblr":
        return data.method === "tumblr-post:sizeChange" && Array.isArray(data.args) ? data.args[0] : null;
      case "twitter": {
        const message = data["twttr.embed"];
        const embedId = new URL(frame.src).searchParams.get("embedId");
        return message?.method === "twttr.private.resize" && message.id === embedId && Array.isArray(message.params)
          ? message.params[0]?.height : null;
      }
    }
    return null;
  }

  function loadTumblrAnimations(frame) {
    if (tumblrObserved.has(frame)) return;
    tumblrObserved.add(frame);
    const load = () => frame.contentWindow?.postMessage(
      JSON.stringify({ method: "tumblr-post:loadPostGifs", args: [] }), origins.tumblr,
    );
    if (!window.IntersectionObserver) {
      load();
      return;
    }
    const observer = new IntersectionObserver(entries => {
      if (!frame.isConnected) {
        observer.disconnect();
        return;
      }
      if (!entries.some(entry => entry.isIntersecting)) return;
      observer.disconnect();
      load();
    });
    observer.observe(frame);
  }

  window.addEventListener("message", event => {
    if (!Object.values(origins).includes(event.origin)) return;
    const frame = [...document.querySelectorAll("iframe[data-np-social-embed]")]
      .find(candidate => candidate.contentWindow === event.source);
    if (!frame || origins[frame.dataset.npSocialEmbed] !== event.origin) return;

    let data = event.data;
    if (typeof data === "string") {
      if (data.length > 4096) return;
      try { data = JSON.parse(data); } catch { return; }
    }
    if (!data || typeof data !== "object") return;
    const provider = frame.dataset.npSocialEmbed;
    const raw = heightOf(provider, data, frame);
    const height = typeof raw === "string" && /^\d{1,5}$/.test(raw) ? Number(raw) : raw;
    if (!Number.isFinite(height) || height <= 0) return;

    frame.height = String(Math.round(Math.max(100, Math.min(8000, height))));
    if (frame.nextElementSibling?.matches(".np-social-embed-source")) frame.nextElementSibling.hidden = true;
    if (provider === "tumblr") loadTumblrAnimations(frame);
  });
})();
