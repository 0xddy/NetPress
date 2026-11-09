/** 查询家族的离线定义；共享能力仍由 canonical 声明投影，真实宿主定义优先。 */
import { __ } from "@netpress/editor-sdk";
import type { AttributeSchema, BlockDefinition } from "./definitions";

const css: AttributeSchema = { type: "string", default: null, maxLength: 8192 };
const text = (title: () => string, schema: Partial<AttributeSchema> = {}): AttributeSchema => ({
  type: "string", default: "", get title() { return title(); }, ...schema,
});
const number = (title: () => string, value: number | null, min: number, max?: number): AttributeSchema => ({
  type: "integer", get title() { return title(); }, default: value, min, ...(max === undefined ? {} : { max }),
});
const queryContext = ["query"];

export const QUERY_BLOCK_DEFINITIONS: readonly BlockDefinition[] = [
  {
    name: "core/query", get title() { return __("QueryStarter.QueryLoop"); },
    get description() { return __("CoreBlocks.AnAdvancedBlockThatAllowsDisplayingPostTypesBasedOn"); },
    category: "theme", icon: "loop", providesContext: queryContext, render: "renderer",
    content: { kind: "blocks" }, supports: { layout: true, align: ["wide", "full"], anchor: true },
    attributes: {
      postType: text(() => __("CoreBlocks.ContentType"), { default: "post" }),
      perPage: number(() => __("CoreBlocks.PostsPerPage"), 10, 1, 100),
      offset: number(() => __("QueryPanel.Offset"), 0, 0),
      pages: number(() => __("QueryPanel.MaxPagesToShow"), 0, 0),
      taxonomy: text(() => __("CoreBlocks.FilterByTaxonomy")),
      terms: text(() => __("CoreBlocks.TermsSlugsCommaSeparated")),
      termFilters: { type: "array", items: "object", default: [], get title() { return __("QueryPanel.Taxonomy"); } },
      author: number(() => __("CoreBlocks.AuthorID"), null, 1),
      authors: { type: "array", items: "integer", default: [] },
      parents: { type: "array", items: "integer", default: [] },
      exclude: { type: "array", items: "integer", default: [] },
      formats: { type: "array", items: "string", default: [] },
      search: text(() => __("CoreBlocks.SearchTerm")),
      orderBy: text(() => __("Rows.Order"), { type: "enum", values: ["date", "title", "modified", "menu_order"], default: "date" }),
      order: text(() => __("CoreBlocks.Order"), { type: "enum", values: ["desc", "asc"], default: "desc" }),
      sticky: text(() => __("Rows.Sticky"), { type: "enum", values: ["", "ignore", "exclude", "only"] }),
      inherit: { type: "boolean", default: false, get title() { return __("CoreBlocks.InheritQueryFromTemplate"); } },
      excludeCurrent: { type: "boolean", default: false, get title() { return __("CoreBlocks.ExcludeCurrentContent"); } },
      enhancedPagination: { type: "boolean", default: false },
      layout: { type: "object" },
      tagName: text(() => __("QueryPanel.Tag"), { type: "enum", values: ["div", "section", "main", "aside"], default: "div" }),
      customCss: css,
    },
  },
  {
    name: "core/query-pagination", get title() { return __("Querypagination.Pagination"); },
    get description() { return __("CoreBlocks.DisplaysAPaginatedNavigationToNextPreviousSetOfPosts"); },
    category: "theme", icon: "query-pagination", ancestor: ["core/query"], usesContext: queryContext, render: "renderer",
    content: { kind: "blocks", allowed: ["core/query-pagination-previous", "core/query-pagination-numbers", "core/query-pagination-next"] },
    attributes: {
      paginationArrow: text(() => __("QueryPaginationPanel.Arrow"), { type: "enum", values: ["none", "arrow", "chevron"], default: "none" }),
      showLabel: { type: "boolean", default: true, get title() { return __("QueryPaginationPanel.ShowLabelText"); } },
      layout: { type: "object", default: { type: "flex" } }, customCss: css,
    },
  },
  {
    name: "core/query-pagination-previous", get title() { return __("Querypagination.PreviousPage"); },
    get description() { return __("CoreBlocks.DisplaysThePreviousPostsPageLink"); },
    category: "theme", icon: "query-pagination-previous", parent: ["core/query-pagination"], usesContext: queryContext, render: "renderer",
    content: { kind: "inline", attribute: "label" },
    attributes: { label: { type: "richtext", default: "", get title() { return __("Querypagination.PreviousPageLink"); } }, customCss: css },
  },
  {
    name: "core/query-pagination-numbers", get title() { return __("CoreBlocks.PageNumbers"); },
    get description() { return __("CoreBlocks.DisplaysAListOfPageNumbersForPagination"); },
    category: "theme", icon: "query-pagination-numbers", parent: ["core/query-pagination"], usesContext: queryContext, render: "renderer",
    content: { kind: "none" },
    attributes: { midSize: number(() => __("QueryPaginationPanel.NumberOfLinks"), 2, 0, 5), customCss: css },
  },
  {
    name: "core/query-pagination-next", get title() { return __("Querypagination.NextPage"); },
    get description() { return __("CoreBlocks.DisplaysTheNextPostsPageLink"); },
    category: "theme", icon: "query-pagination-next", parent: ["core/query-pagination"], usesContext: queryContext, render: "renderer",
    content: { kind: "inline", attribute: "label" },
    attributes: { label: { type: "richtext", default: "", get title() { return __("Querypagination.NextPageLink"); } }, customCss: css },
  },
  {
    name: "core/query-no-results", get title() { return __("CoreBlocks.NoResults"); },
    get description() { return __("CoreBlocks.ContainsTheBlockElementsUsedToRenderContentWhenNo"); },
    category: "theme", icon: "loop", ancestor: ["core/query"], usesContext: queryContext, render: "renderer",
    content: { kind: "blocks" }, attributes: { customCss: css },
  },
  {
    name: "core/post-template", get title() { return __("CoreBlocks.PostTemplate"); },
    get description() { return __("CoreBlocks.ContainsTheBlockElementsUsedToRenderAPostLike"); },
    category: "theme", icon: "posts", ancestor: ["core/query"], usesContext: queryContext,
    providesContext: ["contentId", "contentType", "contentRef"], render: "renderer",
    content: { kind: "blocks" }, attributes: { customCss: css, layout: { type: "object" }, align: { type: "enum", values: ["none", "wide", "full"], default: "none" } },
    supports: { layout: true, align: ["wide", "full"] },
  },
];
