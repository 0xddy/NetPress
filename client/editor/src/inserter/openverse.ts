/** WordPress 媒体插入器使用的 Openverse 公有领域图片来源。 */
import { __, sprintf } from "@netpress/editor-sdk";

export interface OpenverseImage {
  readonly id: string;
  readonly title: string;
  readonly url: string;
  readonly thumbnail: string;
  readonly caption: string;
  readonly reportUrl: string;
}

function text(value: unknown): string {
  if (typeof value !== "string") return "";
  const textarea = document.createElement("textarea");
  textarea.innerHTML = value.replaceAll("<", "&lt;");
  return textarea.value.trim();
}

function webUrl(value: unknown): URL | null {
  if (typeof value !== "string") return null;
  try {
    const url = new URL(value);
    return (url.protocol === "https:" || url.protocol === "http:") && !url.username && !url.password
      ? url : null;
  } catch {
    return null;
  }
}

function link(url: URL | null, label: string): string {
  const element = document.createElement(url ? "a" : "span");
  element.textContent = label;
  if (element instanceof HTMLAnchorElement && url) {
    element.href = url.href;
    element.target = "_blank";
    element.rel = "noopener";
    return element.outerHTML;
  }
  return element.innerHTML;
}

function readImage(fields: Record<string, unknown>): OpenverseImage | null {
  const id = fields.id;
  const url = webUrl(fields.url);
  if (!url || typeof id !== "string" || !/^[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12}$/i.test(id))
    return null;
  if (fields.mature || (fields.license !== "cc0" && fields.license !== "pdm")) return null;
  const title = text(fields.title);
  const creator = text(fields.creator);
  const licenseUrl = webUrl(fields.license_url);
  licenseUrl?.searchParams.set("ref", "openverse");
  const license = link(
    licenseUrl,
    [fields.license === "cc0" ? "CC0" : "pdm", text(fields.license_version)]
      .filter(Boolean)
      .join(" "),
  );
  const work = link(webUrl(fields.foreign_landing_url), title || __("Openverse.Work"));
  const author = link(webUrl(fields.creator_url), creator);
  const caption = creator
    ? sprintf(
        title ? __("Openverse.WorkByAuthor") : __("Openverse.UntitledByAuthor"),
        work,
        author,
        license,
      )
    : sprintf(title ? __("Openverse.WorkLicense") : __("Openverse.UntitledLicense"), work, license);
  return {
    id,
    title: title.replace(/^file:/i, "").trim() || __("Openverse.NoTitle"),
    url: url.href,
    thumbnail: (webUrl(fields.thumbnail) ?? url).href,
    caption,
    reportUrl: `https://wordpress.org/openverse/image/${id}/report/`,
  };
}

/** 只在打开来源或修改搜索词时调用；Openverse 在 WP 插入器中每次返回至多二十项。 */
export async function searchOpenverse(
  query: string,
  signal: AbortSignal,
): Promise<OpenverseImage[]> {
  const endpoint = new URL("https://api.openverse.org/v1/images/");
  endpoint.search = new URLSearchParams({
    page_size: "20",
    q: query.trim(),
    mature: "false",
    excluded_source: "flickr,inaturalist,wikimedia",
    license: "pdm,cc0",
  }).toString();
  const response = await fetch(endpoint.href, {
    credentials: "omit",
    referrerPolicy: "no-referrer",
    signal,
  });
  if (!response.ok) throw new Error(__("Openverse.SearchFailed"));
  const json: unknown = await response.json();
  if (!json || typeof json !== "object" || !("results" in json) || !Array.isArray(json.results))
    throw new Error(__("Openverse.SearchFailed"));
  return json.results.slice(0, 20).flatMap((entry: unknown) => {
    if (!entry || typeof entry !== "object") return [];
    const image = readImage(entry as Record<string, unknown>);
    return image ? [image] : [];
  });
}

/** 由浏览器匿名取得图片文件。读取失败时由插入器显示 WP 的外部图片确认框。 */
export async function downloadOpenverse(
  image: OpenverseImage,
  signal: AbortSignal,
  maxBytes: number,
): Promise<File> {
  const response = await fetch(image.url, {
    credentials: "omit",
    referrerPolicy: "no-referrer",
    signal,
  });
  if (!response.ok || !response.body || Number(response.headers.get("Content-Length")) > maxBytes) {
    await response.body?.cancel();
    throw new Error(__("Openverse.DownloadFailed"));
  }
  const reader = response.body.getReader();
  const chunks: ArrayBuffer[] = [];
  let size = 0;
  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      size += value.byteLength;
      if (size > maxBytes) {
        await reader.cancel();
        throw new Error(__("Openverse.DownloadFailed"));
      }
      chunks.push(new Uint8Array(value).buffer);
    }
  } finally {
    reader.releaseLock();
  }
  if (size === 0) throw new Error(__("Openverse.DownloadFailed"));
  const segment = new URL(image.url).pathname.split("/").pop();
  return new File(chunks, segment || "image.jpg", {
    type: response.headers.get("Content-Type")?.split(";")[0] ?? "",
  });
}
