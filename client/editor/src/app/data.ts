/**
 * 区块编辑页的页面数据：后台（ContentEdit 的区块模式）把 REST 拿不到或不该再取一次的东西一次写进
 * `<script type="application/json" id="np-editor-data">`——内容类型、能力、作者、模板、分类法、站点设置、几个地址。
 * 文章本身照 WordPress 的做法走 REST 读写（app/post.ts）。
 */
import type { BlockTree } from "@netpress/editor-sdk";
import type { PatternInfo } from "../patterns/service";

/** 分类法（文章标签「分类目录」「标签」这类面板）。 */
export interface TaxonomyInfo {
  readonly name: string;
  readonly label: string;
  /** 单个术语的叫法（「分类」「标签」）。 */
  readonly itemLabel: string;
  readonly hierarchical: boolean;
  /** 当前用户能不能在这里新建术语。 */
  readonly canCreate: boolean;
  /** 分层分类法的全部术语（勾选列表用；平铺的不给，按需 REST 搜索）。 */
  readonly terms?: readonly TermOption[] | undefined;
  /** 分类法声明的默认术语（「发布前检查」的「指派一个分类」建议用）；没有为 null。 */
  readonly defaultTermId?: number | null | undefined;
}

/** 一个术语（勾选列表的一项）。 */
export interface TermOption {
  readonly id: number;
  readonly name: string;
  readonly parentId: number | null;
}

/** 父级下拉的一项（按树排好，depth 是缩进层数）。 */
export interface ParentOption {
  readonly id: number;
  readonly title: string;
  readonly depth: number;
}

/** 模板下拉的一项。 */
export interface TemplateOption {
  readonly value: string;
  readonly label: string;
}

/** 当前文章用到的主题模板，只作为内容编辑器的显示布局。 */
export interface ContentTemplate {
  readonly body: BlockTree;
  readonly title: string;
  readonly editUrl: string;
  readonly canAssign: boolean;
  readonly canChange: boolean;
  readonly choices?: readonly ContentTemplateChoice[] | null;
}

export interface ContentTemplateChoice {
  readonly value: string;
  readonly title: string;
  readonly body: BlockTree;
}

/** 作者下拉的一项。 */
export interface AuthorOption {
  readonly id: number;
  readonly name: string;
}

/** 宿主给文档面板的加载信息及其可编辑声明字段。 */
export interface DocumentPanelInfo {
  readonly id: string;
  readonly title: string;
  readonly module: string;
  readonly style?: string | null;
  readonly prePublishModule?: string | null;
  readonly fields: readonly string[];
  readonly data: unknown;
}

/** 页面数据。 */
export interface EditorPageData {
  /** 从站点设计工作区进入，保留显式的目录返回入口。 */
  readonly siteEditor?: boolean;
  /** 当前站点和账号的偏好存储范围；旧宿主可省略。 */
  readonly preferenceScope?: string;
  /** 内容类型名与显示名（文档栏「标题 · 文章」）。 */
  readonly type: {
    readonly name: string;
    readonly label: string;
    readonly icon: string;
    readonly supports: readonly string[];
    /** 新内容是否默认允许评论，已有内容或不支持评论时为 null，旧宿主可省略。 */
    readonly defaultCommentsOpen?: boolean | null;
    /** 当前主题为文章提供的非标准形式。 */
    readonly postFormats?: readonly string[];
    /** 新文章的默认形式；旧站点与不支持形式的编辑页可省略。 */
    readonly defaultPostFormat?: string | null;
  };
  /** 正在编辑的内容；新建时为 null（第一次保存时创建）。 */
  readonly contentId: number | null;
  readonly canUseContentTemplate?: boolean;
  readonly contentTemplateTheme?: string | null;
  readonly showContentTemplate?: boolean | null;
  readonly postsPage?: boolean;
  /** 能力。 */
  readonly can: {
    readonly publish: boolean;
    readonly delete: boolean;
    readonly editOthers: boolean;
    readonly unfilteredHtml: boolean;
  };
  readonly taxonomies: readonly TaxonomyInfo[];
  readonly templates: readonly TemplateOption[];
  /** 能改作者时给候选，否则只给当前署名。 */
  readonly authors: readonly AuthorOption[];
  /** 父级的候选（类型支持层级时；自己与自己的子孙不在里面）。 */
  readonly parents?: readonly ParentOption[] | undefined;
  /**
   * 固定链接里别名前后的部分（「别名」一行的预览：前缀 + 别名 + 后缀）；
   * 类型不公开或结构里没有别名（「朴素」）时为 null，不出「别名」一行。
   */
  readonly permalink?: { readonly prefix: string; readonly suffix: string } | null | undefined;
  readonly site: {
    /** 直接输入图片网址时的默认尺寸；旧宿主省略时沿用编辑器默认值。 */
    readonly imageDefaultSize?: string;
    /** 查询循环使用主题支持的文章形式和阅读设置。 */
    readonly postFormats?: readonly string[];
    readonly postsPerPage?: number;
    readonly name: string;
    readonly url: string;
    /** .NET 日期格式（「常规」设置）。 */
    readonly dateFormat: string;
    readonly timeFormat: string;
    /** IANA 时区。 */
    readonly timeZone: string;
    /** 一周从周几开始（0 = 周日）。 */
    readonly weekStart: number;
  };
  readonly urls: {
    /** 返回按钮：该类型的列表。 */
    readonly list: string;
    /** 新建同类内容。 */
    readonly new: string;
    /** 编辑地址模板，`{id}` 换成内容 ID（新建保存后改地址栏用）。 */
    readonly edit: string;
    /** 按当前站点规则预览标题生成的可用别名。 */
    readonly samplePermalink?: string;
    /** 切换到经典编辑器（当前地址加 ?editor=classic）；只用区块编辑器的类型为 null。 */
    readonly classic: string | null;
    /** 修订页地址模板，`{id}` 换成内容 ID；类型不支持修订时为 null。 */
    readonly revisions: string | null;
    /** 样板管理（右上角菜单「管理区块样板」）。 */
    readonly patterns: string | null;
  };
  /** 比最后保存更新的自动保存（打开时提示「存在比此版本更新的自动保存」）。 */
  readonly newerAutosave: { readonly revisionId: number; readonly url: string } | null;
  /**
   * 元框：内容类型声明的字段（Blazor 渲染的表单，页面上 selector 指着它）；保存时 POST 给 parseUrl 解析成字段 JSON。
   * 类型没有字段时为 null。
   */
  readonly metaBoxes: {
    readonly title: string;
    readonly selector: string;
    readonly parseUrl: string;
  } | null;
  /** 当前文档类型与用户可用的插件面板。 */
  readonly panels?: readonly DocumentPanelInfo[] | null;
  /** 区域编辑页（42 第 4 周）才有：编辑的是主题的一个区域，保存走区域的 REST（apiPath 接在 apiBase 后面）。 */
  readonly region?: RegionInfo | null;
}

/** 区域编辑页的区域。 */
export interface RegionInfo {
  readonly theme: string;
  readonly themeName: string;
  readonly name: string;
  readonly label: string;
  readonly apiPath: string;
  /** 后台存过（没存过时打开的是主题的缺省内容）。 */
  readonly saved: boolean;
  /** 主题给的缺省内容（没存过时才有）。 */
  readonly defaultBody: BlockTree | null;
  /** 使用模板工作台的实体版本协议。 */
  readonly versioned?: boolean;
  /** 新模板尚待首次保存。 */
  readonly newTemplate?: boolean;
  readonly templateSlug?: string;
  readonly templateDesigns?: readonly PatternInfo[];
  readonly templateDesignFallback?: string;
  readonly historyPath?: string;
  readonly partHistory?: boolean;
  readonly classicHistoryUrl?: string;
  readonly previewUrl?: string;
  readonly sampleContentId?: number;
  readonly parts?: readonly TemplatePartInfo[];
}

export type TemplatePartArea = "general" | "header" | "footer";

export interface TemplatePartInfo {
  readonly name: string;
  readonly label: string;
  readonly apiPath: string;
  readonly historyPath?: string;
  readonly classicHistoryUrl?: string;
  readonly area?: TemplatePartArea;
  readonly previewUrl?: string;
}

/** 读页面数据；没有（测试、验证页）给 null。 */
export function readPageData(root: ParentNode = document): EditorPageData | null {
  const script = root.querySelector<HTMLScriptElement>("script#np-editor-data");
  if (!script?.textContent) return null;
  try {
    return JSON.parse(script.textContent) as EditorPageData;
  } catch {
    return null;
  }
}

/** 编辑地址（`{id}` 换掉）。 */
export function editUrl(data: EditorPageData, id: number): string {
  return data.urls.edit.replace("{id}", String(id));
}
