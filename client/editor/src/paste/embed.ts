/**
 * 「粘贴一个视频地址就变成嵌入区块」的客户端粗筛。
 * 只认单行的 http(s) 视频地址，而且只认服务端白名单里的三家（哔哩哔哩 / YouTube / Vimeo）——
 * 这里判得宽一点都没关系，节点视图随后会调 `POST /embeds`，服务端才是最终裁判；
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
];

/** 剪贴板里的这段文字是不是一个能嵌入的视频地址；是就给规范化（去首尾空白）后的地址，不是给 null。 */
export function embedUrlOf(text: string): string | null {
  const url = text.trim();
  // 单行、整段就是一个地址：中间有空白的（一句话里带链接）不算
  if (url === "" || /\s/.test(url)) return null;
  return PATTERNS.some((pattern) => pattern.test(url)) ? url : null;
}
