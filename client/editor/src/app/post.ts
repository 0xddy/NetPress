/**
 * 正在编辑的那条内容（同 WordPress 的 core/editor：getCurrentPost + getEditedPostAttribute + savePost）：
 * 打开时从 REST 读（新建时是一条空记录，第一次保存时 POST 创建并改地址栏），改动先记在 edits 里，
 * 「保存草稿 / 发布 / 保存」都是一次 REST 请求（带版本号做并发检查），不刷新页面。
 * 正文（区块树）由画布持有，保存时现取；元框（插件字段，Blazor 渲染）由 fieldsProvider 解析成字段 JSON 一起存。
 */
import { __, ApiError, apiFetch, type BlockTree } from "@netpress/editor-sdk";
import type { MountContext } from "../context";
import { editUrl, type EditorPageData } from "./data";
import { applyInitialMathProjection } from "../canvas/math-projection";
import type { LinkedPartWrite, LinkedSaveOutcome, LinkedTemplateSave } from "./region";

/** 一条内容（REST 的形状，见 Api 的 ContentJson）。 */
export interface PostRecord {
  readonly id: number | null;
  readonly type: string;
  readonly status: string;
  readonly slug: string;
  readonly title: string;
  readonly excerpt: string | null;
  readonly body: BlockTree;
  readonly sticky: boolean;
  readonly commentsOpen: boolean;
  readonly fields: Readonly<Record<string, unknown>>;
  /** 作者自定义文本字段；旧宿主可省略，同名值按数组顺序保存。 */
  readonly customFields?: Readonly<Record<string, readonly string[]>>;
  readonly terms: Readonly<Record<string, readonly number[]>>;
  readonly featuredMediaId: number | null;
  readonly featuredImageUrl: string | null;
  readonly featuredImageAlt: string | null;
  readonly authorId: number | null;
  readonly parentId: number | null;
  readonly sortOrder: number;
  readonly template: string | null;
  readonly publishedAt: string | null;
  readonly createdAt: string | null;
  readonly updatedAt: string | null;
  readonly version: number;
  /** 固定链接；没有前台页面的类型为 null。 */
  readonly url: string | null;
  readonly password: string | null;
  /** 文章形式；其他内容类型不使用。 */
  readonly format: string;
  /** 正式修订数（不含自动保存）；未请求或服务端未返回时为零。 */
  readonly revisionCount: number;
}

/** 可以改的那些字段。 */
export type PostEdits = Partial<
  Pick<
    PostRecord,
    | "title"
    | "slug"
    | "status"
    | "excerpt"
    | "sticky"
    | "commentsOpen"
    | "fields"
    | "customFields"
    | "terms"
    | "featuredMediaId"
    | "featuredImageUrl"
    | "featuredImageAlt"
    | "authorId"
    | "parentId"
    | "sortOrder"
    | "template"
    | "publishedAt"
    | "password"
    | "format"
  >
>;

/** 正在做什么保存。 */
export type SavingKind = "draft" | "save" | "publish" | "trash" | null;

/** 状态。 */
export interface PostState {
  readonly record: PostRecord;
  readonly edits: PostEdits;
  /** 正文改过（画布的事务改了文档）还没存。 */
  readonly bodyDirty: boolean;
  readonly saving: SavingKind;
  /** 最近一次成功保存的时间（「已保存」状态、「上次编辑」）。 */
  readonly savedAt: number | null;
  /** 最近一次保存失败的原因。 */
  readonly error: string | null;
  /** 版本冲突：别人在你打开后改过（412 / 409）。 */
  readonly conflict: boolean;
}

/** 保存的结果。 */
export interface SaveOutcome {
  readonly ok: boolean;
  /** 新的状态（发布后可能是 scheduled / pending）。 */
  readonly status?: string | undefined;
  readonly message?: string | undefined;
}

/** 元框的字段：解析失败时带逐字段错误。 */
export interface FieldsResult {
  readonly fields?: Readonly<Record<string, unknown>>;
  readonly errors?: Readonly<Record<string, string>>;
  /** 请求期间表单又有修改时，用最新表单重新解析预览。 */
  readonly refreshPreview?: () => void;
  readonly acceptSavedFields?: ((fields: Readonly<Record<string, unknown>>) => FieldFormValues) | undefined;
}

export type FieldFormValues = readonly (readonly [string, FormDataEntryValue])[];

export function sameFieldFormValues(a: FieldFormValues, b: FieldFormValues): boolean {
  if (a.length !== b.length) return false;
  return a.every(([name, value], index) => {
    const [otherName, other] = b[index]!;
    // 每次读取未选择文件的控件都会产生一个新的空 File。
    return name === otherName && (
      value === other || (value instanceof File && other instanceof File && !value.name && !other.name)
    );
  });
}

/** 文章存取。 */
export interface PostStore {
  get(): PostState;
  /** 记录 + 未存的改动。 */
  current(): PostRecord;
  edit(edits: PostEdits): void;
  markBodyChanged(historyBody?: BlockTree): void;
  /** 自动生成旧公式的 MathML 同步比较基线，不制造作者改动。 */
  applyMathProjection?(body: BlockTree): void;
  /** 没有作者正文改动时，吸收封面自动派生的遮罩和明暗。 */
  applyInitialMediaProjection?(body: BlockTree): boolean;
  markFieldsChanged(values: FieldFormValues): boolean;
  isDirty(): boolean;
  /** 保存：status 不给就保持当前状态（草稿仍是草稿）。 */
  save(kind: Exclude<SavingKind, "trash" | null>, status?: string): Promise<SaveOutcome>;
  saveLinkedTemplate?(parts: readonly LinkedPartWrite[]): Promise<LinkedSaveOutcome>;
  prepareLinkedTemplate?(): LinkedTemplateSave | null;
  /** 原生元框的添加、更新、删除即时保存，保留尚未保存的标题、正文及其它作者改动。 */
  saveCustomFields?(fields: Readonly<Record<string, readonly string[]>>): Promise<SaveOutcome>;
  /** 移到回收站。 */
  trash(): Promise<SaveOutcome>;
  /** 元框字段的来源（插件字段）。 */
  setFieldsProvider(provider: (() => Promise<FieldsResult>) | null, readForm?: () => FieldFormValues): void;
  /** 解析当前元框中的声明字段（冲突备份与正式保存共用同一规则）；无元框时返回 null。 */
  parseFields?(): Promise<FieldsResult | null>;
  /** 把冲突状态清掉（用户选了「取消」之后）。 */
  clearConflict(): void;
  /** 覆盖别人的改动：换成服务端现在的版本号，下次保存就盖过去。 */
  rebase(version: number): void;
  subscribe(listener: () => void): () => void;
}

/** 新建时的空记录。 */
export function emptyPost(type: string): PostRecord {
  return {
    id: null,
    type,
    status: "draft",
    slug: "",
    title: "",
    excerpt: null,
    body: { v: 1, blocks: [] },
    sticky: false,
    commentsOpen: true,
    fields: {},
    customFields: {},
    terms: {},
    featuredMediaId: null,
    featuredImageUrl: null,
    featuredImageAlt: null,
    authorId: null,
    parentId: null,
    sortOrder: 0,
    template: null,
    publishedAt: null,
    createdAt: null,
    updatedAt: null,
    version: 0,
    url: null,
    password: null,
    format: "standard",
    revisionCount: 0,
  };
}

/** REST 的 JSON → 记录（缺的字段补缺省）。 */
export function readPost(json: Record<string, unknown>, type: string): PostRecord {
  const base = emptyPost(type);
  const pick = <K extends keyof PostRecord>(key: K): PostRecord[K] =>
    (json[key] === undefined ? base[key] : json[key]) as PostRecord[K];
  return {
    id: pick("id"),
    type: pick("type"),
    status: pick("status"),
    slug: pick("slug") ?? "",
    title: pick("title") ?? "",
    excerpt: pick("excerpt"),
    body: pick("body") ?? base.body,
    sticky: Boolean(pick("sticky")),
    commentsOpen: pick("commentsOpen") !== false,
    fields: pick("fields") ?? {},
    customFields: pick("customFields") ?? {},
    terms: pick("terms") ?? {},
    featuredMediaId: pick("featuredMediaId"),
    featuredImageUrl: pick("featuredImageUrl") || null,
    featuredImageAlt: pick("featuredImageAlt") || null,
    authorId: pick("authorId"),
    parentId: pick("parentId"),
    sortOrder: pick("sortOrder") ?? 0,
    template: pick("template") || null,
    publishedAt: pick("publishedAt"),
    createdAt: pick("createdAt"),
    updatedAt: pick("updatedAt"),
    version: pick("version") ?? 0,
    url: pick("url"),
    password: pick("password"),
    format: pick("format") ?? "standard",
    revisionCount: pick("revisionCount") ?? 0,
  };
}

/** 读一条内容。 */
export async function loadPost(
  context: MountContext,
  type: string,
  id: number,
  data?: EditorPageData,
): Promise<PostRecord> {
  const json = await apiFetch<Record<string, unknown>>(
    context,
    `${context.apiBase}/content/${encodeURIComponent(type)}/${id}${revisionCountQuery(data)}`,
  );
  return readPost(json, type);
}

/** 只有支持修订且具有对比页入口的文章才请求修订计数。 */
function revisionCountQuery(data: EditorPageData | undefined, creating = false): string {
  const query = new URLSearchParams();
  if (data?.type.supports.includes("revisions") && data.urls.revisions) query.set("revisionCount", "1");
  if (creating && data?.urls.classic) query.set("editor", "block");
  return query.size ? "?" + query.toString() : "";
}

export interface PostStoreOptions {
  readonly context: MountContext;
  readonly data: EditorPageData;
  readonly initial: PostRecord;
  /** 画布当前的区块树。 */
  readonly getBody: () => BlockTree;
  /** 保存前阻塞校验（例如画布仍有媒体在上传）；返回提示语即阻止本次保存。 */
  readonly canSave?: (() => string | null) | undefined;
  /** 新建的内容存好之后（改地址栏、开自动保存）。 */
  readonly onCreated?: ((record: PostRecord) => void) | undefined;
  readonly fetcher?: typeof fetch | undefined;
  /** 测试里换掉。 */
  readonly replaceUrl?: ((url: string) => void) | undefined;
}

/** 建文章存取。 */
export function createPostStore(options: PostStoreOptions): PostStore {
  const { context, data } = options;
  const listeners = new Set<() => void>();
  let fieldsProvider: (() => Promise<FieldsResult>) | null = null;
  let readFormValues: (() => FieldFormValues) | undefined;
  let savedFormValues: FieldFormValues | undefined;
  let fieldsDirty = false;
  let bodyGeneration = 0;
  // 使用画布的持久化格式作为基线，包含加载旧文章时补齐的区块 ID。
  let savedBody = options.getBody();
  let historyBody: BlockTree | undefined;
  const historyMatchesSaved = () =>
    historyBody !== undefined && JSON.stringify(historyBody) === JSON.stringify(savedBody);
  // 撰写默认值是新文章的基线，不应使空白编辑页变脏；已有文章保留自己的形式。
  const initial =
    options.initial.id === null &&
    options.initial.type === "post" &&
    data.type.name === "post" &&
    !data.region &&
    data.type.postFormats?.length &&
    data.type.defaultPostFormat
      ? { ...options.initial, format: data.type.defaultPostFormat }
      : options.initial;
  let state: PostState = {
    record:
      initial.id === null && initial.authorId === null
        ? { ...initial, authorId: context.user.id }
        : initial,
    edits: {},
    bodyDirty: false,
    saving: null,
    savedAt: null,
    error: null,
    conflict: false,
  };
  const set = (patch: Partial<PostState>) => {
    state = { ...state, ...patch };
    for (const listener of listeners) listener();
  };
  const current = (): PostRecord => {
    const post = { ...state.record, ...state.edits };
    // 「现在」取消原计划；重新选将来日期时仍能恢复计划。未保存的计划退回原状态。
    if (state.edits.publishedAt === null && post.status === "scheduled") {
      return { ...post, status: state.record.status === "scheduled" ? "published" : state.record.status };
    }
    return post;
  };
  const base = `${context.apiBase}/content/${encodeURIComponent(data.type.name)}`;

  async function send(
    kind: Exclude<SavingKind, null>,
    status: string | undefined,
  ): Promise<SaveOutcome> {
    if (state.saving || (kind === "trash" && (state.record.id === null || !data.can.delete)))
      return { ok: false };
    if (kind !== "trash") {
      const blocked = options.canSave?.();
      if (blocked) {
        set({ error: blocked });
        return { ok: false, message: blocked };
      }
    }
    set({ saving: kind, error: null });
    try {
      // 元框发出解析请求时已经截取表单值；等待期间的画布字段输入属于下一次保存。
      const generation = bodyGeneration;
      const sentFormValues = readFormValues?.();
      let refreshPreview: (() => void) | undefined;
      let acceptSavedFields: FieldsResult["acceptSavedFields"];
      let fields = current().fields;
      if (fieldsProvider && kind !== "trash") {
        const parsed = await fieldsProvider();
        if (parsed.errors && Object.keys(parsed.errors).length > 0) {
          const message = Object.values(parsed.errors)[0] ?? __("Post.InvalidField");
          set({ saving: null, error: message });
          return { ok: false, message };
        }
        if (parsed.fields) fields = parsed.fields;
        refreshPreview = parsed.refreshPreview;
        acceptSavedFields = parsed.acceptSavedFields;
      }
      if (kind !== "trash") {
        const blocked = options.canSave?.();
        if (blocked) {
          set({ saving: null, error: blocked });
          return { ok: false, message: blocked };
        }
      }
      const post = current();
      const sentEdits = state.edits;
      const isNew = post.id === null;
      const sentBody = kind === "trash" ? undefined : options.getBody();
      const payload: Record<string, unknown> = { status: status ?? post.status };
      if (kind !== "trash") {
        Object.assign(payload, {
          title: post.title,
          excerpt: post.excerpt,
          body: sentBody,
          sticky: post.sticky,
          commentsOpen: post.commentsOpen,
          fields,
          customFields: post.customFields ?? {},
          terms: post.terms,
          featuredMediaId: post.featuredMediaId ?? (sentEdits.featuredMediaId === null ? 0 : null),
          featuredImageUrl: post.featuredImageUrl ?? (sentEdits.featuredImageUrl === null ? "" : null),
          featuredImageAlt: post.featuredImageUrl
            ? (post.featuredImageAlt ?? "")
            : (sentEdits.featuredImageAlt === null || sentEdits.featuredImageUrl === null ? "" : null),
          template: post.template ?? (sentEdits.template === null ? "" : null),
          // REST 中 null 沿用旧值。作者重置已有日期时取本次提交的时刻，清除密码用空串。
          publishedAt: post.publishedAt ?? (sentEdits.publishedAt === null && state.record.publishedAt !== null
            ? new Date().toISOString() : null),
          password: post.password ?? (sentEdits.password === null ? "" : null),
          sortOrder: post.sortOrder,
        });
        if (post.slug) payload.slug = post.slug;
        if (post.authorId !== null) payload.authorId = post.authorId;
        if (post.parentId !== null) payload.parentId = post.parentId;
        else if (sentEdits.parentId === null) payload.parentId = 0;
        // 新文章首次正式保存要保留非标准默认值；后续仅提交用户明确修改的形式。
        if (
          post.type === "post" &&
          (state.edits.format !== undefined || (isNew && post.format !== "standard"))
        )
          payload.format = post.format;
      }
      if (!isNew) payload.version = state.record.version;
      const json = await apiFetch<Record<string, unknown>>(
        context,
        `${isNew ? base : `${base}/${post.id}`}${kind === "trash" ? "" : revisionCountQuery(data, isNew)}`,
        {
          method: isNew ? "POST" : "PUT",
          body: payload,
          fetcher: options.fetcher,
        },
      );
      const record = readPost(json, data.type.name);
      if (sentBody) savedBody = sentBody;
      // 请求在途时作者还能继续编辑，包括把刚发送的形式改回原值。
      const latest = current();
      const keys = Object.keys({ ...sentEdits, ...state.edits, status: latest.status }) as (keyof PostEdits)[];
      if (sentFormValues && kind !== "trash") {
        savedFormValues = acceptSavedFields?.(record.fields) ?? sentFormValues;
        fieldsDirty = !sameFieldFormValues(readFormValues?.() ?? savedFormValues, savedFormValues);
      }
      const unsaved = keys.filter((key) => {
        if (key === "fields" && sentFormValues && !fieldsDirty) return false;
        return latest[key] !== post[key] && latest[key] !== record[key];
      });
      set({
        record,
        edits: Object.fromEntries(unsaved.map((key) => [key, latest[key]])),
        bodyDirty: bodyGeneration !== generation && !historyMatchesSaved(),
        saving: null,
        savedAt: Date.now(),
        error: null,
        conflict: false,
      });
      if (fieldsDirty) refreshPreview?.();
      if (isNew && record.id !== null) {
        (
          options.replaceUrl ??
          ((url) => window.history.replaceState(window.history.state, "", url))
        )(editUrl(data, record.id));
        options.onCreated?.(record);
      }
      return { ok: true, status: record.status };
    } catch (error) {
      const conflict = error instanceof ApiError && (error.status === 409 || error.status === 412);
      const message = error instanceof Error ? error.message : __("Post.SavingFailed");
      set({ saving: null, error: message, conflict });
      return { ok: false, message };
    }
  }

  return {
    get: () => state,
    current,
    edit(edits) {
      const next = { ...state.edits, ...edits };
      if (next.title === state.record.title) delete next.title;
      if (next.excerpt !== undefined && (next.excerpt ?? "") === (state.record.excerpt ?? "")) delete next.excerpt;
      if (next.format === state.record.format) delete next.format;
      if (next.commentsOpen === state.record.commentsOpen) delete next.commentsOpen;
      if (next.featuredMediaId === state.record.featuredMediaId) delete next.featuredMediaId;
      if (next.featuredImageUrl !== undefined && (next.featuredImageUrl ?? null) === (state.record.featuredImageUrl ?? null))
        delete next.featuredImageUrl;
      if (next.featuredImageAlt !== undefined && (next.featuredImageAlt ?? null) === (state.record.featuredImageAlt ?? null))
        delete next.featuredImageAlt;
      set({ edits: next });
    },
    markBodyChanged(restored) {
      bodyGeneration++;
      historyBody = restored;
      const dirty = !historyMatchesSaved();
      if (dirty !== state.bodyDirty) set({ bodyDirty: dirty });
    },
    applyMathProjection(body) {
      savedBody = applyInitialMathProjection(savedBody, body);
    },
    applyInitialMediaProjection(body) {
      if (state.bodyDirty || state.saving) return false;
      savedBody = body;
      return true;
    },
    markFieldsChanged(values) {
      const dirty = !savedFormValues || !sameFieldFormValues(values, savedFormValues);
      if (dirty !== fieldsDirty || (!dirty && state.edits.fields)) {
        fieldsDirty = dirty;
        const edits = { ...state.edits };
        if (!dirty) delete edits.fields;
        set({ edits });
      }
      return dirty;
    },
    isDirty: () => fieldsDirty || state.bodyDirty || Object.keys(state.edits).length > 0,
    save: (kind, status) => send(kind, status),
    async saveCustomFields(customFields) {
      if (state.saving || !data.type.supports.includes("customFields")) return { ok: false };
      const existing = state.record;
      const isNew = existing.id === null;
      set({ saving: "save", error: null, edits: { ...state.edits, customFields } });
      try {
        const json = await apiFetch<Record<string, unknown>>(context,
          `${isNew ? base : `${base}/${existing.id}`}${revisionCountQuery(data, isNew)}`, {
            method: isNew ? "POST" : "PUT",
            body: isNew ? { status: "draft", customFields } : { version: existing.version, customFields },
            fetcher: options.fetcher,
          });
        const record = readPost(json, data.type.name);
        const edits = { ...state.edits };
        if (JSON.stringify(edits.customFields) === JSON.stringify(customFields)) delete edits.customFields;
        set({ record, edits, saving: null, error: null, conflict: false });
        if (isNew && record.id !== null) {
          (options.replaceUrl ?? ((url) => window.history.replaceState(window.history.state, "", url)))(editUrl(data, record.id));
          options.onCreated?.(record);
        }
        return { ok: true, status: record.status };
      } catch (error) {
        const conflict = error instanceof ApiError && (error.status === 409 || error.status === 412);
        const message = error instanceof Error ? error.message : __("Post.SavingFailed");
        set({ saving: null, error: message, conflict });
        return { ok: false, message };
      }
    },
    trash: () => send("trash", "trashed"),
    setFieldsProvider(provider, readForm) {
      fieldsProvider = provider;
      readFormValues = readForm;
      if (!savedFormValues) savedFormValues = readForm?.();
    },
    async parseFields() {
      return fieldsProvider ? await fieldsProvider() : null;
    },
    clearConflict() {
      if (state.conflict) set({ conflict: false });
    },
    rebase(version) {
      set({ record: { ...state.record, version }, conflict: false });
    },
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  };
}
