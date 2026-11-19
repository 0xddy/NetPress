import { __, sprintf } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import { insertGlobalBlockWith, setBlockMarkup } from "../canvas/blocks";
import { blockEditingMode } from "../canvas/editing-mode";
import { nodeName } from "../schema/schema";
import { findById } from "../serialize/ids";
import type { MenuEntry } from "./components/DropdownMenu";
import type { TemplatePartArea, TemplatePartInfo } from "./data";
import type { AppServices } from "./services";
import { useNavigationOverlays } from "./navigation-overlays";

export const TEMPLATE_PART_BLOCK = "core/template-part";

export interface TemplatePartPickerRequest {
  readonly title: string;
  readonly parts: readonly TemplatePartInfo[];
  readonly choose: (part: TemplatePartInfo) => boolean;
}

export function templateParts(app: AppServices): readonly TemplatePartInfo[] {
  const region = app.data.region;
  return !app.overlayRoot && region?.versioned ? region.parts ?? [] : [];
}

/** 顶栏目录与区块工具栏共用同一个聚焦部件入口。 */
export function useOpenTemplatePart(app: AppServices) {
  const overlays = useNavigationOverlays(app);
  const [loading, setLoading] = useState(false);
  const disabled = loading || overlays.busy;
  const open = async (name: string) => {
    if (disabled) return;
    setLoading(true);
    try {
      await overlays.openPart(name);
    } catch (error) {
      app.notices.notify(error instanceof Error
        ? sprintf(__("Mount.CouldNotOpenTheEditor"), error.message)
        : __("Actions.SavingFailed"), undefined, "template-part-open");
    } finally {
      setLoading(false);
    }
  };
  return { disabled, loading, open };
}

function partArea(part: TemplatePartInfo): TemplatePartArea {
  if (part.area) return part.area;
  // 旧宿主只提供主题声明部件，沿用主题部件目录的名称规则。
  if (part.name.startsWith("header") || part.name.endsWith("-header")) return "header";
  return part.name.startsWith("footer") ? "footer" : "general";
}

function canChoose(app: AppServices): boolean {
  const ui = app.ui.get();
  const { view } = app.store.canvas;
  return !view.isDestroyed && view.editable && ui.mode === "visual" && !ui.modal;
}

export function openTemplatePartInserter(app: AppServices, at: number | undefined, onInserted: () => void) {
  const { view, codec } = app.store.canvas;
  const parts = templateParts(app);
  const definition = codec.definitions.get(TEMPLATE_PART_BLOCK);
  if (!definition || !parts.length || !canChoose(app)) return;
  const start = view.state;
  if (!insertGlobalBlockWith(codec, definition, undefined, at)(start)) return;
  app.ui.set({ modal: {
    title: __("TemplatePartPicker.ChooseTemplatePart"),
    parts,
    choose(part) {
      if (view.isDestroyed || !view.editable || view.state.doc !== start.doc) return false;
      // 插入位置属于打开选择器前的画布选区。只在同一份文档上应用。
      const insert = insertGlobalBlockWith(codec, definition, { slug: part.name }, at);
      if (!insert(start, (tr) => view.dispatch(closeHistory(tr)), view) || view.state.doc === start.doc) return false;
      onInserted();
      return true;
    },
  } });
}

export function templatePartReplaceOption(app: AppServices | null, node: Node, pos: number): MenuEntry | null {
  if (!app || node.type.name !== nodeName(TEMPLATE_PART_BLOCK)) return null;
  const { id, slug } = node.attrs;
  const { view } = app.store.canvas;
  const parts = templateParts(app);
  const current = parts.find((part) => part.name === slug);
  if (!current || typeof id !== "string" || !view.editable ||
    blockEditingMode(view.state, pos) !== "default" || bindingsOf(node).slug) return null;
  const area = partArea(current);
  return {
    id: "replace-template-part",
    label: __("MediaControl.Replace"),
    onSelect() {
      if (!canChoose(app)) return;
      app.ui.set({ modal: {
        title: area === "header" ? __("TemplatePartPicker.ChooseHeader")
          : area === "footer" ? __("TemplatePartPicker.ChooseFooter") : __("TemplatePartPicker.ChooseTemplatePart"),
        parts: parts.filter((part) => part.name !== current.name && partArea(part) === area),
        choose(part) {
          if (view.isDestroyed || !view.editable) return false;
          const state = view.state;
          const target = findById(state.doc, id);
          if (!target || target.node.type !== node.type || target.node.attrs.slug !== slug ||
            blockEditingMode(state, target.pos) !== "default" || bindingsOf(target.node).slug) return false;
          const tr = setBlockMarkup(closeHistory(state.tr), target.pos, { ...target.node.attrs, slug: part.name });
          tr.setSelection(NodeSelection.create(tr.doc, target.pos));
          view.dispatch(tr.scrollIntoView());
          if (view.state.doc === state.doc) return false;
          app.announce(sprintf(__("BlockToolbar.Applied"), part.label));
          return true;
        },
      } });
    },
  };
}
