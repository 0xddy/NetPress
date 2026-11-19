import { __ } from "@netpress/editor-sdk";
import { useRef } from "preact/hooks";
import { canInsert, insertionPoint } from "../canvas/blocks";
import { canvasPreferences } from "../canvas/preferences";
import { BlockTypesList, gridKeyDown } from "../inserter/BlockTypesList";
import { catalogItems, inInserter, type CatalogItem } from "../inserter/catalog";
import { nodeName } from "../schema/schema";
import { useEditorState, type EditorStore } from "../ui/store";
import { Button } from "./components/Button";
import { Popover } from "./components/Popover";

const BLOCKS = ["core/buttons", "core/page-list", "core/search", "core/social-links"] as const;

export function NavigationBlockInserter({ anchor, store, back, close, choose }: {
  readonly anchor: HTMLElement;
  readonly store: EditorStore;
  readonly back: () => void;
  readonly close: () => void;
  readonly choose: (item: CatalogItem) => void;
}) {
  const state = useEditorState(store);
  const { codec } = store.canvas;
  const grid = useRef<HTMLDivElement>(null);
  const point = insertionPoint(state, state.doc.content.size);
  const hidden = canvasPreferences(state).hiddenBlockTypes;
  const items = ["core/navigation-link", ...BLOCKS].flatMap((name) => {
    const definition = codec.definitions.get(name);
    const type = codec.schema.nodes[nodeName(name)];
    if (!definition || !type || !inInserter(definition) || hidden.includes(name) || !canInsert(point, type)) return [];
    const [item] = catalogItems(definition);
    if (!item) return [];
    return name === "core/navigation-link" ? [
      { ...item, key: "page", title: __("Navigation.PageLink"), icon: "page" },
      { ...item, key: "custom", title: __("Navigation.CustomLink") },
    ] : [item];
  });
  return <Popover anchor={anchor} placement="bottom-start" role="dialog" label={__("ListView.AddBlock")}
    width={350} class="npe-navigation-block-inserter" trapFocus onClose={close}>
    <div class="npe-c-popover__header">
      <Button icon="chevron-left" size="small" onClick={back}>{__("Navigation.Back")}</Button>
      <h2 class="npe-sb-visually-hidden">{__("ListView.AddBlock")}</h2>
    </div>
    <p class="npe-sb-visually-hidden">{__("Navigation.ChooseBlock")}</p>
    <div class="npe-navigation-block-inserter__grid" ref={grid}
      onKeyDown={(event) => gridKeyDown(event, grid.current, null)}>
      <h2 class="npe-sb-visually-hidden">{__("InserterLibrary.Blocks")}</h2>
      <BlockTypesList items={items} label={__("InserterLibrary.Blocks")} onSelect={choose} />
    </div>
  </Popover>;
}
