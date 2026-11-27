/**
 * 给编辑模块的 props（@netpress/editor-sdk 的 BlockEditProps）：从 ProseMirror 节点算出来，
 * setAttrs 走 setNodeMarkup（进撤销历史），preview() 是绑定了当前属性的服务端预览元素。
 * 节点视图（画布里）、检查器（inspector 插槽）、工具栏（toolbar 插槽）都用这一个函数，保证三处看到同一份。
 */
import {
  __,
  ServerPreview,
  sprintf,
  useServerPreview,
  type BlockEditProps,
  type PreviewClient,
  type PreviewDependency,
} from "@netpress/editor-sdk";
import type { Block } from "@netpress/editor-sdk";
import { h } from "preact";
import { useLayoutEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import type { EditorView } from "prosemirror-view";
import type { BlockDefinition } from "../schema/definitions";
import { blockOf, type Codec } from "../serialize/json";
import { bindingsOf } from "../bindings/service";
import type { PluginSupport, TemplatePartPreviews } from "../canvas/views/types";
import { nodeName } from "../schema/schema";
import {
  queryContext,
  queryContextItem,
  queryPreviewBlock,
  type QueryContext,
} from "../canvas/query";

export interface EditPropsOptions {
  readonly codec: Codec;
  readonly view: EditorView;
  readonly plugins: PluginSupport;
  readonly definition: BlockDefinition;
  readonly node: Node;
  /** 节点现在的位置（节点视图给 getPos，检查器给当前区块的 pos）。 */
  readonly pos: () => number | undefined;
  readonly selected: boolean;
  /** 预览是空的时候的提示；不给用预览框的缺省说法。 */
  readonly emptyText?: string | undefined;
  /** 首次请求未完成时显示的原生只读占位，不进入区块存储。 */
  readonly initialHtml?: string | undefined;
}

const DRAFT_FREE_CORE_BLOCKS = new Set([
  "core/rss",
  "core/archives",
  "core/latest-comments",
  "core/latest-posts",
  "core/tag-cloud",
]);

const META_ONLY_CORE_BLOCKS = new Set([
  "core/breadcrumbs",
  "core/calendar",
  "core/post-title",
  "core/post-author",
  "core/post-author-name",
  "core/post-author-biography",
  "core/post-date",
  "core/post-terms",
  "core/post-navigation-link",
  "core/avatar",
  "core/comments-title",
  "core/post-comments-count",
  "core/post-comments-link",
  "core/post-comments-form",
  "core/loginout",
  "core/search",
  "core/site-title",
  "core/site-tagline",
  "core/site-logo",
  "core/page-list",
  "core/term-count",
  "core/term-description",
  "core/term-name",
]);

/** 按核心区块对当前编辑草稿的实际读取范围决定预览订阅档位；有绑定或未知/第三方区块保持完整语义。 */
export function previewDependencyFor(block: Block, isQuery = false): PreviewDependency {
  if (block.bindings && Object.keys(block.bindings).length > 0) return "full";
  if (isQuery) return "meta";
  if (DRAFT_FREE_CORE_BLOCKS.has(block.type)) return "none";
  if (META_ONLY_CORE_BLOCKS.has(block.type)) return "meta";
  return "full";
}

/** 绑定了当前属性的预览元素。 */
function PreviewOf(props: {
  readonly client: PreviewClient;
  readonly block: Block;
  readonly title: string;
  readonly emptyText?: string | undefined;
  readonly initialHtml?: string | undefined;
  readonly query?: QueryContext | null | undefined;
  readonly partPreviews?: TemplatePartPreviews | undefined;
  readonly partSlug?: string | undefined;
}) {
  const { partPreviews, partSlug } = props;
  const [, setRevision] = useState(0);
  useLayoutEffect(() => partSlug ? partPreviews?.subscribe(partSlug, () => setRevision(revision => revision + 1)) : undefined,
    [partPreviews, partSlug]);
  const part = partSlug ? partPreviews?.get(partSlug) : undefined;
  const dependency = previewDependencyFor(props.block, Boolean(props.query));
  const state = useServerPreview(props.client, props.block, undefined, part, dependency);
  const preview = props.query && state.html !== null
    ? {
        ...state,
        html: queryContextItem(state.html, props.query)?.innerHTML ?? "",
      }
    : state;
  const shown = preview.html === null && preview.error === null && props.initialHtml !== undefined
    ? { ...preview, html: props.initialHtml, loading: false } : preview;
  const emptyText = partSlug ? sprintf(__("TemplateWorkbench.PartUnavailable"), partSlug) : props.emptyText;
  return h(ServerPreview, { state: shown, title: props.title, emptyText });
}

/** 节点的属性（按定义顺序，缺的用缺省；内容属性也带上）。 */
export function editAttrs(
  definition: BlockDefinition,
  node: Node,
  block: Block,
): Record<string, unknown> {
  const attrs: Record<string, unknown> = {};
  for (const [name, schema] of Object.entries(definition.attributes)) {
    const stored = block.attrs?.[name];
    attrs[name] = stored !== undefined ? stored : (node.attrs[name] ?? schema.default ?? null);
  }
  return attrs;
}

/** 改节点属性（只改节点上有的属性名；没有的忽略）。 */
export function setNodeAttrs(
  view: EditorView,
  pos: number,
  patch: Readonly<Record<string, unknown>>,
): boolean {
  const node = view.state.doc.nodeAt(pos);
  if (!node) return false;
  const next: Record<string, unknown> = { ...node.attrs };
  let changed = false;
  for (const [name, value] of Object.entries(patch)) {
    if (!(name in node.attrs) || node.attrs[name] === value || bindingsOf(node)[name]) continue;
    next[name] = value;
    changed = true;
  }
  if (!changed) return false;
  view.dispatch(view.state.tr.setNodeMarkup(pos, undefined, next));
  return true;
}

/** 算一份 props。 */
export function blockEditProps(options: EditPropsOptions): BlockEditProps {
  const { codec, view, plugins, definition, node } = options;
  const block = blockOf(codec, node);
  const attrs = editAttrs(definition, node, block);
  let query = queryContext(view.state, options.pos());
  if (definition.name === "core/query-title") {
    // 查询标题读取循环本身的类型，空结果时也需要预览。
    if (attrs.type !== "post-type") query = null;
    while (query && query.node.type.name !== nodeName("core/query")) query = query.parent;
    if (query) query = { node: query.node, pos: query.pos, template: null, parent: null, index: 0 };
  }
  return {
    id: block.id,
    name: definition.name,
    attrs,
    setAttrs: (patch) => {
      const pos = options.pos();
      if (pos !== undefined) setNodeAttrs(view, pos, patch);
    },
    selected: options.selected,
    preview: () =>
      h(PreviewOf, {
        client: plugins.preview,
        block: query ? queryPreviewBlock(codec, query, block) : block,
        query,
        title: definition.title,
        emptyText: options.emptyText,
        initialHtml: options.initialHtml,
        partPreviews: plugins.templatePartPreviews,
        partSlug: definition.name === "core/template-part" && typeof attrs.slug === "string" ? attrs.slug : undefined,
        key: block.id,
      }),
    context: plugins.host,
    definition: {
      name: definition.name,
      title: definition.title,
      icon: definition.icon,
      pluginId: definition.pluginId,
      attributes: definition.attributes,
    },
    children: block.children,
  };
}
