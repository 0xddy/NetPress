/**
 * 区块钩子（42 第 4 周，相当于 WordPress 的 Block Hooks）：插件区块在定义里声明 `blockHooks`（锚点区块名 → 位置），
 * 渲染时自动插到锚点的前 / 后 / 第一个子 / 最后一个子；锚点 `core/post-content` 表示整篇正文（开头 / 末尾）。
 * 编辑器打开时把钩子区块实体化进内容（materializeHooks），并记进锚点的忽略表（正文根的忽略表在区块树上），
 * 渲染就不会再插一次；用户删掉它也不会再回来。检查器「插件」面板的开关调 setHookedBlock 插入 / 移除（同 WP 的 BlockHooksControl）。
 */
import type { Block, BlockTree } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { BlockDefinition } from "../schema/definitions";
import { IGNORED_HOOKS_ATTR, nodeName } from "../schema/schema";
import { newId } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { createBlockNode, definitionOf, type BlockTarget } from "./blocks";

/** 钩子的位置。 */
export type HookPosition = "before" | "after" | "firstChild" | "lastChild";

/** 整篇正文这个锚点。 */
export const POST_CONTENT = "core/post-content";

/** 锚点上可开关的一个钩子区块。 */
export interface HookedBlockEntry {
  /** 钩子区块的类型名（如 `acme/like-button`）。 */
  readonly name: string;
  /** 显示名（区块定义的 title）。 */
  readonly title: string;
  /** 图标（区块定义的 icon）。 */
  readonly icon: string;
  /** 来自哪个插件（面板按插件分组）。 */
  readonly pluginId: string;
  readonly position: HookPosition;
  /** 现在在不在内容里（开关的状态）。 */
  readonly present: boolean;
}

/** 钩在某个锚点上的定义（按登记顺序）与位置。 */
function hooksOn(
  definitions: Iterable<BlockDefinition>,
  anchor: string,
): { definition: BlockDefinition; position: HookPosition }[] {
  const result: { definition: BlockDefinition; position: HookPosition }[] = [];
  for (const definition of definitions) {
    const position = definition.blockHooks?.[anchor];
    if (position && definition.name !== anchor) result.push({ definition, position });
  }
  return result;
}

function isContainer(definition: BlockDefinition | undefined): boolean {
  return definition?.content.kind === "blocks";
}

function ignoredOf(node: Node): readonly string[] {
  const value: unknown = node.attrs[IGNORED_HOOKS_ATTR];
  return Array.isArray(value) ? value.filter((v): v is string => typeof v === "string") : [];
}

/** 钩子区块那一层：前 / 后是锚点的同级，头 / 尾是锚点自己的子区块；start 是这一层内容开头的文档位置。 */
function scopeOf(
  target: BlockTarget,
  position: HookPosition,
): { readonly node: Node; readonly start: number } {
  if (position === "firstChild" || position === "lastChild")
    return { node: target.node, start: target.pos + 1 };
  let offset = 0;
  for (let i = 0; i < target.index; i++) offset += target.parent.child(i).nodeSize;
  return { node: target.parent, start: target.pos - offset };
}

/** 某个钩子区块在不在锚点旁边（同 WP：在那一层里任何位置都算）。 */
function presentAt(target: BlockTarget, position: HookPosition, typeName: string): boolean {
  let found = false;
  scopeOf(target, position).node.forEach((child) => {
    if (child.type.name === typeName && child !== target.node) found = true;
  });
  return found;
}

/** 某个锚点区块上声明了钩子的区块（没有就空数组）。 */
export function hookedBlocksOf(
  store: EditorStore,
  target: BlockTarget,
): readonly HookedBlockEntry[] {
  const { codec } = store.canvas;
  const anchor = definitionOf(codec, target.node.type);
  if (!anchor) return [];
  return hooksOn(codec.definitions.values(), anchor.name)
    .filter(({ position }) =>
      position === "firstChild" || position === "lastChild" ? isContainer(anchor) : true,
    )
    .flatMap(({ definition, position }) => {
      const type = codec.schema.nodes[nodeName(definition.name)];
      if (!type) return [];
      return [
        {
          name: definition.name,
          title: definition.title,
          icon: definition.icon,
          pluginId: definition.pluginId ?? "",
          position,
          present: presentAt(target, position, type.name),
        },
      ];
    });
}

/** 打开 / 关掉锚点上的某个钩子区块：插到声明的位置或移除，同时把它记进锚点的忽略表；成功返回 true。 */
export function setHookedBlock(
  store: EditorStore,
  target: BlockTarget,
  name: string,
  present: boolean,
): boolean {
  const { view, codec } = store.canvas;
  const anchor = definitionOf(codec, target.node.type);
  const hooked = codec.definitions.get(name);
  const position = hooked?.blockHooks?.[anchor?.name ?? ""];
  if (!anchor || !hooked || !position) return false;
  const node = createBlockNode(codec, hooked);
  if (!node) return false;
  let tr = view.state.tr;
  // 先记忽略表（不改位置，后面的位置照旧算）
  const ignored = ignoredOf(target.node);
  if (!ignored.includes(name))
    tr = tr.setNodeAttribute(target.pos, IGNORED_HOOKS_ATTR, [...ignored, name]);
  const inside = position === "firstChild" || position === "lastChild";
  if (present) {
    if (inside && !isContainer(anchor)) return false;
    const at =
      position === "before"
        ? target.pos
        : position === "after"
          ? target.end
          : position === "firstChild"
            ? target.pos + 1
            : target.end - 1;
    try {
      tr = tr.insert(at, node);
    } catch {
      return false;
    }
  } else {
    // 移除那一层里第一个这种区块（忽略表那一步只改属性，位置不变）
    const scope = scopeOf(target, position);
    let removed = false;
    scope.node.forEach((child, offset) => {
      if (removed || child.type !== node.type || child === target.node) return;
      tr = tr.delete(scope.start + offset, scope.start + offset + child.nodeSize);
      removed = true;
    });
    if (!removed) return false;
  }
  view.dispatch(tr);
  return true;
}

/**
 * 打开编辑器时把钩子区块实体化进区块树（同 WP 编辑器从 REST 拿到的内容已插好钩子区块）：每个锚点按声明插入，
 * 插过的（和本来就忽略的）都记进锚点的忽略表，存回去以后服务端渲染就不会再插。
 * rootAnchor 是树根代表的锚点（文章正文给 `core/post-content`，区域不给）。插进来的区块不再当锚点。
 */
export function materializeHooks(
  definitions: ReadonlyMap<string, BlockDefinition>,
  tree: BlockTree,
  rootAnchor: string | null,
): BlockTree {
  const all = [...definitions.values()];
  if (!all.some((d) => d.blockHooks && Object.keys(d.blockHooks).length > 0)) return tree;
  const fresh = (definition: BlockDefinition): Block => ({ id: newId(), type: definition.name });
  const pick = (anchor: string, positions: readonly HookPosition[], ignored: readonly string[]) =>
    hooksOn(all, anchor).filter(
      ({ definition, position }) =>
        positions.includes(position) && !ignored.includes(definition.name),
    );

  const list = (blocks: readonly Block[]): Block[] => {
    const out: Block[] = [];
    for (const block of blocks) {
      const ignored = block.ignoredHookedBlocks ?? [];
      const before = pick(block.type, ["before"], ignored);
      const after = pick(block.type, ["after"], ignored);
      const container = isContainer(definitions.get(block.type));
      const first = container ? pick(block.type, ["firstChild"], ignored) : [];
      const last = container ? pick(block.type, ["lastChild"], ignored) : [];
      const added = [...before, ...after, ...first, ...last].map(
        ({ definition }) => definition.name,
      );
      const children = block.children ? list(block.children) : [];
      const next: Block = {
        ...block,
        ...(first.length + last.length + children.length > 0
          ? {
              children: [
                ...first.map(({ definition }) => fresh(definition)),
                ...children,
                ...last.map(({ definition }) => fresh(definition)),
              ],
            }
          : {}),
        ...(added.length > 0
          ? { ignoredHookedBlocks: [...ignored, ...added.filter((n) => !ignored.includes(n))] }
          : {}),
      };
      out.push(
        ...before.map(({ definition }) => fresh(definition)),
        next,
        ...after.map(({ definition }) => fresh(definition)),
      );
    }
    return out;
  };

  let blocks = list(tree.blocks);
  let rootIgnored = tree.ignoredHookedBlocks ?? [];
  if (rootAnchor) {
    const head = pick(rootAnchor, ["before", "firstChild"], rootIgnored);
    const tail = pick(rootAnchor, ["lastChild", "after"], rootIgnored);
    if (head.length + tail.length > 0) {
      blocks = [
        ...head.map(({ definition }) => fresh(definition)),
        ...blocks,
        ...tail.map(({ definition }) => fresh(definition)),
      ];
      rootIgnored = [
        ...rootIgnored,
        ...[...head, ...tail]
          .map(({ definition }) => definition.name)
          .filter((n) => !rootIgnored.includes(n)),
      ];
    }
  }
  return rootIgnored.length > 0
    ? { v: 1, blocks, ignoredHookedBlocks: rootIgnored }
    : { v: 1, blocks };
}
