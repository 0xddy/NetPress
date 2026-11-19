import type { Block, BlockAttributes, BlockTree } from "@netpress/editor-sdk";
import { bindingAttributeLabel } from "../bindings/service";

export const PATTERN_OVERRIDE_SOURCE = "core/pattern-overrides";
export const PATTERN_OVERRIDE_DEFAULT = "__default";

const slots: Readonly<Record<string, readonly string[]>> = {
  "core/paragraph": ["text"],
  "core/heading": ["text"],
  "core/list-item": ["text"],
  "core/image": ["media", "src", "title", "alt", "caption"],
  "core/button": ["url", "text", "target", "rel"],
  "core/post-date": ["datetime"],
  "core/navigation-link": ["url"],
  "core/navigation-submenu": ["url"],
};

export function patternOverrideAttributes(type: string): readonly string[] {
  return Object.hasOwn(slots, type) ? slots[type]! : [];
}

export function overridableAttributes(block: Block): readonly string[] {
  if (!block.name) return [];
  const defaultSource = block.bindings?.[PATTERN_OVERRIDE_DEFAULT]?.source;
  return patternOverrideAttributes(block.type).filter((attribute) =>
    (block.bindings?.[attribute]?.source ?? defaultSource) === PATTERN_OVERRIDE_SOURCE);
}

type OverrideMap = Record<string, unknown>;

function record(value: unknown): OverrideMap {
  return value && typeof value === "object" && !Array.isArray(value) ? value as OverrideMap : {};
}

function own(value: OverrideMap, name: string): unknown {
  return Object.hasOwn(value, name) ? value[name] : undefined;
}

function compatible(attribute: string, value: unknown): boolean {
  if (attribute === "media") return typeof value === "number" && Number.isSafeInteger(value) && value > 0;
  if (typeof value !== "string") return false;
  if (attribute === "url" || attribute === "src") {
    if (value === "") return true;
    const address = value.trim();
    // eslint-disable-next-line no-control-regex -- 拒绝 URL 中的 C0 控制字符。
    if (/^[\u0000-\u0020]|[\u0000-\u001f\\]/.test(address)) return false;
    return /^(https?:\/\/|mailto:|tel:|\/|#|\?)/i.test(address);
  }
  return true;
}

/** 引用的画布投影与脱离同步共用这份解析。引用仍只保存内容映射。 */
export function projectPattern(tree: BlockTree, content: unknown): BlockTree {
  const overrides = record(content);
  const project = (block: Block): Block => {
    const attributes = overridableAttributes(block);
    const fields = record(own(overrides, block.name ?? ""));
    const attrs: BlockAttributes = { ...block.attrs };
    for (const attribute of attributes) {
      const value = own(fields, bindingAttributeLabel(block.type, attribute));
      if (compatible(attribute, value)) attrs[attribute] = value;
    }
    const bindings = Object.fromEntries(Object.entries(block.bindings ?? {}).filter(([, binding]) => binding.source !== PATTERN_OVERRIDE_SOURCE));
    const rest = { ...block };
    delete rest.bindings;
    return {
      ...rest,
      attrs,
      ...(Object.keys(bindings).length > 0 && { bindings }),
      ...(block.children && { children: block.children.map(project) }),
    };
  };
  return { ...tree, blocks: tree.blocks.map(project) };
}

/** 只接受同一结构里允许修改的属性，将变化合入当前实例映射。 */
export function changedPatternContent(source: BlockTree, before: BlockTree, after: BlockTree, content: unknown): OverrideMap | null {
  const result = { ...record(content) };
  let changed = false;
  const visit = (original: readonly Block[], previous: readonly Block[], next: readonly Block[]): boolean => {
    if (original.length !== next.length || previous.length !== next.length) return false;
    return next.every((block, index) => {
      const initial = original[index]!;
      const old = previous[index]!;
      if (block.id !== old.id || block.type !== old.type || initial.type !== block.type) return false;
      if (initial.name) {
        const fields = { ...record(own(result, initial.name)) };
        for (const attribute of overridableAttributes(initial)) {
          const value = block.attrs?.[attribute];
          if (value === old.attrs?.[attribute]) continue;
          const native = bindingAttributeLabel(block.type, attribute);
          if (compatible(attribute, value)) {
            fields[native] = value;
          } else if (value === null || value === undefined) {
            if (attribute === "media") delete fields[native];
            else fields[native] = "";
          } else continue;
          changed = true;
          if (Object.keys(fields).length > 0) Object.defineProperty(result, initial.name, { value: fields, enumerable: true, configurable: true, writable: true });
          else delete result[initial.name];
        }
      }
      return visit(initial.children ?? [], old.children ?? [], block.children ?? []);
    });
  };
  return visit(source.blocks, before.blocks, after.blocks) && changed ? result : null;
}

export function resetPatternContent(content: unknown, blockName?: string): OverrideMap {
  if (blockName === undefined) return {};
  const result = { ...record(content) };
  delete result[blockName];
  return result;
}

export function hasPatternContent(content: unknown, blockName?: string): boolean {
  const overrides = record(content);
  return blockName === undefined ? Object.keys(overrides).length > 0 : Object.hasOwn(overrides, blockName);
}
