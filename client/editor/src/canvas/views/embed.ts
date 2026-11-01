/**
 * 嵌入的节点视图（第 7 周）。原子区块，没有 contentDOM。
 * 两组界面：
 * - 没地址（或工具栏点了「更换地址」）→ 一行地址表单：输入框 + 「嵌入」，编辑时多一个「取消」；
 *   回车嵌入、Esc 取消；地址不支持时在输入框下挂一行错误，表单不关。
 * - 有地址 → 头一行是来源 / 标题 / 地址，下面是预览框：服务端按白名单生成的 iframe 原样放进去，
 *   iframe 不接鼠标（点一下选中这一块）。地址后来不支持了就换成提示条 + 「更换地址」。
 * 解析走 media.resolveEmbed（服务端 /embeds 才是最终裁判），结果缓存在视图里，属性只存 url 与 provider。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView, NodeView } from "prosemirror-view";
import type { EmbedInfo } from "../../media/service";
import { button, el, inChrome, notice, selectOnMouseDown } from "./chrome";
import { EMBED_EDIT_EVENT, type ViewContext } from "./types";

/** 来源的中文名（服务端白名单之外的原样显示）。 */
const PROVIDERS: Readonly<Record<string, string>> = {
  get bilibili() {
    return __("Embed.Bilibili");
  },
  youtube: "YouTube",
  vimeo: "Vimeo",
};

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
  private submitting = false;
  private readonly helpId: string;
  private readonly errorId: string;
  private field: HTMLElement | null = null;
  private input: HTMLInputElement | null = null;
  private errorBox: HTMLElement | null = null;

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
  ) {
    this.node = node;
    const uid = ++uidSeq;
    this.helpId = `npe-embed-help-${uid}`;
    this.errorId = `npe-embed-error-${uid}`;
    this.dom = el("figure", "npe-embed np-embed");
    this.chrome = el("div", "npe-embed__body");
    selectOnMouseDown(this.chrome, view, getPos);
    this.chrome.setAttribute("contenteditable", "false");
    this.dom.appendChild(this.chrome);
    this.context.events.addEventListener(EMBED_EDIT_EVENT, this.onEditRequest);
    this.render();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    const before = urlOf(this.node);
    const changed = node.attrs !== this.node.attrs && !sameAttrs(node.attrs, this.node.attrs);
    this.node = node;
    if (!changed) return true;
    // 地址被别处改了（检查器）：退出编辑态，重新解析
    if (urlOf(node) !== before) {
      this.editing = false;
      this.error = null;
    }
    this.render();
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

  ignoreMutation(): boolean {
    return true;
  }

  destroy(): void {
    this.destroyed = true;
    this.context.events.removeEventListener(EMBED_EDIT_EVENT, this.onEditRequest);
  }

  private url(): string {
    return urlOf(this.node);
  }

  private render(): void {
    this.field = null;
    this.input = null;
    this.errorBox = null;
    this.chrome.replaceChildren();
    const url = this.url();
    if (!url || this.editing) {
      this.dom.dataset.state = this.editing ? "editing" : "empty";
      this.dom.dataset.provider = providerOf(this.node);
      this.chrome.appendChild(this.form());
      return;
    }
    const resolved = this.resolved?.url === url ? this.resolved : null;
    this.dom.dataset.state = resolved
      ? resolved.info
        ? "ready"
        : resolved.failed
          ? "error"
          : "unsupported"
      : "loading";
    this.dom.dataset.provider = resolved?.info?.provider ?? providerOf(this.node);
    if (resolved && !resolved.info) {
      this.chrome.appendChild(
        notice({
          tone: "warning",
          text: resolved.failed
            ? __("Embed.CouldNotLoadThePreviewPleaseTryAgainLater")
            : __("Embed.ThisURLIsNoLongerSupported"),
          actions: [{ label: __("Embed.ChangeURL"), onClick: () => this.edit() }],
        }),
      );
      return;
    }
    this.chrome.appendChild(this.head(resolved?.info ?? null));
    this.chrome.appendChild(this.frame(resolved?.info ?? null));
    this.resolve();
  }

  /** 地址表单。 */
  private form(): HTMLElement {
    const field = el("div", "np-field");
    const row = el("div", "npe-embed__form");
    const input = el("input", "np-input np-input--sm");
    input.type = "url";
    input.value = this.draft;
    input.placeholder = __("Embed.PasteVideoURL");
    input.setAttribute("aria-label", __("Embed.EmbedURL"));
    input.setAttribute("aria-describedby", this.helpId);
    input.addEventListener("input", () => {
      this.draft = input.value;
    });
    input.addEventListener("keydown", (event) => {
      if (event.key === "Enter") {
        event.preventDefault();
        void this.submit();
      } else if (event.key === "Escape" && this.editing) {
        event.preventDefault();
        this.cancel();
      }
    });
    row.appendChild(input);
    row.appendChild(
      button({ label: __("Embed.Embed"), primary: true, onClick: () => void this.submit() }),
    );
    if (this.editing)
      row.appendChild(button({ label: __("Common.Cancel"), onClick: () => this.cancel() }));
    field.appendChild(row);
    const help = el("p", "np-help", __("Embed.SupportsBilibiliYouTubeAndVimeo"));
    help.id = this.helpId;
    field.appendChild(help);
    this.field = field;
    this.input = input;
    if (this.error) this.setError(this.error);
    return field;
  }

  /** 头一行：来源 + 标题 + 地址。 */
  private head(info: EmbedInfo | null): HTMLElement {
    const head = el("div", "npe-embed__head");
    const provider = info?.provider ?? providerOf(this.node);
    head.appendChild(el("span", "npe-embed__provider", providerLabel(provider)));
    if (info?.title) head.appendChild(el("span", "npe-embed__title", info.title));
    head.appendChild(el("span", "npe-embed__url", this.url()));
    return head;
  }

  /** 预览框：服务端生成的 iframe，或「正在加载预览…」。 */
  private frame(info: EmbedInfo | null): HTMLElement {
    const frame = el("div", "npe-embed__frame");
    if (!info) {
      frame.appendChild(el("p", "npe-embed__loading", __("Embed.LoadingPreview")));
      frame.setAttribute("role", "status");
      return frame;
    }
    // 服务端按白名单生成的 iframe：原样放进来
    frame.innerHTML = info.html;
    return frame;
  }

  /** 有地址但还没解析过：解析一次。 */
  private resolve(): void {
    const url = this.url();
    if (!url || this.pending === url || this.resolved?.url === url) return;
    this.pending = url;
    void this.context.media
      .resolveEmbed(url)
      .then((info) => {
        if (this.destroyed || this.pending !== url) return;
        this.pending = null;
        this.resolved = { url, info, failed: false };
        this.render();
      })
      .catch(() => {
        if (this.destroyed || this.pending !== url) return;
        this.pending = null;
        this.resolved = { url, info: null, failed: true };
        this.render();
      });
  }

  /** 进编辑态：预填当前地址并聚焦。 */
  private edit(): void {
    this.draft = this.url();
    this.editing = true;
    this.error = null;
    this.render();
    this.input?.focus();
    this.input?.select();
  }

  private cancel(): void {
    this.editing = false;
    this.error = null;
    this.draft = "";
    this.render();
    this.view.focus();
  }

  /** 提交地址：解析得到才写进属性；不支持 / 出错都留在表单里。 */
  private async submit(): Promise<void> {
    if (this.submitting) return;
    const url = this.draft.trim();
    if (!url) {
      this.setError(__("Embed.EnterAURLFirst"));
      return;
    }
    this.submitting = true;
    this.setError(null);
    try {
      const info = await this.context.media.resolveEmbed(url);
      if (this.destroyed) return;
      if (!info) {
        this.setError(__("Embed.ThisAddressIsNotSupportedOnlyBilibiliYouTubeAndVimeo"));
        return;
      }
      this.resolved = { url: info.url, info, failed: false };
      this.editing = false;
      this.error = null;
      this.draft = "";
      this.setAttrs({ url: info.url, provider: info.provider });
      this.render();
      this.context.announce(sprintf(__("Embed.Embedded"), providerLabel(info.provider)));
    } catch {
      if (this.destroyed) return;
      this.setError(__("Embed.CouldNotResolveThisURLTryAgainLater"));
    } finally {
      this.submitting = false;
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
      const box = el("div", "np-field-error", text);
      box.id = this.errorId;
      box.setAttribute("role", "alert");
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

  private setAttrs(patch: Record<string, unknown>): void {
    const pos = this.getPos();
    if (pos === undefined) return;
    const node = this.view.state.doc.nodeAt(pos);
    if (!node) return;
    this.view.dispatch(
      this.view.state.tr.setNodeMarkup(pos, undefined, { ...node.attrs, ...patch }),
    );
  }
}

function urlOf(node: Node): string {
  return typeof node.attrs.url === "string" ? node.attrs.url : "";
}

function providerOf(node: Node): string {
  return typeof node.attrs.provider === "string" ? node.attrs.provider : "";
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
export function embedView(context: ViewContext) {
  return (node: Node, view: EditorView, getPos: () => number | undefined) =>
    new EmbedView(node, view, getPos, context);
}
