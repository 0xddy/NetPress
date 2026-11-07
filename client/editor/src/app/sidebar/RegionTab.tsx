import { __, sprintf, type Block } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import { definitionOf, selectBlockAt } from "../../canvas/blocks";
import { PatternListStatus, usePatternList } from "../../inserter/PatternsPanel";
import { replaceWithPattern } from "../../patterns/commands";
import type { PatternInfo } from "../../patterns/service";
import { useEditorState } from "../../ui/store";
import { Button } from "../components/Button";
import { PanelBody } from "../components/PanelBody";
import type { RegionInfo } from "../data";
import { useApp } from "../services";
import { TemplateDesign } from "./TemplatePartTab";

const contentBlocks = new Set(["core/site-title", "core/site-tagline", "core/site-logo", "core/navigation"]);

function regionArea(name: string) {
  if (name === "vertical-header" || /^header(?:-|$)/.test(name)) return "header";
  return /^footer(?:-|$)/.test(name) ? "footer" : null;
}

function menus(blocks: readonly Block[]): Block[] {
  return blocks.flatMap((block) => block.type === "core/navigation" ? [block] : menus(block.children ?? []));
}

/** 在单导航页眉换版式时保留菜单和覆盖层引用。多个菜单的图案保留自身布局及占位。 */
function preserveHeaderMenu(pattern: PatternInfo, body: readonly Block[]): PatternInfo {
  const current = menus(body);
  if (current.length !== 1 || menus(pattern.content.blocks).length !== 1) return pattern;
  const source = current[0]!;
  const apply = (block: Block): Block => {
    if (block.type !== "core/navigation")
      return block.children ? { ...block, children: block.children.map(apply) } : block;
    const ref = source.attrs?.ref;
    const overlay = source.attrs?.overlay;
    return {
      ...block,
      attrs: { ...block.attrs, ...(ref ? { ref } : {}), ...(overlay ? { overlay } : {}) },
      ...(ref ? { children: [] } : source.children?.length ? { children: source.children } : {}),
    };
  };
  return { ...pattern, content: { ...pattern.content, blocks: pattern.content.blocks.map(apply) } };
}

/** 区域只编辑正文；文章状态、计划日期和改名不属于区域保存契约。 */
export function RegionTab({ region }: { readonly region: RegionInfo }) {
  const app = useApp();
  const state = useEditorState(app.store);
  const canvas = app.store.canvas;
  const { codec, view, patterns } = canvas;
  const area = regionArea(region.name);
  const list = usePatternList(patterns, area !== null);
  const [error, setError] = useState<string | null>(null);
  const content: { readonly pos: number; readonly title: string }[] = [];
  state.doc.descendants((node, pos) => {
    const definition = definitionOf(codec, node.type);
    if (!definition || !contentBlocks.has(definition.name)) return true;
    content.push({ pos, title: typeof node.attrs.ariaLabel === "string" && node.attrs.ariaLabel.trim() ? node.attrs.ariaLabel : definition.title });
    return false;
  });
  const designs = list.list?.items.filter((pattern) =>
    pattern.source === "theme" && pattern.name.startsWith(region.theme + "/") &&
    pattern.blockTypes?.includes(`core/template-part/${area}`)) ?? [];
  const apply = (pattern: PatternInfo) => {
    const before = view.state.doc;
    const design = area === "header" ? preserveHeaderMenu(pattern, canvas.getTree().blocks) : pattern;
    if (!view.editable || !replaceWithPattern(codec, design)(view.state, view.dispatch) || view.state.doc === before) {
      setError(sprintf(__("InserterLibrary.CannotBeInsertedHere"), pattern.title));
      return;
    }
    setError(null);
  };

  return <div class="npe-template-part-tab">
    <div class="npe-post-summary">
      <div class="npe-post-card">
        <h2 class="npe-post-card__title">{region.label}</h2>
      </div>
    </div>
    {content.length > 0 && <PanelBody title={__("CommandPalette.Content")}>
      <div class="npe-template-content">{content.map(({ pos, title }) =>
        <Button key={pos} variant="tertiary" onClick={() => {
          if (!selectBlockAt(pos)(view.state, view.dispatch)) return;
          app.ui.set({ sidebarTab: "block" });
          view.focus();
        }}>{title}</Button>
      )}</div>
    </PanelBody>}
    {area !== null && patterns.available && <PanelBody title={__("Catalog.Design")}>
      <PatternListStatus service={patterns} state={list} />
      {error && <p role="alert">{error}</p>}
      {list.list && designs.length === 0 && <p>{__("Navigation.NoDesigns")}</p>}
      <div class="npe-template-designs">{designs.map((pattern) =>
        <TemplateDesign key={pattern.name} pattern={pattern} canvas={canvas} onSelect={() => apply(pattern)} region />
      )}</div>
    </PanelBody>}
  </div>;
}
