/**
 * 自动保存（38 第 9 周「自动保存只发区块树」）：编辑器自己管，不再让 npui 把整张表单 POST 出去。
 * - 文档 / 标题 / 摘要有改动后停 10 秒发一次 `POST {apiBase}/content/{type}/{id}/autosave`，体只带 title / excerpt / body（区块树）；
 * - 同样的内容不重复发（按序列化后的载荷比）；
 * - 结果写进页面的 `[data-np-autosave-status]`（「已自动保存 HH:mm」/「自动保存失败」）；
 * - `flush()` 给「预览」与冲突对话框用：立刻把手头的改动存上；
 * - 正文模式切到「纯文本」时停下（纯文本框的内容由表单提交，编辑器的树不是最新的）；表单正式提交时取消排着的那次。
 * 新建（还没有 id）的内容没有自动保存，与之前的行为一致。
 */
import { ApiError, isAbortError, readApiError, sprintf, __ } from "@netpress/editor-sdk";
import type { BlockTree } from "@netpress/editor-sdk";
import type { MountContext } from "../context";

export interface AutosaveOptions {
  readonly context: MountContext;
  readonly content: { readonly id: number; readonly type: string };
  readonly getTree: () => BlockTree;
  /** 编辑表单（标题、摘要、模式都在里面）；没有就只发区块树。 */
  readonly form?: HTMLFormElement | null | undefined;
  /** 状态文字放哪（页头的「已自动保存 17:03」）。 */
  readonly status?: HTMLElement | null | undefined;
  /** 读屏播报（状态文字看不见的时候也要知道存上了没）。 */
  readonly announce?: ((text: string) => void) | undefined;
  /** 停多久发（毫秒），缺省 10 秒。 */
  readonly delay?: number | undefined;
  readonly fetcher?: typeof fetch | undefined;
  readonly now?: (() => Date) | undefined;
  /** 标题、摘要与字段从哪取（区块编辑页没有表单，由外壳给）；不给就读表单里的输入框。 */
  readonly getFields?:
    (() => {
      readonly title?: string;
      readonly excerpt?: string | null;
      readonly fields?: Readonly<Record<string, unknown>> | undefined;
      readonly customFields?: Readonly<Record<string, readonly string[]>>;
      readonly version?: number | null | undefined;
    }) | undefined;
  /** 开始发 / 发完（外壳的「正在保存…」）。 */
  readonly onState?: ((saving: boolean, ok: boolean, error?: string) => void) | undefined;
  /** 有尚未提交的编辑草稿时暂缓；不得在后台夺取输入焦点。 */
  readonly beforeSave?: (() => boolean) | undefined;
}

export interface AutosaveFlushOptions {
  /** 显式覆盖本次备份使用的已解析声明字段（例如冲突对话框备份）。 */
  readonly fields?: Readonly<Record<string, unknown>> | undefined;
  /** 显式覆盖本次备份比较基准版本号（例如冲突对话框已观察到的最新服务端版本）。 */
  readonly version?: number | undefined;
}

export interface Autosave {
  /** 有改动了（画布每个改文档的事务、标题 / 摘要每次输入都调）。 */
  markChanged(): void;
  /** 立刻保存尚未发送的改动；返回当前载荷是否已有成功的自动保存。 */
  flush(options?: AutosaveFlushOptions): Promise<boolean>;
  /** 有没有还没发的改动。 */
  readonly pending: boolean;
  /** 现在归不归编辑器管（正文是区块模式）。 */
  readonly active: boolean;
  destroy(): void;
}

/** 缺省的停顿时间。 */
export const AUTOSAVE_DELAY = 10_000;

/** 页面上与自动保存相关的几个元素（与 ContentEdit.razor 的 id / 属性一致）。 */
export const AUTOSAVE_SELECTORS = {
  title: "#np-edit-title",
  excerpt: "#np-edit-excerpt",
  mode: "input[name=mode]",
  status: "[data-np-autosave-status]",
  /** 表单上这个属性 = editor 时 npui 的整表单自动保存让路。 */
  owner: "npAutosaveOwner",
} as const;

function hhmm(date: Date): string {
  return `${String(date.getHours()).padStart(2, "0")}:${String(date.getMinutes()).padStart(2, "0")}`;
}

function showStatus(status: HTMLElement | null, text: string): void {
  if (!status) return;
  status.textContent = text;
  status.hidden = false;
}

const failedMessage = () => __("Autosave.AutosaveFailedPleaseTryAgainLater");

/** 建自动保存。 */
export function createAutosave(options: AutosaveOptions): Autosave {
  const { context, content, form } = options;
  const delay = options.delay ?? AUTOSAVE_DELAY;
  const fetcher = options.fetcher ?? ((input, init) => fetch(input, init));
  const now = options.now ?? (() => new Date());
  const status =
    options.status ?? form?.querySelector<HTMLElement>(AUTOSAVE_SELECTORS.status) ?? null;
  let timer: ReturnType<typeof setTimeout> | null = null;
  let dirty = false;
  let lastSaved: string | null = null;
  let inflight: Promise<boolean> | null = null;
  let destroyed = false;
  let submittedDuringSave = false;

  const field = (selector: string): HTMLInputElement | HTMLTextAreaElement | null =>
    form?.querySelector<HTMLInputElement | HTMLTextAreaElement>(selector) ?? null;
  const isBlocksMode = (): boolean => {
    const checked = form?.querySelector<HTMLInputElement>(`${AUTOSAVE_SELECTORS.mode}:checked`);
    return !checked || checked.value !== "text";
  };
  const say = (text: string) => {
    if (destroyed) return;
    options.announce?.(text);
    showStatus(status, text);
  };
  const state = (saving: boolean, ok: boolean, error?: string) => {
    if (!destroyed) options.onState?.(saving, ok, error);
  };
  const claim = () => {
    if (!form) return;
    if (isBlocksMode()) form.dataset[AUTOSAVE_SELECTORS.owner] = "editor";
    else delete form.dataset[AUTOSAVE_SELECTORS.owner];
  };

  const payload = (overrides?: AutosaveFlushOptions) => {
    const given = options.getFields?.();
    const fields = overrides?.fields !== undefined ? overrides.fields : given?.fields;
    const version = overrides?.version !== undefined ? overrides.version : given?.version;
    return {
      title: given ? given.title : (field(AUTOSAVE_SELECTORS.title)?.value ?? undefined),
      excerpt: given
        ? (given.excerpt ?? undefined)
        : (field(AUTOSAVE_SELECTORS.excerpt)?.value ?? undefined),
      body: options.getTree(),
      ...(fields === undefined ? {} : { fields }),
      ...(given?.customFields === undefined ? {} : { customFields: given.customFields }),
      ...(typeof version === "number" && version >= 0 ? { version } : {}),
    };
  };

  const save = (overrides?: AutosaveFlushOptions): Promise<boolean> => {
    if (inflight) return inflight;
    if (!isBlocksMode()) return Promise.resolve(false);
    if (options.beforeSave && !options.beforeSave()) return Promise.resolve(false);
    const body = payload(overrides);
    const key = JSON.stringify(body);
    dirty = false;
    if (key === lastSaved) {
      state(false, true);
      return Promise.resolve(true);
    }
    submittedDuringSave = false;
    let failed = false;
    inflight = (async () => {
      state(true, true);
      try {
        let response: Response;
        try {
          response = await fetcher(
            `${context.apiBase}/content/${content.type}/${content.id}/autosave`,
            {
              method: "POST",
              credentials: "same-origin",
              headers: {
                "Content-Type": "application/json",
                Accept: "application/json",
                [context.csrf.header]: context.csrf.token,
              },
              body: key,
            },
          );
        } catch (error) {
          if (isAbortError(error)) throw error;
          throw new ApiError(__("Service.NetworkUnavailablePleaseTryAgainLater"), 0, {
            code: "network.unavailable", cause: error,
          });
        }
        if (!response.ok) throw await readApiError(response, failedMessage(), __("Errors.Reference"));
        lastSaved = key;
        say(sprintf(__("Autosave.Autosaved"), hhmm(now())));
        state(false, true);
        return true;
      } catch (error) {
        failed = true;
        if (isAbortError(error)) {
          state(false, false);
          throw error;
        }
        console.warn("[editor] 自动保存失败", error); // i18n: ignore — 开发者诊断。
        const message = error instanceof ApiError && error.message !== failedMessage()
          ? sprintf(__("Autosave.FailedWithReason"), error.message) : failedMessage();
        say(message);
        state(false, false, message);
        return false;
      }
    })().finally(() => {
      inflight = null;
      // 请求期间的新改动可能已经用掉了定时器。失败的载荷保留到下次编辑或手动保存。
      if (dirty && timer === null) schedule();
      if (failed && !submittedDuringSave && !destroyed) dirty = true;
    });
    return inflight;
  };

  const schedule = () => {
    if (destroyed || !isBlocksMode()) return;
    if (timer !== null) clearTimeout(timer);
    timer = setTimeout(() => {
      timer = null;
      // 定时保存的取消无需报错；显式 flush 仍把原始取消交还调用方。
      void save().catch((error: unknown) => {
        if (!isAbortError(error)) console.warn("[editor] 自动保存失败", error); // i18n: ignore — 开发者诊断。
      });
    }, delay);
  };

  const onFieldInput = () => autosave.markChanged();
  // 表单正式提交（保存 / 发布）：手头的改动随表单走，别再追一条自动保存
  const onSubmit = () => {
    submittedDuringSave = true;
    if (timer !== null) {
      clearTimeout(timer);
      timer = null;
    }
    dirty = false;
  };
  const onModeChange = () => {
    claim();
    if (!isBlocksMode() && timer !== null) {
      clearTimeout(timer);
      timer = null;
    }
  };
  const titleField = field(AUTOSAVE_SELECTORS.title);
  const excerptField = field(AUTOSAVE_SELECTORS.excerpt);
  titleField?.addEventListener("input", onFieldInput);
  excerptField?.addEventListener("input", onFieldInput);
  const modes = form ? [...form.querySelectorAll<HTMLInputElement>(AUTOSAVE_SELECTORS.mode)] : [];
  for (const mode of modes) mode.addEventListener("change", onModeChange);
  form?.addEventListener("submit", onSubmit);
  claim();

  const autosave: Autosave = {
    markChanged() {
      if (destroyed) return;
      dirty = true;
      schedule();
    },
    async flush(flushOptions?: AutosaveFlushOptions) {
      while (!destroyed && isBlocksMode()) {
        if (timer !== null) {
          clearTimeout(timer);
          timer = null;
        }
        if (!dirty && !inflight)
          return lastSaved !== null && lastSaved === JSON.stringify(payload(flushOptions));
        // 请求期间的改动必须随后保存，预览不能使用上一次请求的内容。
        if (!(await save(flushOptions))) return false;
      }
      return false;
    },
    get pending() {
      return dirty || inflight !== null;
    },
    get active() {
      return isBlocksMode();
    },
    destroy() {
      destroyed = true;
      if (timer !== null) clearTimeout(timer);
      titleField?.removeEventListener("input", onFieldInput);
      excerptField?.removeEventListener("input", onFieldInput);
      for (const mode of modes) mode.removeEventListener("change", onModeChange);
      form?.removeEventListener("submit", onSubmit);
      if (form) delete form.dataset[AUTOSAVE_SELECTORS.owner];
    },
  };
  return autosave;
}

/**
 * 「预览」先存后看：表单里指向 /_np/preview/{id} 的链接，点下去时有没存的改动就先 flush，
 * 存上才带 `?autosave=1` 打开（预览把最近一条自动保存盖到内容上渲染）；没改动就按原地址开。
 * 新窗口要在点击的同步阶段开好，不然会被拦弹窗。
 */
export function interceptPreview(form: HTMLFormElement, autosave: Autosave): () => void {
  const onClick = (event: MouseEvent) => {
    const target = event.target;
    if (!(target instanceof Element)) return;
    const link = target.closest<HTMLAnchorElement>('a[href*="/_np/preview/"]');
    if (!link || event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey)
      return;
    const dirtyForm = form.hasAttribute("data-np-dirty");
    if (!dirtyForm && !autosave.pending) return;
    event.preventDefault();
    const href = link.getAttribute("href") ?? "";
    const previewTarget = link.target || "_blank";
    const opened = window.open("", previewTarget);
    void (async () => {
      try {
        if (await autosave.flush()) {
          const url = href + (href.includes("?") ? "&" : "?") + "autosave=1";
          if (opened) {
            if (!opened.closed) opened.location.href = url;
          } else window.open(url, previewTarget);
          return;
        }
      } catch (error) {
        if (isAbortError(error)) {
          opened?.close();
          return;
        }
        console.warn("[editor] 预览失败", error); // i18n: ignore — 开发者诊断。
      }
      opened?.close();
      showStatus(form.querySelector<HTMLElement>(AUTOSAVE_SELECTORS.status), failedMessage());
    })();
  };
  form.addEventListener("click", onClick);
  return () => form.removeEventListener("click", onClick);
}
