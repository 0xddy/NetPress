/**
 * 插入器的目录：哪些区块能插、怎么分组、怎么搜、最近用过哪些。纯函数，界面在 Inserter.tsx / SlashMenu.tsx。
 */
import type { BlockDefinition } from "../schema/definitions";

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

/** 目录里的一项。 */
export interface CatalogItem {
  readonly definition: BlockDefinition;
  /** 来自插件（插入器里带「插件」标）。 */
  readonly plugin: boolean;
}

/** 分类的显示名；没列的分类按原名显示。 */
export const CATEGORY_LABELS: Readonly<Record<string, string>> = {
  text: "文本",
  media: "媒体",
  design: "设计",
  embed: "嵌入",
  widgets: "小部件",
};

const CATEGORY_ORDER = ["text", "media", "design", "embed", "widgets"];

/** 分类显示名。 */
export function categoryLabel(category: string): string {
  return CATEGORY_LABELS[category] ?? category;
}

/** 能从插入器里直接插的区块：只能出现在特定父级里的（栏、列表项）不列，它们由所在容器的限定给出。 */
export function buildCatalog(definitions: readonly BlockDefinition[]): CatalogItem[] {
  return definitions
    .filter((d) => !d.parent || d.parent.length === 0)
    .map((definition) => ({
      definition,
      plugin: isPluginBlock(definition),
    }));
}

function normalize(text: string): string {
  return text.trim().toLowerCase();
}

/** 按标题、关键词、名字（命名空间后面那段）包含匹配；空查询给全部。 */
export function searchCatalog(items: readonly CatalogItem[], query: string): CatalogItem[] {
  const q = normalize(query);
  if (q === "") return [...items];
  return items.filter(({ definition }) => {
    if (normalize(definition.title).includes(q)) return true;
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
    return categoryLabel(a).localeCompare(categoryLabel(b), "zh-CN");
  });
  return keys.map((key) => ({ key, label: categoryLabel(key), items: groups.get(key)! }));
}

/** 最近使用：localStorage 里的区块名列表。 */
export const RECENT_KEY = "npe.inserter.recent";
export const RECENT_MAX = 5;

function storage(): Storage | null {
  try {
    return typeof localStorage === "undefined" ? null : localStorage;
  } catch {
    return null;
  }
}

/** 读最近使用的区块名（最近的在前）。 */
export function loadRecent(store: Storage | null = storage()): string[] {
  try {
    const raw = store?.getItem(RECENT_KEY);
    const parsed: unknown = raw ? JSON.parse(raw) : [];
    return Array.isArray(parsed) ? parsed.filter((x): x is string => typeof x === "string") : [];
  } catch {
    return [];
  }
}

/** 记一次使用；返回新的列表。 */
export function pushRecent(name: string, store: Storage | null = storage()): string[] {
  const next = [name, ...loadRecent(store).filter((n) => n !== name)].slice(0, RECENT_MAX);
  try {
    store?.setItem(RECENT_KEY, JSON.stringify(next));
  } catch {
    // 私密窗口 / 禁了存储：记不住就算了
  }
  return next;
}

/** 最近使用对应的目录项（已经不存在的类型跳过）。 */
export function recentItems(
  items: readonly CatalogItem[],
  names: readonly string[],
): CatalogItem[] {
  const byName = new Map(items.map((item) => [item.definition.name, item]));
  return names
    .map((name) => byName.get(name))
    .filter((item): item is CatalogItem => item !== undefined);
}
