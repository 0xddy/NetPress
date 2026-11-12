/**
 * 嵌入的节点视图。说明由稳定的 figcaption 就地编辑。
 * 两组界面：
 * - 没地址（或工具栏点了「更换地址」）→ 地址、说明与帮助链接；
 *   回车嵌入、Esc 取消；地址不支持时保留作者输入，允许重试或转换为链接。
 * - 有地址 → 解析中显示加载指示，成功后把服务端按白名单生成的媒体放进预览框，
 *   先选中区块再操作远端播放器。地址后来不支持了就恢复带错误的地址表单。
 * 解析走 media.resolveEmbed。作者提交时，把同一规范地址的尺寸和来源一起写进属性。
 */
import "../../../../shared/social-embed.js";
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, TextSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import { bindingsOf, hasBindings } from "../../bindings/service";
import { canResizePublicationEmbed, isPublicationEmbedProvider, publicationEmbedSourceOf } from "../../media/publication-embed";
import { supportsEmbedPlayback, type EmbedAspect, type EmbedInfo, type EmbedPlayback } from "../../media/service";
import { isMixcloudShow, pastedVideoProviderOf, socialEmbedSourceOf, supportsPastedEmbedPlayback, visualEmbedProviderOf } from "../../paste/embed";
import {
  BINDINGS_ATTR,
  EXTRA_ATTRS,
  IGNORED_HOOKS_ATTR,
  NAME_ATTR,
  VISIBILITY_ATTR,
  nodeName,
} from "../../schema/schema";
import { findById } from "../../serialize/ids";
import { iconSvg } from "../../ui/icon";
import { safeAddress } from "../figure-html";
import { canRemoveBlock } from "../locks";
import { button, el, inChrome, selectOnMouseDown } from "./chrome";
import { EMBED_EDIT_EVENT, EMBED_STATE_EVENT, type ViewContext } from "./types";

/** 来源的中文名（服务端白名单之外的原样显示）。 */
const PROVIDERS: Readonly<Record<string, string>> = {
  get bilibili() {
    return __("Embed.Bilibili");
  },
  wordpress: "WordPress",
  youtube: "YouTube",
  get tiktok() { return __("Embed.TikTokTitle"); },
  vimeo: "Vimeo",
  spotify: "Spotify",
  soundcloud: "SoundCloud",
  get mixcloud() { return __("Embed.MixcloudTitle"); },
  get reverbnation() { return __("Embed.ReverbNationTitle"); },
  ted: "TED",
  dailymotion: "Dailymotion",
  get videopress() { return __("Embed.VideoPressTitle"); },
  get "wordpress-tv"() { return __("Embed.WordPressTvTitle"); },
  get "pocket-casts"() { return __("Embed.PocketCastsTitle"); },
  get "speaker-deck"() { return __("Embed.SpeakerDeckTitle"); },
  get flickr() { return __("Embed.FlickrTitle"); },
  get cloudup() { return __("Embed.CloudupTitle"); },
  get reddit() { return __("Embed.RedditTitle"); },
  get bluesky() { return __("Embed.BlueskyTitle"); },
  get tumblr() { return __("Embed.TumblrTitle"); },
  get twitter() { return __("Embed.XTitle"); },
  get canva() { return __("Embed.CanvaTitle"); },
  get issuu() { return __("Embed.IssuuTitle"); },
  get scribd() { return __("Embed.ScribdTitle"); },
  get pinterest() { return __("Embed.PinterestTitle"); },
  get "amazon-kindle"() { return __("Embed.KindleTitle"); },
};

/** 与前台一致，以宽高比乘 100 后的整数匹配原生比例。 */
const EMBED_ASPECTS: readonly (readonly [EmbedAspect, number, number])[] = [
  ["21-9", 233, 243],
  ["18-9", 200, 210],
  ["16-9", 178, 188],
  ["4-3", 133, 143],
  ["1-1", 100, 110],
  ["9-16", 56, 66],
  ["1-2", 50, 55],
];

/** 一次解析的结果。 */
interface Resolved {
  readonly url: string;
  readonly info: EmbedInfo | null;
  /** 解析本身出错（网络 / 服务端），不是「地址不支持」。 */
  readonly failed: boolean;
}

let uidSeq = 0;

/** 嵌入节点视图。 */
export class EmbedView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement | null;
  private releaseFrame: (() => void) | null = null;
  private readonly chrome: HTMLElement;
  private node: Node;
  private destroyed = false;
  /** 编辑态（工具栏「更换地址」打开，或自己点「更换地址」）。 */
  private editing = false;
  private draft = "";
  private error: string | null = null;
  private resolved: Resolved | null = null;
  /** 正在解析的地址。 */
  private pending: string | null = null;
  private generation = 0;
  private applying = false;
  private readonly id: string;
  private readonly helpId: string;
  private readonly errorId: string;
  private field: HTMLElement | null = null;
  private input: HTMLInputElement | null = null;
  private errorBox: HTMLElement | null = null;
  private loadingIndicator: HTMLElement | null = null;

  private readonly onEditRequest = (event: Event) => {
    const detail = (event as CustomEvent<{ readonly pos?: number }>).detail;
    const pos = this.getPos();
    if (!detail || pos === undefined || detail.pos !== pos) return;
    this.edit();
  };

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly definition: BlockDefinition = CORE_BLOCKS.find((item) => item.name === "core/embed")!,
  ) {
    this.node = node;
    this.id = String(node.attrs.id ?? "");
    const uid = ++uidSeq;
    this.helpId = `npe-embed-help-${uid}`;
    this.errorId = `npe-embed-error-${uid}`;
    this.dom = el("figure", "npe-embed np-embed");
    this.chrome = el("div", "npe-embed__body");
    selectOnMouseDown(this.chrome, view, getPos);
    this.chrome.setAttribute("contenteditable", "false");
    this.dom.appendChild(this.chrome);
    this.contentDOM = node.inlineContent ? el("figcaption", "npe-caption") : null;
    if (this.contentDOM) {
      this.contentDOM.setAttribute("aria-label", __("Embed.CaptionText"));
      this.contentDOM.dataset.placeholder = __("VideoControls.AddCaption");
      this.dom.appendChild(this.contentDOM);
    }
    this.context.events.addEventListener(EMBED_EDIT_EVENT, this.onEditRequest);
    this.render();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type || String(node.attrs.id ?? "") !== this.id) return false;
    const before = urlOf(this.node);
    const beforeProvider = providerOf(this.node);
    const changed = node.attrs !== this.node.attrs && !sameAttrs(node.attrs, this.node.attrs);
    this.node = node;
    this.dom.dataset.captionEmpty = String(!node.content.size && !bindingsOf(node).caption);
    if (changed) this.paintWrapper();
    if (this.applying) return true;
    if (!changed) return true;
    // 地址被别处改了（检查器）：退出编辑态，重新解析
    if (urlOf(node) !== before || providerOf(node) !== beforeProvider) {
      this.generation++;
      this.pending = null;
      this.resolved = null;
      this.editing = false;
      this.error = null;
      this.draft = "";
      this.render();
    }
    return true;
  }

  stopEvent(event: Event): boolean {
    // 表单里的输入与按钮自己处理，不然 ProseMirror 会抢键盘
    return (
      inChrome(event, this.chrome) &&
      event.target instanceof Element &&
      event.target.closest("button, input, a") !== null
    );
  }

  ignoreMutation(mutation: Parameters<NonNullable<NodeView["ignoreMutation"]>>[0]): boolean {
    return mutation.type !== "selection" && !this.contentDOM?.contains(mutation.target);
  }

  destroy(): void {
    this.releaseFrame?.();
    this.releaseFrame = null;
    this.destroyed = true;
    this.generation++;
    this.context.events.removeEventListener(EMBED_EDIT_EVENT, this.onEditRequest);
  }

  private url(): string {
    return urlOf(this.node);
  }

  private paintWrapper(): void {
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    this.dom.dataset.captionEmpty = String(!this.node.content.size && !bindingsOf(this.node).caption);
    const decorations = ["ProseMirror-selectednode", "npe-selected", "npe-empty", "npe-multi", "npe-editing-image-caption"]
      .filter((name) => this.dom.classList.contains(name)).join(" ");
    this.dom.className = `npe-embed np-embed ${attrs.class ?? ""} ${decorations}`;
    this.dom.style.cssText = attrs.style ?? "";
    this.paintSizing();
    this.dom.id = attrs.id ?? "";
    this.dom.dataset.block = this.definition.name;
  }

  private paintSizing(ready = this.dom.dataset.state === "ready"): void {
    const { provider, embedResizable } = this.dom.dataset;
    const value: unknown = this.node.attrs.playback;
    const info = this.resolved?.url === this.url() ? this.resolved.info : null;
    let playback: EmbedPlayback | null = null;
    if (ready && provider) {
      if (validPlayback(value, this.url(), provider)) playback = value;
      else if (info && validPlayback(info.playback, info.url, provider)) playback = info.playback;
    }
    const mixcloudShow = provider === "mixcloud" && isMixcloudShow(info?.url ?? this.url());
    const fixedPlayer = provider === "reverbnation" || (provider === "mixcloud" && !mixcloudShow) ||
      isPublicationEmbedProvider(provider ?? "");
    // Mixcloud 节目的固定高度由播放器提供，响应式时使用节目专用比例。
    const size = playback && playback.width > 0 && !mixcloudShow ? playback : null;
    const soundCloud = provider === "soundcloud";
    const visualMedia = provider === "flickr" || provider === "cloudup";
    const socialCard = provider === "reddit" || provider === "bluesky" || provider === "tumblr" || provider === "twitter";
    const richPlayer = soundCloud || provider === "speaker-deck";
    const pocketCasts = provider === "pocket-casts";
    const aspect = size && !pocketCasts && !fixedPlayer ? playbackAspect(size, richPlayer) : null;
    const lacksRatio = size ? aspect === null : soundCloud && !this.dom.classList.contains("wp-has-aspect-ratio");
    const rich = ready && !richPlayer && !fixedPlayer &&
      (mixcloudShow || pocketCasts || (playback?.kind ?? (provider === "spotify" ? "rich" : "video")) === "rich");
    const spotifyResponsive = rich && provider === "spotify" && this.node.attrs.allowResponsive !== false;
    const mixcloudResponsive = ready && mixcloudShow && this.node.attrs.allowResponsive !== false;
    this.dom.classList.toggle("np-embed--spotify-responsive", spotifyResponsive);
    this.dom.classList.toggle("np-embed--mixcloud-responsive", mixcloudResponsive);
    this.dom.classList.toggle("np-embed--rich", rich && !spotifyResponsive && !mixcloudResponsive);
    this.dom.classList.toggle("np-embed--has-size", !!size);
    this.dom.classList.toggle(
      "np-embed--fixed",
      ready && !visualMedia && !socialCard && !rich && (fixedPlayer || lacksRatio ||
        (embedResizable === "true" && this.node.attrs.allowResponsive === false)),
    );
    const style = this.dom.style;
    if (size) {
      // 原版编辑器代理上限为 600px，前台 oEmbed 为 500px。仅扩展命中宽度上限的常见视频比例。
      const previewAspect = size.width === 500 && (provider === "youtube" || provider === "vimeo")
        ? aspect?.split("-").map(Number) : undefined;
      const width = previewAspect ? 600 : size.width;
      const height = previewAspect ? Math.round(width * previewAspect[1]! / previewAspect[0]!) : size.height;
      style.setProperty("--np-embed-width", `${width}px`);
      style.setProperty("--np-embed-height", `${height}px`);
    } else {
      style.removeProperty("--np-embed-width");
      style.removeProperty("--np-embed-height");
    }
    if (aspect) style.setProperty("--np-embed-ratio", aspect.replace("-", " / "));
    else style.removeProperty("--np-embed-ratio");
  }

  private setState(
    state: "empty" | "editing" | "loading" | "ready" | "error" | "unsupported",
    resizable = false,
  ): void {
    if (state === "ready" && resizable) this.dom.dataset.embedResizable = "true";
    else delete this.dom.dataset.embedResizable;
    this.paintSizing(state === "ready");
    if (this.dom.dataset.state === state) return;
    this.dom.dataset.state = state;
    this.context.events.dispatchEvent(new Event(EMBED_STATE_EVENT));
  }

  private render(): void {
    this.paintWrapper();
    this.releaseFrame?.();
    this.releaseFrame = null;
    this.field = null;
    this.input = null;
    this.errorBox = null;
    this.loadingIndicator = null;
    this.chrome.replaceChildren();
    const url = this.url();
    if (!url || this.editing) {
      this.dom.dataset.provider = providerOf(this.node);
      this.chrome.appendChild(this.form());
      this.setState(this.editing ? "editing" : "empty");
      return;
    }
    const resolved = this.resolved?.url === url ? this.resolved : null;
    this.dom.dataset.provider = resolved?.info?.provider ?? providerOf(this.node);
    if (resolved?.info) {
      this.showFrame(resolved.info);
      return;
    }
    if (resolved) {
      this.draft = url;
      this.error = __("Embed.CannotEmbed");
      this.chrome.appendChild(this.form());
      this.setState(resolved.failed ? "error" : "unsupported");
      return;
    }
    this.showLoading();
    this.setState("loading");
    this.resolve();
  }

  /** 地址表单。 */
  private form(): HTMLElement {
    const field = el("div", "npe-embed__placeholder");
    const label = el("div", "npe-embed__label");
    const variation = this.definition.variations?.find((item) => item.attributes.provider === providerOf(this.node));
    label.append(iconSvg(variation?.icon ?? "embed", 24), el("strong", undefined, variation?.title ?? __("Embed.EmbedURL")));
    const description = el("p", "npe-embed__description", __("Embed.PasteContentLink"));
    description.id = this.helpId;
    field.append(label, description);
    const row = el("form", "npe-embed__form");
    row.addEventListener("submit", (event) => {
      event.preventDefault();
      void this.submit();
    });
    const input = el("input", "np-input np-input--sm");
    input.type = "url";
    input.value = this.draft;
    input.readOnly = !this.view.editable || !!bindingsOf(this.node).url || !!bindingsOf(this.node).provider;
    if (!input.readOnly && !this.url()) input.setAttribute("data-npe-insert-focus", "");
    input.placeholder = __("Embed.EnterURLToEmbed");
    input.setAttribute("aria-label", __("Embed.EmbedURL"));
    input.setAttribute("aria-describedby", this.helpId);
    input.addEventListener("input", () => {
      this.draft = input.value;
      this.generation++;
      this.pending = null;
      this.hideLoading();
      this.setState(this.editing ? "editing" : "empty");
      this.setError(null);
    });
    input.addEventListener("keydown", (event) => {
      if (event.isComposing) return;
      if (event.key === "Enter") {
        event.preventDefault();
        row.requestSubmit();
      } else if (event.key === "Escape" && this.editing) {
        event.preventDefault();
        this.cancel();
      }
    });
    row.appendChild(input);
    const submit = el("button", "np-btn np-btn--sm np-btn--primary", __("Embed.Embed"));
    submit.type = "submit";
    submit.disabled = input.readOnly;
    row.appendChild(submit);
    field.appendChild(row);
    const help = el("a", "npe-embed__help", __("Embed.LearnMoreAboutEmbeds"));
    help.href = "https://wordpress.org/documentation/article/embeds/";
    help.target = "_blank";
    help.rel = "noopener";
    help.appendChild(iconSvg("external", 12));
    field.appendChild(help);
    this.field = field;
    this.input = input;
    if (this.error) this.setError(this.error);
    return field;
  }

  private showLoading(): void {
    if (this.field) this.field.hidden = true;
    const indicator = el("div", "npe-embed__loading");
    indicator.setAttribute("role", "status");
    const spinner = el("span", "np-spinner");
    spinner.setAttribute("aria-hidden", "true");
    indicator.append(spinner, el("span", "np-sr", __("Embed.LoadingPreview")));
    this.loadingIndicator = indicator;
    this.chrome.appendChild(indicator);
  }

  private hideLoading(): void {
    if (this.field) this.field.hidden = false;
    this.loadingIndicator?.remove();
    this.loadingIndicator = null;
  }

  /** 预览框使用服务端生成的媒体标记。 */
  private showFrame(info: EmbedInfo): void {
    const frame = el("div", "npe-embed__frame");
    frame.innerHTML = info.html;
    const iframe = frame.querySelector("iframe");
    const publication = isPublicationEmbedProvider(info.provider);
    if (publication) frame.classList.add("npe-embed__frame--publication");
    const socialCard = iframe?.dataset.npSocialEmbed === info.provider;
    if (socialCard && iframe) {
      frame.classList.add("npe-embed__frame--social");
      // 先把焦点留在画布，原帖备用链接仍可访问。
      iframe.tabIndex = -1;
    }
    const discovered = info.provider === "oembed";
    const photo = discovered || info.provider === "flickr" || info.provider === "cloudup"
      ? frame.querySelector("a > img")?.closest("a") : null;
    const album = info.provider === "flickr" && iframe?.classList.contains("np-flickr-album");
    if (photo || album || (discovered && !iframe)) frame.classList.add("npe-embed__frame--intrinsic");
    const previewLink = photo ?? (discovered ? frame.querySelector("a") : null);
    if (previewLink) {
      // 预览链接保留在标记中，画布中的点击只用于选块。
      previewLink.tabIndex = -1;
      frame.addEventListener("auxclick", (event) => event.preventDefault());
    }
    if (discovered || info.provider === "wordpress") this.connectFrame(frame, discovered);
    if (info.provider !== "wordpress") {
      // 让选块的整个点击留在画布，避免按下后鼠标抬起落入刚启用的 iframe。
      frame.addEventListener("mousedown", (event) => {
        if (event.button !== 0) return;
        event.preventDefault();
        event.stopPropagation();
      });
      frame.addEventListener("click", (event) => {
        if (previewLink) event.preventDefault();
        if (event.button !== 0) return;
        const pos = this.getPos();
        if (pos === undefined) return;
        event.stopPropagation();
        this.view.dispatch(this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)));
        this.view.focus();
      });
    }
    const resizable = publication ? !!iframe && canResizePublicationEmbed(info.provider) :
      info.provider !== "bluesky" && (!!photo || !!iframe && (
        info.provider === "wordpress" || info.provider === "spotify" || info.provider === "pocket-casts" ||
        info.provider === "mixcloud" || info.provider === "reverbnation" || hasIntrinsicSize(iframe)));
    this.chrome.appendChild(frame);
    this.setState("ready", resizable);
  }

  /** 沙箱预览只接收本框的高度消息；链接消息不触发编辑器导航。 */
  private connectFrame(frame: HTMLElement, discovered: boolean): void {
    const iframe = frame.querySelector<HTMLIFrameElement>("iframe.wp-embedded-content[data-secret]");
    const secret = iframe?.dataset.secret;
    const host = this.dom.ownerDocument.defaultView;
    if (!iframe || !secret || !host) return;
    iframe.setAttribute("sandbox", "allow-scripts");
    const ready = () => iframe.contentWindow?.postMessage({ message: "ready", secret }, "*");
    const receive = (event: MessageEvent<unknown>) => {
      const source = iframe.contentWindow;
      if (!source || event.source !== source || !event.data || typeof event.data !== "object") return;
      const data = event.data as Record<string, unknown>;
      if (data.secret !== secret || data.message !== "height" ||
          typeof data.value !== "number" || !Number.isFinite(data.value)) return;
      const height = Math.max(200, Math.min(1000, data.value));
      iframe.style.setProperty("--npe-embed-frame-height", `${height}px`);
      if (discovered) frame.classList.add("npe-embed__frame--reported-height");
      const quote = iframe.previousElementSibling;
      if (iframe.dataset.npEmbedFallback === "true" && quote?.matches("blockquote.wp-embedded-content") &&
          quote.getAttribute("data-secret") === secret) {
        iframe.style.removeProperty("position");
        iframe.style.removeProperty("visibility");
        quote.setAttribute("hidden", "");
      }
    };
    iframe.addEventListener("load", ready);
    host.addEventListener("message", receive);
    this.releaseFrame = () => {
      iframe.removeEventListener("load", ready);
      host.removeEventListener("message", receive);
    };
  }

  /** 有地址但还没解析过：解析一次。 */
  private resolve(): void {
    const url = this.url();
    if (!url || this.pending === url || this.resolved?.url === url) return;
    this.pending = url;
    const generation = ++this.generation;
    if (!safeAddress(url)) {
      this.pending = null;
      this.resolved = { url, info: null, failed: false };
      this.render();
      return;
    }
    const publication = publicationEmbedSourceOf(url);
    const provider = publication?.provider ?? visualEmbedProviderOf(url) ?? providerOf(this.node);
    const socialSource = socialEmbedSourceOf(url);
    const verify = provider
      ? supportsEmbedPlayback(provider) && !validPlayback(this.node.attrs.playback, url, provider)
      : supportsPastedEmbedPlayback(url);
    const media = this.context.media;
    void (verify ? media.resolveEmbed(url, true) : media.resolveEmbed(url))
      .then((info) => {
        if (!this.current(generation, url)) return;
        this.pending = null;
        this.resolved = { url, info, failed: false };
        if (info && publication?.provider === info.provider && publication.url === info.url)
          this.savePastedPlayback(url, info);
        if (info && !provider) {
          if (pastedVideoProviderOf(url) === info.provider) this.savePastedPlayback(url, info);
          if (socialSource?.provider === info.provider && socialSource.url === info.url) {
            const target = this.target();
            // 粘贴保留分享地址，只补写服务端确认的来源。
            if (target && !providerOf(target.node)) this.setAttrs({ provider: info.provider }, false);
          }
        }
        this.render();
      })
      .catch(() => {
        if (!this.current(generation, url)) return;
        this.pending = null;
        this.resolved = { url, info: null, failed: true };
        this.render();
      });
  }

  /** 粘贴保留原分享地址，播放器尺寸随区块一起保存。 */
  private savePastedPlayback(url: string, info: EmbedInfo): void {
    const target = this.target();
    if (!target) return;
    const provider = providerOf(target.node);
    if (provider && provider !== info.provider) return;
    const publication = isPublicationEmbedProvider(info.provider);
    const current: unknown = target.node.attrs.playback;
    const playback = info.playback;
    const patch: Record<string, unknown> = {};
    if (this.definition.attributes.playback && validPlayback(playback, info.url, info.provider) && playback.width > 0 &&
        (publication ? !validPlayback(current, url, info.provider) : current == null && playback.kind === "video")) {
      const { width, height, kind } = playback;
      patch.playback = { url, width, height, kind };
    }
    if (!provider && (publication || patch.playback)) patch.provider = info.provider;
    if (Object.keys(patch).length > 0) this.setAttrs(patch, false);
  }

  /** 进编辑态：预填当前地址并聚焦。 */
  private edit(): void {
    if (!this.view.editable || bindingsOf(this.node).url || bindingsOf(this.node).provider) return;
    this.generation++;
    this.pending = null;
    this.draft = this.url();
    this.editing = true;
    this.error = null;
    this.render();
    this.input?.focus();
    this.input?.select();
  }

  private cancel(): void {
    this.generation++;
    this.pending = null;
    this.editing = false;
    this.error = null;
    this.draft = "";
    this.render();
    this.view.focus();
  }

  /** 提交地址：解析得到才写进属性；不支持 / 出错都留在表单里。 */
  private async submit(): Promise<void> {
    const url = this.draft.trim();
    if (!url || this.pending === url) return;
    if (!safeAddress(url)) {
      this.setError(__("Embed.InvalidURL"));
      return;
    }
    const target = this.target();
    if (!this.view.editable || !target || bindingsOf(target.node).url || bindingsOf(target.node).provider) return;
    const original = urlOf(target.node);
    const generation = ++this.generation;
    this.pending = url;
    this.setError(null);
    const active = this.dom.ownerDocument.activeElement;
    const restoreFocus = this.field?.contains(active) ?? false;
    this.setState("loading");
    this.showLoading();
    try {
      const provider = visualEmbedProviderOf(url);
      const media = this.context.media;
      const info = await (provider === "flickr" || provider === "cloudup" || socialEmbedSourceOf(url)
        ? media.resolveEmbed(url) : media.resolveEmbed(url, true));
      if (!this.current(generation, original)) return;
      this.pending = null;
      if (!info || !safeAddress(info.url)) {
        this.setState("unsupported");
        this.setError(__("Embed.CannotEmbed"));
        return;
      }
      const previous = this.node.attrs;
      const changedUrl = original !== info.url;
      const sameSource = !changedUrl || (this.resolved?.url === original && this.resolved.info?.url === info.url);
      const patch: Record<string, unknown> = { url: info.url, provider: info.provider };
      if (this.definition.attributes.playback) {
        let playback = info.playback;
        if (!validPlayback(playback, info.url, info.provider))
          playback = changedUrl && sameSource && validPlayback(previous.playback, original, info.provider)
            ? previous.playback : null;
        if (playback) {
          const { width, height, kind } = playback;
          patch.playback = { url: info.url, width, height, kind };
        } else if (changedUrl) {
          patch.playback = null;
        }
      }
      if (original && !sameSource && typeof previous.className === "string") {
        const classes = previous.className.trim().split(/\s+/);
        const kept = classes.filter((token) => token !== "wp-has-aspect-ratio" &&
          !EMBED_ASPECTS.some(([aspect]) => token === `wp-embed-aspect-${aspect}`));
        if (kept.length !== classes.length) patch.className = kept.join(" ") || null;
      }
      if (!this.setAttrs(patch)) {
        this.setState(this.editing ? "editing" : "empty");
        return;
      }
      this.resolved = { url: info.url, info, failed: false };
      this.editing = false;
      this.error = null;
      this.draft = "";
      this.render();
      this.context.announce(sprintf(__("Embed.Embedded"), providerLabel(info.provider)));
    } catch {
      if (!this.current(generation, original)) return;
      this.pending = null;
      this.setState("error");
      this.setError(__("Embed.CannotEmbed"));
    } finally {
      if (generation === this.generation && this.loadingIndicator) {
        this.hideLoading();
        if (restoreFocus && this.dom.ownerDocument.activeElement === this.dom.ownerDocument.body)
          this.input?.focus();
      }
    }
  }

  /** 错误行就地改（别重画表单，不然输入框的焦点就丢了）。 */
  private setError(text: string | null): void {
    this.error = text;
    if (this.errorBox) {
      this.errorBox.remove();
      this.errorBox = null;
    }
    if (text && this.field) {
      const box = el("div", "npe-embed__error");
      box.id = this.errorId;
      const message = el("p", "np-field-error", text);
      message.setAttribute("role", "alert");
      box.appendChild(message);
      if (this.draft.trim()) {
        const actions = el("div", "npe-embed__actions");
        actions.appendChild(
          button({ label: __("Embed.Retry"), onClick: () => void this.submit() }),
        );
        const convert = button({ label: __("Embed.ConvertToLink"), onClick: () => this.convert() });
        convert.disabled = !this.replacement();
        actions.appendChild(convert);
        box.appendChild(actions);
      }
      this.field.appendChild(box);
      this.errorBox = box;
    }
    if (!this.input) return;
    if (text) {
      this.input.setAttribute("aria-invalid", "true");
      this.input.setAttribute("aria-describedby", `${this.errorId} ${this.helpId}`);
    } else {
      this.input.removeAttribute("aria-invalid");
      this.input.setAttribute("aria-describedby", this.helpId);
    }
  }

  private target(): { node: Node; pos: number } | null {
    if (this.destroyed || !this.id) return null;
    const target = findById(this.view.state.doc, this.id);
    return target?.node.type === this.node.type ? target : null;
  }

  /** 位置可移动，但当前区块、原地址和本次请求必须仍然对应。 */
  private current(generation: number, original: string): boolean {
    const target = this.target();
    return generation === this.generation && !!target && urlOf(target.node) === original;
  }

  private setAttrs(patch: Record<string, unknown>, addToHistory = true): boolean {
    const target = this.target();
    if (!this.view.editable || !target || bindingsOf(target.node).url || bindingsOf(target.node).provider) return false;
    const { node, pos } = target;
    const tr = this.view.state.tr;
    if (addToHistory) tr.setNodeMarkup(pos, undefined, { ...node.attrs, ...patch });
    else {
      // 属性步骤不替换节点边界，保留正在选中的区块和正文选区。
      for (const [name, value] of Object.entries(patch)) tr.setNodeAttribute(pos, name, value);
      tr.setMeta("addToHistory", false);
    }
    this.applying = true;
    try {
      this.view.dispatch(tr);
    } finally {
      this.applying = false;
    }
    const current = this.target();
    return (
      !!current &&
      Object.entries(patch).every(([name, value]) => current.node.attrs[name] === value)
    );
  }

  private replacement(): { node: Node; pos: number; end: number } | null {
    const target = this.target();
    const url = this.draft.trim();
    if (
      !target ||
      !this.view.editable ||
      !safeAddress(url, true) ||
      hasBindings(target.node) ||
      !canRemoveBlock(this.view.state, target.pos)
    )
      return null;
    const { schema } = this.view.state;
    const paragraph = schema.nodes[nodeName("core/paragraph")];
    const link = schema.marks.link;
    if (!paragraph || !link) return null;
    const retained = Object.fromEntries(
      ["id", "lock", NAME_ATTR, VISIBILITY_ATTR, BINDINGS_ATTR, EXTRA_ATTRS, IGNORED_HOOKS_ATTR]
        .map((name) => [name, target.node.attrs[name]])
        .filter(([, value]) => value !== undefined),
    );
    const node = paragraph.createChecked(retained, schema.text(url, [link.create({ href: url })]));
    const $pos = this.view.state.doc.resolve(target.pos);
    if (!$pos.parent.canReplaceWith($pos.index(), $pos.index() + 1, paragraph)) return null;
    return { node, pos: target.pos, end: target.pos + target.node.nodeSize };
  }

  private convert(): void {
    const replacement = this.replacement();
    if (!replacement) return;
    this.generation++;
    const tr = closeHistory(this.view.state.tr).replaceWith(
      replacement.pos,
      replacement.end,
      replacement.node,
    );
    tr.setSelection(TextSelection.create(tr.doc, replacement.pos + 1));
    this.view.dispatch(tr.scrollIntoView());
    this.view.focus();
  }
}

function urlOf(node: Node): string {
  return typeof node.attrs.url === "string" ? node.attrs.url : "";
}

function providerOf(node: Node): string {
  return typeof node.attrs.provider === "string" ? node.attrs.provider : "";
}

function validPlayback(value: unknown, url: string, provider: string): value is EmbedPlayback {
  if ((provider !== "oembed" && !supportsEmbedPlayback(provider)) || !value || typeof value !== "object") return false;
  const { url: source, width, height, kind } = value as Partial<EmbedPlayback>;
  return source === url && (kind === "video" || kind === "rich") &&
    typeof width === "number" && typeof height === "number" &&
    ((width === 0 && height === 0) ||
      (Number.isInteger(width) && Number.isInteger(height) &&
        width > 0 && width <= 4096 && height > 0 && height <= 4096));
}

function playbackAspect(playback: EmbedPlayback, allowRich: boolean): EmbedAspect | null {
  if (!allowRich && playback.kind !== "video") return null;
  const ratio = (100 * playback.width) / playback.height;
  const rounded = Math.round(ratio);
  // .NET 的 Math.Round 在正中间时取偶数。
  const matched = ratio === rounded - 0.5 && rounded % 2 === 1 ? rounded - 1 : rounded;
  return EMBED_ASPECTS.find(([, min, max]) => matched >= min && matched <= max)?.[0] ?? null;
}

function hasIntrinsicSize(iframe: HTMLIFrameElement | null): boolean {
  return !!iframe && ["width", "height"].every((name) => {
    const value = iframe.getAttribute(name)?.trim() ?? "";
    const size = Number(value);
    return /^\d+$/.test(value) && Number.isSafeInteger(size) && size > 0;
  });
}

/** 来源标签。 */
export function providerLabel(provider: string): string {
  return PROVIDERS[provider] ?? (provider || __("Embed.Embed"));
}

function sameAttrs(a: Record<string, unknown>, b: Record<string, unknown>): boolean {
  const keys = Object.keys(a);
  if (keys.length !== Object.keys(b).length) return false;
  return keys.every((key) => a[key] === b[key]);
}

/** 工厂（给 nodeViews 表）。 */
export function embedView(context: ViewContext, definition?: BlockDefinition) {
  return (node: Node, view: EditorView, getPos: () => number | undefined) =>
    new EmbedView(node, view, getPos, context, definition);
}
