/**
 * 插入器的目录：哪些区块（与变体）能插、怎么分组、怎么搜、最近用过哪些。纯函数，界面在 Inserter.tsx / SlashMenu.tsx。
 */
import { currentLocale, __ } from "@netpress/editor-sdk";
import type { BlockDefinition, BlockVariationModel } from "../schema/definitions";

/** 核心插件 ID（服务端 RegistrySet.CorePluginId）；本地镜像没有 pluginId，也算核心。 */
const CORE_PLUGIN = "netpress";

/** 来自插件的区块（插入器与列表视图里带「插件」标）。 */
export function isPluginBlock(definition: Pick<BlockDefinition, "pluginId">): boolean {
  return (
    definition.pluginId !== undefined &&
    definition.pluginId !== "" &&
    definition.pluginId !== CORE_PLUGIN
  );
}

/** 目录里的一项：一个区块定义，或者定义的一个变体（预设的属性组合）。 */
export interface CatalogItem {
  readonly definition: BlockDefinition;
  /** 变体；没有就是定义本身。 */
  readonly variation?: BlockVariationModel | undefined;
  /** 唯一键：`定义名` 或 `定义名#变体名`（最近使用与列表 key 用）。 */
  readonly key: string;
  /** 显示用的标题 / 图标 / 说明：变体的优先。 */
  readonly title: string;
  readonly icon: string;
  readonly description?: string | undefined;
  /** 来自插件（插入器里带「插件」标）。 */
  readonly plugin: boolean;
}

/** 按顺序列变体；有默认变体时省略重复的区块入口。 */
export function catalogItems(definition: BlockDefinition): CatalogItem[] {
  const plugin = isPluginBlock(definition);
  const variations = definition.name === "core/video" ? [] : definition.variations ?? [];
  const items: CatalogItem[] = variations.some((variation) => variation.isDefault) ? [] : [
    {
      definition,
      key: definition.name,
      title: definition.title,
      icon: definition.icon,
      description: definition.description ?? undefined,
      plugin,
    },
  ];
  for (const variation of variations)
    items.push({
      definition,
      variation,
      key: `${definition.name}#${variation.name}`,
      title: variation.title,
      icon: variation.icon ?? definition.icon,
      description: variation.description ?? definition.description ?? undefined,
      plugin,
    });
  return items;
}

/** 分类的显示名（同 WordPress 中文版的区块分类名）；没列的分类按原名显示。 */
export const CATEGORY_LABELS: Readonly<Record<string, string>> = {
  get text() {
    return __("Catalog.Text");
  },
  get media() {
    return __("InserterLibrary.Media");
  },
  get design() {
    return __("Catalog.Design");
  },
  get widgets() {
    return __("Catalog.Widgets");
  },
  get theme() {
    return __("Catalog.Themes");
  },
  get embed() {
    return __("Embed.Embed");
  },
};

/** 核心分类的顺序（同 WP 插入器：文字、媒体、设计、小工具、主题、嵌入）。 */
const CATEGORY_ORDER = ["text", "media", "design", "widgets", "theme", "embed"];

/**
 * 区块图标名 → @wordpress/icons 里对应的图标（插入器、预览卡、斜杠菜单画 WP 的线条图标）。
 * 区块定义沿用规范图标的名字（media、divider……），WP 图标里叫法不同的在这里对上；对不上的由 WpIcon 退回规范图标。
 */
const WP_BLOCK_ICONS: Readonly<Record<string, string>> = {
  media: "image",
  divider: "separator",
  package: "group",
  embed: "globe",
};

/** 区块图标在插入器里用的名字。 */
export function blockIcon(icon: string): string {
  return WP_BLOCK_ICONS[icon] ?? icon;
}

/** 分类显示名。 */
export function categoryLabel(category: string): string {
  return CATEGORY_LABELS[category] ?? category;
}

/** 定义声明了 `supports.inserter: false` 的（同步样板的引用块，由「样板」页签插）不进插入器与斜杠菜单；没声明算进。 */
export function inInserter(definition: Pick<BlockDefinition, "supports">): boolean {
  return definition.supports?.inserter !== false;
}

/**
 * 能从插入器里直接插的区块：只能出现在特定父级里的（栏、列表项）不列，它们由所在容器的限定给出；
 * 声明了不进插入器的也不列。斜杠菜单用的是同一份目录。
 */
export function buildCatalog(definitions: readonly BlockDefinition[], hiddenBlockTypes: readonly string[] = [], chooserType?: string): CatalogItem[] {
  return definitions
    .filter((d) => (!d.parent || d.parent.length === 0) &&
      (inInserter(d) || d.name === chooserType) && !hiddenBlockTypes.includes(d.name))
    .flatMap((definition) => catalogItems(definition));
}

function normalize(text: string): string {
  return text.trim().toLowerCase();
}

/** 内置标题级别变体与原版一样只在有搜索词时出现。 */
function headingLevelVariation(item: CatalogItem): string | undefined {
  const name = item.variation?.name;
  return item.definition.name === "core/heading" && name && /^h[1-6]$/.test(name) ? name : undefined;
}

/** 按标题、变体说明、关键词或区块名搜索；空查询只给目录项。 */
export function searchCatalog(items: readonly CatalogItem[], query: string): CatalogItem[] {
  const q = normalize(query);
  if (q === "") return items.filter((item) => !headingLevelVariation(item));
  return items.filter((item) => {
    const definition = item.definition;
    const heading = headingLevelVariation(item);
    if (heading) return q === heading || q === "heading" || normalize(item.title).includes(q);
    if (normalize(item.title).includes(q)) return true;
    if (normalize(definition.title).includes(q)) return true;
    if (item.variation && normalize(item.variation.description ?? "").includes(q)) return true;
    if (definition.keywords?.some((k) => normalize(k).includes(q))) return true;
    const local = definition.name.slice(definition.name.indexOf("/") + 1);
    return normalize(local).includes(q);
  });
}

/** 一组。 */
export interface CatalogGroup {
  readonly key: string;
  readonly label: string;
  readonly items: readonly CatalogItem[];
}

/** 按分类分组：核心分类按固定顺序，插件自定义的分类排在后面按名字。 */
export function groupCatalog(items: readonly CatalogItem[]): CatalogGroup[] {
  const groups = new Map<string, CatalogItem[]>();
  for (const item of items) {
    const key = item.definition.category || "widgets";
    const list = groups.get(key);
    if (list) list.push(item);
    else groups.set(key, [item]);
  }
  const keys = [...groups.keys()].sort((a, b) => {
    const ia = CATEGORY_ORDER.indexOf(a);
    const ib = CATEGORY_ORDER.indexOf(b);
    if (ia !== -1 || ib !== -1) return (ia === -1 ? 99 : ia) - (ib === -1 ? 99 : ib);
    return categoryLabel(a).localeCompare(categoryLabel(b), currentLocale());
  });
  return keys.map((key) => ({ key, label: categoryLabel(key), items: groups.get(key)! }));
}

/** 最近使用：localStorage 里的目录项键（`定义名` 或 `定义名#变体名`）列表。 */
export const RECENT_KEY = "npe.inserter.recent";
export const RECENT_MAX = 5;
const USAGE_KEY = "npe.inserter.usage";
const scoped = (key: string, scope: string) => scope ? `${key}:${scope}` : key;

function storage(): Storage | null {
  try {
    return typeof localStorage === "undefined" ? null : localStorage;
  } catch {
    return null;
  }
}

/** 读最近使用的键（最近的在前）。 */
export function loadRecent(store: Storage | null = storage(), scope = ""): string[] {
  try {
    const raw = store?.getItem(scoped(RECENT_KEY, scope));
    const parsed: unknown = raw ? JSON.parse(raw) : [];
    return Array.isArray(parsed) ? parsed.filter((x): x is string => typeof x === "string") : [];
  } catch {
    return [];
  }
}

/** 记一次使用；返回新的列表。 */
export function pushRecent(key: string, store: Storage | null = storage(), scope = ""): string[] {
  const next = [key, ...loadRecent(store, scope).filter((k) => k !== key)].slice(0, RECENT_MAX);
  try {
    store?.setItem(scoped(RECENT_KEY, scope), JSON.stringify(next));
    const counts = loadUsage(store, scope);
    counts[key] = Math.min((counts[key] ?? 0) + 1, Number.MAX_SAFE_INTEGER);
    store?.setItem(scoped(USAGE_KEY, scope), JSON.stringify(counts));
  } catch {
    // 私密窗口 / 禁了存储：记不住就算了
  }
  return next;
}

function loadUsage(store: Storage | null, scope: string): Record<string, number> {
  try {
    const raw: unknown = JSON.parse(store?.getItem(scoped(USAGE_KEY, scope)) ?? "{}");
    if (!raw || typeof raw !== "object" || Array.isArray(raw)) return {};
    return Object.fromEntries(Object.entries(raw).filter((entry): entry is [string, number] => Number.isSafeInteger(entry[1]) && Number(entry[1]) > 0));
  } catch { return {}; }
}

/** 使用频率优先；次数相同时按最近使用与原目录次序稳定排列。 */
export function mostUsedItems(items: readonly CatalogItem[], store: Storage | null = storage(), scope = ""): CatalogItem[] {
  const counts = loadUsage(store, scope);
  const recent = loadRecent(store, scope);
  const rank = (key: string) => recent.includes(key) ? recent.indexOf(key) : RECENT_MAX;
  return items.filter((item) => (counts[item.key] ?? 0) > 0)
    .sort((a, b) => (counts[b.key] ?? 0) - (counts[a.key] ?? 0) || rank(a.key) - rank(b.key)).slice(0, 9);
}

/** 最近使用对应的目录项（已经不存在的类型与变体跳过）。 */
export function recentItems(items: readonly CatalogItem[], keys: readonly string[]): CatalogItem[] {
  const byKey = new Map(items.map((item) => [item.key, item]));
  return keys
    .map((key) => byKey.get(key))
    .filter((item): item is CatalogItem => item !== undefined);
}
