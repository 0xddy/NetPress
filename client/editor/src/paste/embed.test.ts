import { Slice } from "prosemirror-model";
import { EditorState, NodeSelection } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { afterEach, describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { embedUrlOf, supportsPastedEmbedPlayback } from "./embed";
import { createPastePlugin } from "./index";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

const views: EditorView[] = [];

function open(): EditorView {
  const element = document.createElement("div");
  document.body.appendChild(element);
  const view = new EditorView(element, {
    state: EditorState.create({
      doc: treeToDoc(codec, null),
      plugins: [createPastePlugin(codec)],
    }),
  });
  views.push(view);
  return view;
}

function paste(view: EditorView, text: string): boolean {
  const event = {
    clipboardData: { getData: (type: string) => (type === "text/plain" ? text : "") },
  } as unknown as ClipboardEvent;
  return view.someProp("handlePaste", (handler) => handler(view, event, Slice.empty)) === true;
}

function blocks(view: EditorView) {
  return docToTree(codec, view.state.doc).blocks;
}

afterEach(() => {
  while (views.length > 0) views.pop()!.destroy();
  document.body.innerHTML = "";
});

describe("embedUrlOf", () => {
  it("识别白名单中的单条媒体地址", () => {
    const urls = [
      "https://www.bilibili.com/video/BV1xx411c7mD",
      "https://bilibili.com/video/BV1xx411c7mD?p=2",
      "https://m.bilibili.com/video/av170001",
      "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
      "https://www.youtube.com/watch?t=10s&v=dQw4w9WgXcQ",
      "http://youtu.be/dQw4w9WgXcQ",
      "https://vimeo.com/76979871",
      "https://player.vimeo.com/video/76979871",
      "https://www.vimeo.com/123456/AbC123/?share=copy#t=1s",
      "https://vimeo.com/123456789012/0123456789abcdef0123456789abcdef",
      "https://www.ted.com/talks/dan_pink_the_puzzle_of_motivation",
      "https://embed.ted.com/talks/lang/zh-Hant-TW/dan_pink_the_puzzle_of_motivation/",
      "https://open.spotify.com/track/11dFghVXANMlKmJXsNCbNl",
      "https://play.spotify.com/intl-fr/embed/album/4aawyAB9vmqN3uQ7FjRGTy?si=share",
      "https://geo.dailymotion.com/player/xzyzw.html?video=x84sh87",
      "https://geo.dailymotion.com/player/xzyzw.html?startTime=30&video=x84sh87&mute=true",
      "https://geo.dailymotion.com/player/xzyzw.html?mute=true&playlist=x7xj9",
      "https://www.mixcloud.com/sohoradio/the-dispatch-show-60-with-sonia-bernardo-26052025/?share=1",
      "https://legacy.reverbnation.com/whohasmusicforus/song/34998147-example",
      "https://videopress.com/v/4llYxnAK?at=10",
      "https://videopress.com/embed/4llYxnAK",
      "https://video.wordpress.com/embed/4llYxnAK",
      "https://wordpress.tv/2025/12/03/state-of-the-word-2025/",
      "https://pca.st/0dy6",
      "https://pca.st/embed/0dy6",
    ];
    for (const url of urls) expect(embedUrlOf(url)).toBe(url);
  });

  it("首尾空白去掉", () => {
    expect(embedUrlOf("  https://vimeo.com/76979871\n")).toBe("https://vimeo.com/76979871");
  });

  it("不是单行地址、不在白名单里的都不认", () => {
    const no = [
      "",
      "   ",
      "一句普通的话。",
      "看这个 https://vimeo.com/76979871",
      "https://vimeo.com/76979871\nhttps://vimeo.com/2",
      "https://example.com/video/BV1xx411c7mD",
      "https://www.bilibili.com/read/cv123",
      "https://www.youtube.com/channel/UC123",
      "https://vimeo.com/channels/staffpicks",
      "https://vimeo.com/12345",
      "https://vimeo.com/1234567890123",
      "https://vimeo.com/76979871/ab123",
      "https://vimeo.com/76979871/0123456789abcdef0123456789abcdef0",
      "https://vimeo.com/76979871/not-a-hash",
      "https://vimeo.com/76979871/8272103f6e/details",
      "https://vimeo.com.example.org/76979871/8272103f6e",
      "https://www.ted.com/playlists/123",
      "https://embed.ted.com/talks/lang/spanish/dan_pink_the_puzzle_of_motivation",
      "https://embed.ted.com/talks/lang/es/",
      "https://embed.ted.com.example.org/talks/lang/es/dan_pink_the_puzzle_of_motivation",
      "https://open.spotify.com/search/track",
      "https://open.spotify.com/track/abc",
      "https://www.dailymotion.com/video/x84sh87",
      "https://geo.dailymotion.com/player.html?video=x84sh87",
      "https://geo.dailymotion.com/player.html?playlist=x7xj9",
      "https://geo.dailymotion.com/player/xzyzw.html?mute=true#section&video=x84sh87",
      "https://www.mixcloud.com/sohoradio/",
      "https://www.mixcloud.com/sohoradio/playlists/example/",
      "https://www.reverbnation.com/whohasmusicforus",
      "https://www.reverbnation.com/whohasmusicforus/playlist/34998147",
      "https://www.reverbnation.com/whohasmusicforus/song/example",
      "https://videopress.com/",
      "https://videopress.com/v/4llYxnA",
      "https://videopress.com/v/4llYxnAK/archive",
      "https://videopress.com.example.org/v/4llYxnAK",
      "https://video.wordpress.com/v/4llYxnAK",
      "https://wordpress.tv/2025/12/03/",
      "https://wordpress.tv/category/videos/",
      "https://wordpress.tv.example.org/2025/12/03/state-of-the-word-2025/",
      "https://pca.st/",
      "https://pca.st/embed/123",
      "https://pca.st/episode/12345678",
      "https://pca.st.example.org/embed/0dy6",
      "ftp://vimeo.com/76979871",
    ];
    for (const text of no) expect(embedUrlOf(text)).toBeNull();
  });
});

describe("粘贴嵌入地址", () => {
  it("粘一个 B 站地址：变成嵌入区块并整块选中", () => {
    const view = open();
    const url = "https://www.bilibili.com/video/BV1xx411c7mD";
    expect(paste(view, url)).toBe(true);
    const list = blocks(view);
    expect(list.map((block) => block.type)).toEqual(["core/embed"]);
    expect(list[0]?.attrs?.url).toBe(url);
    // 直接粘贴先保存地址，预览时再静态解析来源。
    expect(list[0]?.attrs?.provider ?? "").toBe("");
    expect(list[0]?.id).toBeTruthy();
    expect(view.state.selection instanceof NodeSelection).toBe(true);
  });

  it.each([
    "https://vimeo.com/76979871",
    "https://example.com/article",
    "https://vimeo.com/channels/staffpicks",
  ])("空段落中的 %s 转为单个嵌入占位区块", (url) => {
    const view = open();
    expect(paste(view, url)).toBe(true);
    expect(blocks(view).map((block) => [block.type, block.attrs?.url, block.attrs?.provider ?? ""])).toEqual([
      ["core/embed", url, ""],
    ]);
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
  });

  it.each([
    "http://example.com/article",
    "http://youtu.be/dQw4w9WgXcQ",
  ])("空段落中的 %s 保留为行内链接", (url) => {
    const view = open();
    expect(paste(view, url)).toBe(true);
    expect(blocks(view).map((block) => block.type)).toEqual(["core/paragraph"]);
    const paragraph = view.state.doc.firstChild!;
    expect(paragraph.textContent).toBe(url);
    expect(schema.marks.link!.isInSet(paragraph.firstChild!.marks)?.attrs.href).toBe(url);
  });

  it("仅为符合边界的 TikTok 视频及 YouTube Shorts、直播和播放列表读取播放器资料", () => {
    const view = open();
    const addresses = [
      "https://www.tiktok.com/@scout2015/video/6718335390845095173",
      "http://tiktok.com/@a._z/video/6718335390845095173/?share=1#video",
      "https://www.youtube.com/shorts/k5Z7sFwFF7Q",
      "https://m.youtube.com/live/jfKfPfyJRdk?t=10",
      "https://www.youtube.com/playlist?list=PL2aBZuCeDwlRaF6AIey7ulmW1X0SHI1mQ",
      "http://youtube.com:80/playlist/?share=1&LIST=abcdef_%2D12#list",
      `https://youtube.com/playlist?list=${"a".repeat(100)}`,
    ];
    for (const url of [
      "https://www.tiktok.com/@scout2015",
      "https://www.tiktok.com/@a/video/6718335390845095173",
      `https://www.tiktok.com/@${"a".repeat(25)}/video/6718335390845095173`,
      "https://www.tiktok.com/@test-name/video/6718335390845095173",
      "https://www.tiktok.com/@scout2015/video/671833539084509517",
      "https://www.tiktok.com/@scout2015/video/67183353908450951730",
      "https://www.tiktok.com/@scout2015/video/6718335390845095173/archive",
      "https://vm.tiktok.com/@scout2015/video/6718335390845095173",
      "https://tiktok.com.example.org/@scout2015/video/6718335390845095173",
      "https://user@www.tiktok.com/@scout2015/video/6718335390845095173",
      "https://www.tiktok.com:8443/@scout2015/video/6718335390845095173",
      "https://www.youtube.com/shorts/k5Z7sFwFF7",
      "https://www.youtube.com/live/jfKfPfyJRdk0",
      "https://youtu.be/shorts/k5Z7sFwFF7Q",
      "https://www.youtube.com/playlist#list=PL2aBZuCeDwlR",
      "https://www.youtube.com/playlist?list=123456789",
      `https://www.youtube.com/playlist?list=${"a".repeat(101)}`,
      "https://www.youtube.com/playlist?list=abcdef%201234",
      "https://www.youtube.com/playlist?list=abcdef.1234",
      "https://www.youtube.com/playlist?list=abcdef1234&list=abcdef1234",
      "https://www.youtube.com/playlist?list=abcdef1234&%4CIST=",
      "https://www.youtube.com/playlist/extra?list=abcdef1234",
      "https://www.youtube.com:8443/playlist?list=abcdef1234",
      "https://www.youtube.com.example.org/playlist?list=abcdef1234",
    ]) {
      expect(embedUrlOf(url), url).toBeNull();
      expect(supportsPastedEmbedPlayback(url), url).toBe(false);
    }
    for (const url of addresses) {
      expect(paste(view, url), url).toBe(true);
      expect(view.state.selection).toBeInstanceOf(NodeSelection);
      expect(supportsPastedEmbedPlayback(url), url).toBe(true);
    }
    expect(blocks(view).map((block) => [block.type, block.attrs?.url])).toEqual(
      addresses.map((url) => ["core/embed", url]),
    );
    for (const url of ["https://www.youtube.com/watch?v=dQw4w9WgXcQ", "http://youtu.be/dQw4w9WgXcQ"]) {
      expect(paste(view, url), url).toBe(true);
      expect(supportsPastedEmbedPlayback(url), url).toBe(false);
    }
  });

  it.each([
    "https://vimeo.com/76979871/8272103f6e",
    "https://player.vimeo.com/video/76979871?dnt=1&h=8272103f6e",
    "https://www.ted.com/talks/dan_pink_the_puzzle_of_motivation?language=es",
    "https://embed.ted.com/talks/lang/es/dan_pink_the_puzzle_of_motivation",
    "https://videopress.com/v/4llYxnAK",
    "https://wordpress.tv/2025/12/03/state-of-the-word-2025/",
    "https://pca.st/0dy6",
    "https://geo.dailymotion.com/player/xzyzw.html?mute=true&playlist=x7xj9",
  ])("粘贴 %s 后插入并选中嵌入区块", (url) => {
    const view = open();
    expect(paste(view, url)).toBe(true);
    expect(blocks(view)).toEqual([expect.objectContaining({ type: "core/embed", attrs: expect.objectContaining({ url }) })]);
    expect(view.state.selection instanceof NodeSelection).toBe(true);
  });

  it.each([
    ["https://www.mixcloud.com/sohoradio/the-dispatch-show-60-with-sonia-bernardo-26052025/", "https://www.mixcloud.com/sohoradio/"],
    ["https://www.reverbnation.com/whohasmusicforus/song/34998147-example", "https://www.reverbnation.com/whohasmusicforus"],
  ])("粘贴 %s 时读取播放器资料，单段资料页不符合播放器地址规则", (url, profile) => {
    const view = open();
    expect(embedUrlOf(profile)).toBeNull();
    expect(paste(view, url)).toBe(true);
    expect(blocks(view)).toEqual([expect.objectContaining({ type: "core/embed", attrs: expect.objectContaining({ url }) })]);
    expect(supportsPastedEmbedPlayback(url)).toBe(true);
    expect(supportsPastedEmbedPlayback(profile)).toBe(false);
  });

  it("演示、照片与相册分享地址可直接粘贴，只有演示读取播放器资料", () => {
    const view = open();
    const addresses = [
      "https://www.speakerdeck.com:443/jnunemaker/atom/?slide=2",
      "https://www.flickr.com/photos/nasacommons/9458245263/in/album-72157634969316957/",
      "https://www.flickr.com/photos/nasacommons/albums/72157634969316957/",
      "http://flickr.com/photos/nasacommons/sets/72157634969316957?share=1",
      "https://flic.kr/p/fpExrB",
      "https://cloudup.com/cI2ukH00HZ8",
      "https://cloudup.com/iI2ukH00HZ8",
    ];
    for (const url of [
      "https://speakerdeck.com/jnunemaker/",
      "https://speakerdeck.com/player/ab12cd34",
      "https://www.flickr.com/photos/nasacommons/",
      "https://www.flickr.com/photos/nasacommons/9458245263/sizes/l/",
      "https://flic.kr/s/fpExrB",
      "https://user@flic.kr/p/fpExrB",
      "https://cloudup.com:8443/cI2ukH00HZ8",
      "https://www.cloudup.com/cI2ukH00HZ8",
      "https://cloudup.com/cI2ukH00HZ8/archive",
    ]) expect(embedUrlOf(url), url).toBeNull();
    for (const url of addresses) {
      expect(paste(view, url)).toBe(true);
      expect(view.state.selection).toBeInstanceOf(NodeSelection);
      expect(supportsPastedEmbedPlayback(url)).toBe(url === addresses[0]);
    }
    expect(blocks(view).map((block) => [block.type, block.attrs?.url])).toEqual(
      addresses.map((url) => ["core/embed", url]),
    );
  });

  it("连续粘贴社交原帖分享地址，来源识别校验域名与原帖路径", () => {
    const view = open();
    const addresses = [
      "https://www.reddit.com/r/reddit/comments/135shj5/making_it_easier_to_share/",
      "https://reddit.com/r/reddit/comments/135shj5/example/comment1/?share=1",
      "https://bsky.app/profile/bsky.app/post/3mzyk34ho4c27",
      "https://bsky.app/profile/did:plc:abcdefghijklmnopqrstuvwx/post/3mzyk34ho4c27",
      "https://changes.tumblr.com/post/831928147406635008/october-2026",
      "https://tumblr.com/changes/831928147406635008?source=share",
      "https://twitter.com/Interior/status/463440424141459456",
      "http://www.x.com:80/%49nterior/statuses/463440424141459456/?s=20#post",
    ];
    for (const url of [
      "https://www.reddit.com/r/reddit/",
      "https://www.reddit.com/r/reddit/comments/135shj5/example/comment1/extra",
      "https://www.reddit.com/r/reddit/comments/135shj5/example%2Fcomment1",
      "https://bsky.app/profile/bsky.app",
      "https://bsky.app/profile/did:plc:short/post/3mzyk34ho4c27",
      "https://bsky.app.example.org/profile/bsky.app/post/3mzyk34ho4c27",
      "https://changes.tumblr.com/archive",
      "https://sub.changes.tumblr.com/post/831928147406635008",
      "https://x.com/Interior",
      "https://x.com/i/web/status/463440424141459456",
      "https://%78.com/Interior/status/463440424141459456",
      "https://x.com:8443/Interior/status/463440424141459456",
      "https://author@x.com/Interior/status/463440424141459456",
      "https://x.com/Interior\\status/463440424141459456",
      `https://x.com/Interior/status/463440424141459456?share=${"a".repeat(2048)}`,
    ]) expect(embedUrlOf(url), url).toBeNull();
    for (const url of addresses) {
      expect(paste(view, url), url).toBe(true);
      expect(view.state.selection).toBeInstanceOf(NodeSelection);
      expect(supportsPastedEmbedPlayback(url)).toBe(false);
    }
    expect(blocks(view).map((block) => [block.type, block.attrs?.url, block.attrs?.provider ?? ""])).toEqual(
      addresses.map((url) => ["core/embed", url, ""]),
    );
  });

  it("出版物的公开分享地址粘贴为带来源的嵌入区块", () => {
    const view = open();
    const addresses = [
      ["canva", "https://www.canva.com/design/DAExample/ShareCode/view?utm_source=share"],
      ["issuu", "https://www.issuu.com/publisher/docs/%73ummer-issue/"],
      ["scribd", "https://scribd.com/doc/12345/Example%2FDocument"],
      ["pinterest", "https://au.pinterest.com.au/pin/12345/?share=1"],
      ["amazon-kindle", "http://www.amazon.com:80/Book-Title/dp/b012345678#preview"],
    ] as const;
    for (const url of [
      "https://www.canva.com/design/DAExample/ShareCode/edit",
      "https://www.canva.com/design/DAExample",
      "https://issuu.com/publisher/docs",
      "https://issuu.com/publisher/docs/issue/page/2",
      "https://scribd.com/embeds/12345/content",
      "https://www.scribd.com:8080/document/12345",
      "https://www.pinterest.com/pin/example",
      "https://www.pinterest.com.example.test/pin/12345",
      "https://pin.it/12345",
      "https://www.amazon.co.uk/dp/B012345678",
      "https://author@www.amazon.com/dp/B012345678",
    ]) expect(embedUrlOf(url), url).toBeNull();
    for (const [provider, url] of addresses) {
      expect(paste(view, url), provider).toBe(true);
      expect(view.state.selection).toBeInstanceOf(NodeSelection);
      expect(supportsPastedEmbedPlayback(url)).toBe(true);
    }
    expect(blocks(view).map((block) => [block.attrs?.provider, block.attrs?.url])).toEqual(addresses);
  });

  it("普通文字还按原来的路走", () => {
    const view = open();
    expect(paste(view, "一句普通的话。")).toBe(false);
    expect(paste(view, "第一段\n\n第二段")).toBe(true);
    expect(blocks(view).map((block) => block.type)).toEqual(["core/paragraph", "core/paragraph"]);
  });

  it("Markdown 里带地址的一行不算嵌入", () => {
    const view = open();
    expect(paste(view, "# 标题\n\nhttps://vimeo.com/76979871")).toBe(true);
    expect(blocks(view).map((block) => block.type)).toEqual(["core/heading", "core/paragraph"]);
  });
});
