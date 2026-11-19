/**
 * 「粘贴一个媒体地址就变成嵌入区块」的客户端粗筛。
 * 只认服务端白名单中单行的 http(s) 媒体地址，节点视图随后会调 `POST /embeds` 确认；
 * 判得严是为了别把普通链接（文章、主页）也吞成嵌入区块。
 */
import { publicationEmbedSourceOf } from "../media/publication-embed";

/** 两段路径是节目，单段资料页由专用变体手动插入。 */
const MIXCLOUD_SHOW = /^https?:\/\/(?:www\.)?mixcloud\.com\/[a-z0-9_-]{1,100}\/[a-z0-9_-]{1,160}\/?(?:[?#].*)?$/i;
const TIKTOK_VIDEO = /^https?:\/\/(?:www\.)?tiktok\.com\/@[a-z0-9._]{2,24}\/video\/[0-9]{19}\/?(?:[?#].*)?$/i;
const YOUTUBE_SHORT_OR_LIVE = /^https?:\/\/(?:www\.|m\.)?youtube\.com\/(?:shorts|live)\/[a-z0-9_-]{11}(?:[/?&#].*)?$/i;

/** 播放列表可带分享参数，list 只允许出现一次。 */
function isYouTubePlaylist(url: string): boolean {
  if (!/^https?:\/\/(?:www\.|m\.)?youtube\.com[/:]/i.test(url) || url.includes("\\")) return false;
  let address: URL;
  try {
    address = new URL(url);
  } catch {
    return false;
  }
  if (address.username || address.password || address.port || address.pathname.replace(/\/+$/, "") !== "/playlist") return false;
  const ids = [...address.searchParams].filter(([key]) => key.toLowerCase() === "list");
  const [id] = ids;
  return ids.length === 1 && id !== undefined && /^[a-z0-9_-]{10,100}$/i.test(id[1]);
}

/** 这些视频分享路径在粘贴解析后保存播放器尺寸。 */
export function pastedVideoProviderOf(url: string): "tiktok" | "youtube" | null {
  if (TIKTOK_VIDEO.test(url)) return "tiktok";
  if (YOUTUBE_SHORT_OR_LIVE.test(url) || isYouTubePlaylist(url)) return "youtube";
  return null;
}

/** Mixcloud 节目使用独立的响应式比例。 */
export function isMixcloudShow(url: string): boolean {
  return MIXCLOUD_SHOW.test(url);
}

/** 与 VisualEmbedResolver 使用相同的公开分享路径。 */
export function visualEmbedProviderOf(url: string): "speaker-deck" | "flickr" | "cloudup" | null {
  if (!/^https?:\/\//i.test(url) || url.includes("\\")) return null;
  let address: URL;
  try {
    address = new URL(url);
  } catch {
    return null;
  }
  if (address.username || address.password || address.port) return null;
  const path = address.pathname.replace(/\/+$/, "");
  const host = address.hostname;
  if ((host === "speakerdeck.com" || host === "www.speakerdeck.com") &&
      /^\/(?!player\/)[a-z0-9_-]{1,80}\/[a-z0-9_-]{1,160}$/i.test(path)) return "speaker-deck";
  if ((host === "flickr.com" || host === "www.flickr.com") &&
      /^\/photos\/[a-z0-9_@-]{1,100}\/(?:(?:albums|sets)\/[0-9]{1,24}|[0-9]{1,24}(?:\/in\/(?:album-[0-9]{1,24}|photostream))?)$/i.test(path)) return "flickr";
  if (host === "flic.kr" && /^\/p\/[a-z0-9]{1,22}$/i.test(path)) return "flickr";
  if (host === "cloudup.com" && /^\/[ci][a-zA-Z0-9_-]{10}$/.test(path)) return "cloudup";
  return null;
}

interface SocialEmbedSource {
  readonly provider: "reddit" | "bluesky" | "tumblr" | "twitter";
  readonly url: string;
}

/** 按 SocialEmbedResolver 的分享路径识别同一原帖，规范地址用于核对解析结果。 */
export function socialEmbedSourceOf(url: string): SocialEmbedSource | null {
  const text = url.trim();
  if (url.length > 2048 || url.includes("\\") || !/^https?:\/\/[a-z0-9.-]+(?::\d+)?(?=[/?#]|$)/i.test(text)) return null;
  let address: URL;
  try {
    address = new URL(text);
  } catch {
    return null;
  }
  if (address.username || address.password || address.port) return null;
  const host = address.hostname;
  // .NET Uri 的 AbsolutePath 会解码未保留字符，保留编码后的路径分隔符。
  const path = address.pathname.replace(/%([0-9a-f]{2})/gi, (encoded: string, hex: string) => {
    const character = String.fromCharCode(parseInt(hex, 16));
    return /^[a-z0-9._~-]$/i.test(character) ? character : encoded;
  }).replace(/\/+$/, "");
  if ((host === "reddit.com" || host === "www.reddit.com") &&
      /^\/r\/[a-z0-9_]{2,32}\/comments\/[a-z0-9]{3,16}(?:\/[a-z0-9_-]{1,300}(?:\/[a-z0-9]{3,16})?)?$/i.test(path)) {
    return { provider: "reddit", url: `https://www.reddit.com${path}/` };
  }
  if (host === "bsky.app" &&
      /^\/profile\/(?:did:(?:plc:[a-z2-7]{24}|web:[a-z0-9][a-z0-9.-]{1,251}[a-z0-9])|[a-z0-9][a-z0-9.-]{0,251}\.[a-z0-9-]{2,24})\/post\/[a-z0-9_-]{1,64}$/i.test(path)) {
    return { provider: "bluesky", url: `https://bsky.app${path}` };
  }
  if (/^(?:www\.)?(?:twitter|x)\.com$/.test(host)) {
    const tweet = /^\/([a-z0-9_]{1,15})\/status(?:es)?\/([0-9]{1,20})$/i.exec(path);
    if (tweet) return { provider: "twitter", url: `https://twitter.com/${tweet[1]}/status/${tweet[2]}` };
  }
  if ((host === "tumblr.com" || host === "www.tumblr.com") &&
      /^\/[a-z0-9-]{1,63}\/[0-9]{1,20}(?:\/[a-z0-9_-]{1,240})?$/i.test(path)) {
    return { provider: "tumblr", url: `https://www.tumblr.com${path}` };
  }
  if (/^[a-z0-9-]{1,63}\.tumblr\.com$/.test(host) && /^\/post\/[0-9]{1,20}(?:\/[a-z0-9_-]{1,240})?$/i.test(path)) {
    return { provider: "tumblr", url: `https://${host}${path}` };
  }
  return null;
}

/** 这些地址粘贴后即使没有来源属性，也应请求播放器尺寸。 */
const PLAYBACK_ON_PASTE: readonly RegExp[] = [
  MIXCLOUD_SHOW,
  // ReverbNation：仅自动嵌入路径中有明确歌曲编号的地址。
  /^https?:\/\/(?:(?:www|legacy)\.)?reverbnation\.com\/[a-z0-9_-]{1,100}\/song\/[0-9]{1,12}(?:-[a-z0-9_-]{1,160})?\/?(?:[?#].*)?$/i,
  // VideoPress：视频分享页与专用播放器地址使用相同的八位编号。
  /^https?:\/\/(?:videopress\.com\/v|(?:videopress\.com|video\.wordpress\.com)\/embed)\/[a-z0-9]{8}\/?(?:[?#].*)?$/i,
  // WordPress.tv：带日期和视频别名的公开文章。
  /^https?:\/\/wordpress\.tv\/\d{4}\/\d{2}\/\d{2}\/(?:[a-z0-9_-]|%[0-9a-f]{2}){1,200}\/?(?:[?#].*)?$/i,
  // Pocket Casts：播客分享短链与对应的嵌入地址。
  /^https?:\/\/pca\.st\/(?:embed\/)?[a-z0-9]{4,16}\/?(?:[?#].*)?$/i,
];

/** 白名单地址的样子。 */
const PATTERNS: readonly RegExp[] = [
  // 哔哩哔哩：/video/BV1xx411c7mD（或老的 av 号）
  /^https?:\/\/(?:www\.|m\.)?bilibili\.com\/video\/(?:BV[0-9A-Za-z]{10}|av\d+)(?:[/?#].*)?$/i,
  // YouTube：/watch?v=…
  /^https?:\/\/(?:www\.|m\.)?youtube\.com\/watch\?(?:[^#]*&)?v=[\w-]{6,}(?:[&#].*)?$/i,
  // youtu.be 短链
  /^https?:\/\/youtu\.be\/[\w-]{6,}(?:[?#].*)?$/i,
  // Vimeo：数字 ID 后可跟分享哈希，查询参数中的 h 由服务端校验。
  /^https?:\/\/(?:www\.|player\.)?vimeo\.com\/(?:video\/)?[0-9]{6,12}(?:\/[a-z0-9]{6,32})?\/?(?:[?#].*)?$/i,
  // Spotify：曲目、单集、节目、专辑、艺人和播放列表。
  /^https?:\/\/(?:open|play)\.spotify\.com\/(?:intl-[a-z]{2}\/)?(?:embed\/)?(?:track|episode|show|album|artist|playlist)\/[a-z0-9]{22}(?:[/?#].*)?$/i,
  // Dailymotion：必须显式提供 Player ID，视频或播放列表参数可位于查询串任意位置。
  /^https:\/\/geo\.dailymotion\.com\/player\/[a-z0-9]{1,20}\.html\?(?:[^#&]*&)*(?:video|playlist)=[a-z0-9]{1,32}(?:[&#].*)?$/i,
  // SoundCloud：曲目和歌单。单段用户主页由专用变体手动插入。
  /^https?:\/\/(?:www\.|m\.)?soundcloud\.com\/[a-z0-9_-]{1,100}\/(?:sets\/)?[a-z0-9_-]{1,100}\/?(?:[?#].*)?$/i,
  // TED：演讲页与可带语言路径的播放器地址，查询参数中的 language 由服务端解析。
  /^https?:\/\/(?:www\.|embed\.)?ted\.com\/talks\/(?:lang\/[a-z]{2,3}(?:-[a-z0-9]{2,8}){0,2}\/)?[a-z0-9_-]{1,160}\/?(?:[?#].*)?$/i,
  ...PLAYBACK_ON_PASTE,
];

/** 来源尚未写入时，按粘贴白名单决定是否一并读取播放器资料。 */
export function supportsPastedEmbedPlayback(url: string): boolean {
  return PLAYBACK_ON_PASTE.some((pattern) => pattern.test(url)) || pastedVideoProviderOf(url) !== null ||
    visualEmbedProviderOf(url) === "speaker-deck" || publicationEmbedSourceOf(url) !== null;
}

/** 返回去掉首尾空白的可嵌入媒体地址，其他内容返回 null。 */
export function embedUrlOf(text: string): string | null {
  const url = text.trim();
  // 单行、整段就是一个地址：中间有空白的（一句话里带链接）不算
  if (url === "" || /\s/.test(url)) return null;
  return PATTERNS.some((pattern) => pattern.test(url)) || pastedVideoProviderOf(url) || visualEmbedProviderOf(url) ||
    socialEmbedSourceOf(url) || publicationEmbedSourceOf(url) ? url : null;
}
