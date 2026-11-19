/** 同步样板保留原件预览，选中有覆盖字段的引用时可以原位打开内容画布。 */
import { sprintf, __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { findPattern, nullPatternService, type PatternService } from "../../patterns/service";
import type { BlockDefinition } from "../../schema/definitions";
import type { Codec } from "../../serialize/json";
import { pluginView } from "./plugin";
import { PatternInstanceView } from "./pattern-instance";
import type { ViewContext } from "./types";
import type { NodeViewConstructor } from "prosemirror-view";

/** 小标的文字。 */
export function patternTag(patterns: PatternService, ref: unknown): string {
  const found = typeof ref === "number" ? findPattern(patterns.loaded(), ref) : undefined;
  return found
    ? sprintf(__("Patterns.SyncedName"), found.title)
    : sprintf(__("Pattern.SyncedPattern"), String(ref ?? ""));
}

/** 工厂（给 nodeViews 表）。 */
export function patternRefView(context: ViewContext, codec: Codec, definition: BlockDefinition, definitions: readonly BlockDefinition[]): NodeViewConstructor {
  const patterns = context.patterns ?? nullPatternService;
  const preview = {
    tag: (node: Node) => patternTag(patterns, node.attrs.ref),
    subscribe: (listener: () => void) => patterns.subscribe(listener),
    emptyText: __("Pattern.ThisPatternIsEmpty"),
  };
  if (!patterns.available || context.insidePatternInstance) return pluginView(context, codec, definition, preview);
  return (node, view, getPos) => new PatternInstanceView(node, view, getPos, context, codec, definition, definitions, preview);
}
