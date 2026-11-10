/**
 * 「粘贴一个媒体地址就变成嵌入区块」的客户端粗筛。
 * 只认服务端白名单中单行的 http(s) 媒体地址，节点视图随后会调 `POST /embeds` 确认；
 * 判得严是为了别把普通链接（文章、主页）也吞成嵌入区块。
 */

/** 白名单地址的样子。 */
const PATTERNS: readonly RegExp[] = [
  // 哔哩哔哩：/video/BV1xx411c7mD（或老的 av 号）
  /^https?:\/\/(?:www\.|m\.)?bilibili\.com\/video\/(?:BV[0-9A-Za-z]{10}|av\d+)(?:[/?#].*)?$/i,
  // YouTube：/watch?v=…
  /^https?:\/\/(?:www\.|m\.)?youtube\.com\/watch\?(?:[^#]*&)?v=[\w-]{6,}(?:[&#].*)?$/i,
  // youtu.be 短链
  /^https?:\/\/youtu\.be\/[\w-]{6,}(?:[?#].*)?$/i,
  // Vimeo：/76979871、/video/76979871
  /^https?:\/\/(?:www\.|player\.)?vimeo\.com\/(?:video\/)?\d+(?:[/?#].*)?$/i,
  // Spotify：曲目、单集、节目、专辑、艺人和播放列表。
  /^https?:\/\/(?:open|play)\.spotify\.com\/(?:intl-[a-z]{2}\/)?(?:embed\/)?(?:track|episode|show|album|artist|playlist)\/[a-z0-9]{22}(?:[/?#].*)?$/i,
  // Dailymotion：必须显式提供 Player ID 和视频 ID。
  /^https:\/\/geo\.dailymotion\.com\/player\/[a-z0-9]{1,20}\.html\?video=[a-z0-9]{1,32}(?:[&#].*)?$/i,
  // SoundCloud：曲目和歌单。单段用户主页由专用变体手动插入。
  /^https?:\/\/(?:www\.|m\.)?soundcloud\.com\/[a-z0-9_-]{1,100}\/(?:sets\/)?[a-z0-9_-]{1,100}\/?(?:[?#].*)?$/i,
  // TED：演讲页与专用播放器地址。
  /^https?:\/\/(?:www\.|embed\.)?ted\.com\/talks\/[a-z0-9_-]{1,160}\/?(?:[?#].*)?$/i,
];

/** 返回去掉首尾空白的可嵌入媒体地址，其他内容返回 null。 */
export function embedUrlOf(text: string): string | null {
  const url = text.trim();
  // 单行、整段就是一个地址：中间有空白的（一句话里带链接）不算
  if (url === "" || /\s/.test(url)) return null;
  return PATTERNS.some((pattern) => pattern.test(url)) ? url : null;
}
