/** 媒体详情与选择器共用的预览生命周期；控制器不持有媒体资料的写权限。 */
import type { NativeMediaPlayer } from "./native-player";

export interface MediaPreviewItem {
  readonly url: string;
  readonly mimeType: string;
  readonly title: string;
}

interface Preview {
  readonly media: HTMLMediaElement;
  playerHost: HTMLElement;
  host: HTMLElement;
  disposed: boolean;
  player?: NativeMediaPlayer;
}

const previews = new Map<HTMLMediaElement, Preview>();
let observer: MutationObserver | null = null;
let identity = 0;

/** 只构造可播放的音视频标签，调用方插入 DOM 后再调用 mountMediaPreviews。 */
export function createMediaPreview(item: MediaPreviewItem): HTMLElement | null {
  const audio = item.mimeType.startsWith("audio/");
  if ((!audio && !item.mimeType.startsWith("video/")) || !safeSource(item.url)) return null;
  const host = document.createElement("div");
  host.className = audio ? "wp-media-wrapper wp-audio" : "wp-media-wrapper wp-video";
  const media = document.createElement(audio ? "audio" : "video");
  media.controls = true;
  media.preload = audio ? "none" : "metadata";
  media.className = audio ? "wp-audio-shortcode" : "wp-video-shortcode";
  media.dataset["npMediaPlayer"] = "";
  media.setAttribute("aria-label", item.title);
  const source = document.createElement("source");
  source.src = item.url;
  source.type = item.mimeType;
  media.append(source);
  host.append(media);
  return host;
}

/** 原始服务端标签和选择器标签统一增强；同一个元素不会重复构造播放器。 */
export function mountMediaPreviews(root: ParentNode): void {
  observe();
  for (const media of root.querySelectorAll<HTMLMediaElement>("audio[data-np-media-player],video[data-np-media-player]")) {
    if (previews.has(media) || !media.isConnected) continue;
    const url = media.getAttribute("src") ?? media.querySelector("source")?.getAttribute("src") ?? "";
    if (!safeSource(url)) continue;
    const host = media.closest<HTMLElement>(".wp-media-wrapper") ?? media.parentElement;
    if (!host) continue;
    if (!media.id) media.id = `np-media-preview-${String(++identity)}`;
    const preview: Preview = { media, host, playerHost: host, disposed: false };
    previews.set(media, preview);
    void import("./native-player").then(({ createNativeMediaPlayer }) => {
      if (preview.disposed || !media.isConnected) return;
      // 按需加载期间也可能迁移，恢复位置以实际构造时的容器为准。
      preview.playerHost = media.closest<HTMLElement>(".wp-media-wrapper") ?? media.parentElement ?? preview.host;
      preview.player = createNativeMediaPlayer(media);
      if (preview.disposed || !media.isConnected) dispose(preview);
    }).catch(() => {
      // 按需资源失败时原生 controls 继续可用，不留下隐藏的播放器。
      if (!preview.disposed) media.controls = true;
    });
  }
}

/** 清理范围内的预览，包括异步尚未完成的播放器请求。 */
export function disposeMediaPreviews(root: Node): void {
  for (const preview of previews.values())
    if (root === preview.host || root.contains(preview.host) || root === preview.media || root.contains(preview.media)) dispose(preview);
}

function dispose(preview: Preview): void {
  if (preview.disposed) return;
  preview.disposed = true;
  previews.delete(preview.media);
  // 元素可在同一文档中迁移；保留当前容器和播放器构造时的容器。
  preview.host = preview.media.closest<HTMLElement>(".wp-media-wrapper") ?? preview.media.parentElement ?? preview.host;
  const hosts = new Set([preview.playerHost, preview.host]);
  const before = new Set([...hosts].flatMap(host => [...host.querySelectorAll<HTMLMediaElement>("audio,video")]));
  try { preview.player?.pause(); } catch { /* 销毁过程不能阻止关闭媒体窗口。 */ }
  try { preview.player?.remove(); } catch { /* 继续释放原生节点的资源。 */ }
  // 原生 HTML5 remove 新增恢复克隆；只释放原始节点和新增节点，不误清共用容器内的兄弟。
  const mediaElements = new Set([preview.media]);
  for (const host of hosts)
    for (const media of host.querySelectorAll<HTMLMediaElement>("audio,video"))
      if (!before.has(media)) mediaElements.add(media);
  for (const media of mediaElements) {
    try { media.pause(); } catch { /* 已卸载或尚未初始化的媒体仍可清除地址。 */ }
    media.removeAttribute("src");
    media.querySelectorAll("source").forEach(source => source.removeAttribute("src"));
    try { media.load(); } catch { /* 终止网络读取的最佳努力清理。 */ }
  }
}

function observe(): void {
  if (observer) return;
  observer = new MutationObserver(() => {
    for (const preview of previews.values()) {
      if (!preview.media.isConnected) dispose(preview);
      else preview.host = preview.media.closest<HTMLElement>(".wp-media-wrapper") ?? preview.media.parentElement ?? preview.host;
    }
  });
  observer.observe(document.documentElement, { childList: true, subtree: true });
}

function safeSource(value: string): boolean {
  if (!value || value !== value.trim() || /[\p{Cc}\\"<>]/u.test(value)) return false;
  try {
    const url = new URL(value, document.baseURI);
    return ["http:", "https:"].includes(url.protocol) && !url.username && !url.password;
  } catch { return false; }
}
