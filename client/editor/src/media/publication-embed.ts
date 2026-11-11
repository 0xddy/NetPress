type PublicationProvider = "canva" | "issuu" | "scribd" | "pinterest" | "amazon-kindle";

interface PublicationSource {
  readonly provider: PublicationProvider;
  readonly url: string;
}

/** 这两种出版物保留原生的媒体设置开关。 */
export function canResizePublicationEmbed(provider: string): boolean {
  return provider === "issuu" || provider === "scribd";
}

export function isPublicationEmbedProvider(provider: string): boolean {
  return canResizePublicationEmbed(provider) || provider === "canva" ||
    provider === "pinterest" || provider === "amazon-kindle";
}

/** 公开分享路径和规范地址与服务端 PublicationEmbedSource 一致。 */
export function publicationEmbedSourceOf(url: string): PublicationSource | null {
  const text = url.trim();
  if (url.includes("\\") || !/^https?:\/\/[a-z0-9.-]+(?::\d+)?(?=[/?#]|$)/i.test(text)) return null;
  let address: URL;
  try {
    address = new URL(text);
  } catch {
    return null;
  }
  if (address.username || address.password || address.port) return null;
  const host = address.hostname;
  // .NET Uri 解码路径中的未保留字符，保留编码后的路径分隔符。
  const path = address.pathname.replace(/%([0-9a-f]{2})/gi, (encoded: string, hex: string) => {
    const character = String.fromCharCode(parseInt(hex, 16));
    return /^[a-z0-9._~-]$/i.test(character) ? character : encoded;
  }).replace(/\/+$/, "");
  if ((host === "canva.com" || host === "www.canva.com") &&
      /^\/design\/[A-Za-z0-9_-]{4,80}(?:\/[A-Za-z0-9_-]{4,120})?\/view$/.test(path)) {
    return { provider: "canva", url: `https://www.canva.com${path}` };
  }
  if ((host === "issuu.com" || host === "www.issuu.com") &&
      /^\/[A-Za-z0-9_-]{1,100}\/docs\/[A-Za-z0-9_-]{1,160}$/.test(path)) {
    return { provider: "issuu", url: `https://issuu.com${path}` };
  }
  if ((host === "scribd.com" || host === "www.scribd.com") &&
      /^\/(?:doc|document)\/[0-9]{1,24}(?:\/[^/]{1,512})?$/.test(path)) {
    return { provider: "scribd", url: `https://www.scribd.com${path}` };
  }
  if (host === "amazon.com" || host === "www.amazon.com") {
    const asin = /^(?:\/[^/]{1,512})?\/dp\/([A-Za-z0-9]{10})$/.exec(path)?.[1];
    if (asin) return { provider: "amazon-kindle", url: `https://www.amazon.com/dp/${asin.toUpperCase()}` };
  }
  if (/^(?:(?:[a-z]{2}|www)\.)?pinterest\.com(?:\.(?:au|mx))?$/.test(host) &&
      /^\/pin\/[0-9]{1,24}$/.test(path)) {
    return { provider: "pinterest", url: `https://www.pinterest.com${path}/` };
  }
  return null;
}
