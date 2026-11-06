/** 核心作者能力的共同声明；仅用于本地后备定义，不覆盖宿主的主题或插件声明。 */
import source from "../../../../src/NetPress.Blocks/Core/authoring-supports.json";
import type { BlockDefinition, BlockSupportsModel } from "./definitions";

const declarations = source as Readonly<Record<string, Partial<BlockSupportsModel> & { readonly attributeRoles?: Readonly<Record<string, "content" | "local">> }>>;

export function sharedAuthoring(definition: BlockDefinition): BlockDefinition {
  const defaults = declarations[definition.name];
  if (!defaults) return definition;
  const { attributeRoles, ...supports } = defaults;
  const attributes = { ...definition.attributes };
  for (const [name, role] of Object.entries(attributeRoles ?? {})) {
    const attribute = attributes[name];
    if (!attribute) continue;
    const clone = Object.create(Object.getPrototypeOf(attribute), Object.getOwnPropertyDescriptors(attribute)) as typeof attribute;
    Object.defineProperty(clone, "role", { value: role, enumerable: true });
    attributes[name] = clone;
  }
  // title/description 等是随语言变化的 getter，不能展开为当前语言的固定字串。
  const result = Object.create(
    Object.getPrototypeOf(definition),
    Object.getOwnPropertyDescriptors(definition),
  ) as BlockDefinition;
  Object.defineProperties(result, {
    supports: {
      value: { ...definition.supports, ...supports },
      enumerable: true,
    },
    attributes: {
      value: {
        ...attributes,
        ...(defaults.elementColors?.length
          ? { elements: definition.attributes.elements ?? { type: "object" } }
          : {}),
      },
      enumerable: true,
    },
  });
  return result;
}
