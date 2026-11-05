/** WordPress 术语查询的存储形状；与文章查询配置分开。 */
export interface TermQuerySettings {
  readonly perPage: number;
  readonly taxonomy: string;
  readonly order: "asc" | "desc";
  readonly orderBy: string;
  readonly include: readonly number[];
  readonly hideEmpty: boolean;
  readonly showNested: boolean;
  readonly inherit: boolean;
}

export const DEFAULT_TERM_QUERY: TermQuerySettings = {
  perPage: 10,
  taxonomy: "category",
  order: "asc",
  orderBy: "name",
  include: [],
  hideEmpty: true,
  showNested: false,
  inherit: false,
};

export function termQuerySettings(value: unknown): TermQuerySettings {
  const source =
    typeof value === "object" && value !== null && !Array.isArray(value)
      ? (value as Record<string, unknown>)
      : {};
  return {
    ...DEFAULT_TERM_QUERY,
    ...source,
    perPage:
      typeof source.perPage === "number" && Number.isInteger(source.perPage) && source.perPage >= 0
        ? source.perPage
        : DEFAULT_TERM_QUERY.perPage,
    taxonomy:
      typeof source.taxonomy === "string" && source.taxonomy.length > 0
        ? source.taxonomy
        : DEFAULT_TERM_QUERY.taxonomy,
    order: source.order === "desc" ? "desc" : "asc",
    orderBy: typeof source.orderBy === "string" ? source.orderBy : DEFAULT_TERM_QUERY.orderBy,
    include: Array.isArray(source.include)
      ? source.include.filter((id): id is number => Number.isSafeInteger(id) && id >= 0)
      : [],
    hideEmpty:
      typeof source.hideEmpty === "boolean" ? source.hideEmpty : DEFAULT_TERM_QUERY.hideEmpty,
    showNested: source.showNested === true,
    inherit: source.inherit === true,
  };
}
