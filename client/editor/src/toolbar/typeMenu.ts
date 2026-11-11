/**
 * 「变换为 / 包进」菜单项：区块工具栏的类型按钮与检查器头部的「变换」共用。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Command } from "prosemirror-state";
import {
  columnsGridVariation,
  containerTransformOptions,
  transformBlock,
  transformColumnsToGrid,
  transformOptions,
  wrapBlocks,
  definitionOf,
  type BlockTarget,
} from "../canvas/blocks";
import type { Codec } from "../serialize/json";
import { SEPARATOR, menuLabel, type MenuItem } from "../ui/menu";

/** 建菜单项；没有可变换也没有可包进时给空数组。 */
export function typeMenuItems(
  codec: Codec,
  target: BlockTarget,
  run: (command: Command, said?: string) => void,
  can: (command: Command) => boolean,
): MenuItem[] {
  const definition = definitionOf(codec, target.node.type);
  const items: MenuItem[] = [];
  const transforms = definition
    ? [...transformOptions(codec, target), ...containerTransformOptions(codec, target)]
      .filter((option) => can(transformBlock(codec, option.name)))
    : [];
  const toGrid = transformColumnsToGrid(codec);
  const gridVariation = columnsGridVariation(codec, target);
  const grid = gridVariation && can(toGrid) ? gridVariation : undefined;
  if (transforms.length > 0 || grid) {
    items.push(menuLabel(__("BlockToolbar.TransformTo")));
    for (const option of transforms)
      items.push({
        id: option.name,
        label: option.title,
        icon: option.icon,
        checked: option.name === definition?.name,
        onSelect: () =>
          run(
            transformBlock(codec, option.name),
            sprintf(__("BlockTools.TransformedTo"), option.title),
          ),
      });
    if (grid) items.push({
      id: grid.name,
      label: grid.title,
      icon: grid.icon ?? "grid",
      onSelect: () => run(toGrid, sprintf(__("BlockTools.TransformedTo"), grid.title)),
    });
  }
  const group = codec.definitions.get("core/group");
  const wrapInGroup = wrapBlocks(codec, "core/group");
  if (group && can(wrapInGroup)) {
    if (items.length > 0) items.push(SEPARATOR);
    items.push(menuLabel(__("BlockPanel.WrapIn")), {
      id: "wrap:core/group",
      label: group.title,
      icon: group.icon,
      onSelect: () => run(wrapInGroup, sprintf(__("BlockTools.WrappedIn"), group.title)),
    });
  }
  return items;
}

/** 有可变换的类型吗（按钮名用「变换为」还是「包进」）。 */
export function hasTransforms(codec: Codec, target: BlockTarget): boolean {
  const definition = definitionOf(codec, target.node.type);
  return definition !== undefined &&
    (transformOptions(codec, target).length > 0 || containerTransformOptions(codec, target).length > 0 ||
      columnsGridVariation(codec, target) !== undefined);
}
