/**
 * 同步样板的引用块（core/pattern-ref，WordPress 的 core/block）：画布里是被引用样板的服务端预览，整块是一个区块、里面不能改；
 * 要改去「编辑原样板」，或者「脱离同步」换成区块副本（都在工具栏）。预览、选中、没有宿主时的占位与插件区块同一套（plugin.tsx），
 * 只是小标写「同步样板 · 名字」：样板列表取回来了才知道名字，之前写编号。
 */
import { sprintf, __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { findPattern, nullPatternService, type PatternService } from "../../patterns/service";
import type { BlockDefinition } from "../../schema/definitions";
import type { Codec } from "../../serialize/json";
import { pluginView } from "./plugin";
import type { ViewContext } from "./types";

/** 小标的文字。 */
export function patternTag(patterns: PatternService, ref: unknown): string {
  const found = typeof ref === "number" ? findPattern(patterns.loaded(), ref) : undefined;
  return found
    ? sprintf(__("Patterns.SyncedName"), found.title)
    : sprintf(__("Pattern.SyncedPattern"), String(ref ?? ""));
}

/** 工厂（给 nodeViews 表）。 */
export function patternRefView(context: ViewContext, codec: Codec, definition: BlockDefinition) {
  const patterns = context.patterns ?? nullPatternService;
  return pluginView(context, codec, definition, {
    tag: (node: Node) => patternTag(patterns, node.attrs.ref),
    subscribe: (listener) => patterns.subscribe(listener),
    emptyText: __("Pattern.ThisPatternIsEmpty"),
  });
}
