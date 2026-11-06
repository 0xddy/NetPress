/** 核心作者能力的共同声明；仅用于本地后备定义，不覆盖宿主的主题或插件声明。 */
import source from "../../../../src/NetPress.Blocks/Core/authoring-supports.json";
import type { BlockDefinition } from "./definitions";

const declarations = source as Readonly<
  Record<
    string,
    {
      readonly elementColors?: readonly string[];
      readonly shadow?: boolean;
      readonly borderControls?: readonly string[];
    }
  >
>;

export function sharedAuthoring(definition: BlockDefinition): BlockDefinition {
  const defaults = declarations[definition.name];
  if (!defaults) return definition;
  // title/description 等是随语言变化的 getter，不能展开为当前语言的固定字串。
  const result = Object.create(
    Object.getPrototypeOf(definition),
    Object.getOwnPropertyDescriptors(definition),
  ) as BlockDefinition;
  Object.defineProperties(result, {
    supports: {
      value: { ...definition.supports, ...defaults },
      enumerable: true,
    },
    attributes: {
      value: {
        ...definition.attributes,
        ...(defaults.elementColors?.length
          ? { elements: definition.attributes.elements ?? { type: "object" } }
          : {}),
      },
      enumerable: true,
    },
  });
  return result;
}
