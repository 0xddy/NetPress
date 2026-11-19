/** 有限交互块的离线定义；作者能力统一由 sharedAuthoring 投影。 */
import { __ } from "@netpress/editor-sdk";
import type { AttributeSchema, BlockDefinition } from "./definitions";
const bool = (value = false): AttributeSchema => ({ type: "boolean", default: value });
const text: AttributeSchema = { type: "string", default: "" };
const rich: AttributeSchema = { type: "richtext", default: "" };
const level: AttributeSchema = { type: "integer", min: 1, max: 6 };
const allowedBlocks: AttributeSchema = { type: "array", items: "string", default: null };
const background = {
  backgroundImage: { type: "object" } as AttributeSchema,
  backgroundSize: { type: "string", default: null } as AttributeSchema,
  backgroundPosition: { type: "string", default: null } as AttributeSchema,
  backgroundRepeat: { type: "enum", values: ["repeat", "no-repeat"], default: null } as AttributeSchema,
  backgroundAttachment: { type: "enum", values: ["scroll", "fixed"], default: null } as AttributeSchema,
};
const icon = { iconPosition: { type: "enum", values: ["left", "right"], default: "right" } as AttributeSchema, showIcon: bool(true) };
function block(name: string, title: () => string, description: () => string, content: BlockDefinition["content"], attributes: Record<string, AttributeSchema>, parent?: string): BlockDefinition {
  return { name: `core/${name}`, get title() { return title(); }, get description() { return description(); }, category: "design", icon: name === "accordion-heading" ? "heading" : ["accordion-panel", "tab-panels", "tab-panel"].includes(name) ? "paragraph" : name.startsWith("accordion") ? "accordion" : name === "details" ? "details" : "tabs", render: "renderer", content, attributes: { layout: { type: "object" }, ...attributes }, ...(parent ? { parent: [`core/${parent}`] } : {}) };
}
export const FINITE_BLOCK_DEFINITIONS: readonly BlockDefinition[] = [
  block("details", () => __("Finite.Details"), () => __("Finite.DetailsDescription"), { kind: "textblocks", attribute: "summary" }, { summary: rich, showContent: bool(), name: text, placeholder: text, allowedBlocks }),
  block("accordion", () => __("Finite.Accordion"), () => __("Finite.AccordionDescription"), { kind: "blocks", allowed: ["core/accordion-item"] }, { ...icon, autoclose: bool(), headingLevel: { ...level, default: 3 }, levelOptions: { type: "array", items: "integer" }, ...background, ariaLabel: text }),
  block("accordion-item", () => __("Finite.AccordionItem"), () => __("Finite.AccordionItemDescription"), { kind: "blocks", allowed: ["core/accordion-heading", "core/accordion-panel"] }, { openByDefault: bool() }, "accordion"),
  block("accordion-heading", () => __("Finite.AccordionHeading"), () => __("Finite.AccordionHeadingDescription"), { kind: "inline", attribute: "title" }, { title: rich, level, openByDefault: bool(), ...icon }, "accordion-item"),
  block("accordion-panel", () => __("Finite.AccordionPanel"), () => __("Finite.AccordionPanelDescription"), { kind: "blocks" }, { allowedBlocks }, "accordion-item"),
  block("tabs", () => __("Finite.Tabs"), () => __("Finite.TabsDescription"), { kind: "blocks", allowed: ["core/tab-list", "core/tab-panels"] }, { activeTabIndex: { type: "integer", default: 0, min: 0 } }),
  block("tab-list", () => __("Finite.TabList"), () => __("Finite.TabListDescription"), { kind: "none" }, { tabs: { type: "array", items: "object" }, ariaLabel: text, layout: { type: "object", default: { type: "flex", flexWrap: "wrap" } } }, "tabs"),
  block("tab-panels", () => __("Finite.TabPanels"), () => __("Finite.TabPanelsDescription"), { kind: "blocks", allowed: ["core/tab-panel"] }, {}, "tabs"),
  block("tab-panel", () => __("Finite.TabPanel"), () => __("Finite.TabPanelDescription"), { kind: "blocks" }, { label: text }, "tab-panels"),
];
export const FINITE_NAMES = FINITE_BLOCK_DEFINITIONS.map(item => item.name);
