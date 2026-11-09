/**
 * 贴底的面包屑（照 WordPress 的 BlockBreadcrumb）：「文章 › 分栏 › 栏 › 段落」——根是内容类型名，
 * 往下是当前区块的各层祖先（只算区块，不算列表项这类内部节点）；点一层选中那一层（根：取消选中、回到「文章」标签）。
 * 最后一层是当前区块，不能点（aria-current）。
 */
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { blockTarget, definitionOf, selectBlockAt } from "../../canvas/blocks";
import { blockEditingMode, isTemplatePartContentOnly } from "../../canvas/editing-mode";
import { blockName } from "../../canvas/names";
import { useEditorState } from "../../ui/store";
import { Button } from "../components/Button";
import { useApp } from "../services";
import { navigationOverlays } from "../navigation-overlays";

interface Crumb {
  readonly label: string;
  readonly pos: number;
}

/** 面包屑。 */
export function Breadcrumb() {
  const app = useApp();
  const state = useEditorState(app.store);
  const { codec, view } = app.store.canvas;
  const overlays = app.overlayRoot && isTemplatePartContentOnly(state) ? navigationOverlays(app) : null;
  const part = overlays?.inlineAnchor ? overlays.active : null;
  const rootApp = part && overlays ? overlays.root : app;
  const [blockActive, setBlockActive] = useState(() => view.hasFocus());
  useLayoutEffect(() => {
    const focus = (event: FocusEvent) => {
      const target = event.target;
      if (!(target instanceof Element)) return;
      if (view.dom.contains(target)) setBlockActive(true);
      else if (target.closest(".npe-post-title")) setBlockActive(false);
    };
    document.addEventListener("focusin", focus);
    return () => document.removeEventListener("focusin", focus);
  }, [view]);
  const target =
    blockActive || state.selection instanceof NodeSelection ? blockTarget(state) : null;
  const crumbs: Crumb[] = [];
  if (part) crumbs.push({ label: part.record.title, pos: -1 });
  if (target && (!part || blockEditingMode(state, target.pos) !== "disabled")) {
    const $pos = state.doc.resolve(target.pos);
    for (let depth = 1; depth <= $pos.depth; depth++) {
      const node = $pos.node(depth);
      const definition = definitionOf(codec, node.type);
      const pos = $pos.before(depth);
      if (definition && (!part || blockEditingMode(state, pos) !== "disabled"))
        crumbs.push({ label: blockName(node) || definition.title, pos });
    }
    const own = definitionOf(codec, target.node.type);
    crumbs.push({
      label: blockName(target.node) || own?.title || target.node.type.name,
      pos: target.pos,
    });
  }
  const root = () => {
    setBlockActive(false);
    if (part) overlays?.selectListDocument(null);
    const rootView = rootApp.store.canvas.view;
    const tr = rootView.state.tr.setSelection(TextSelection.create(rootView.state.doc, 0));
    rootView.dispatch(tr);
    rootApp.ui.set({ sidebarTab: "post" });
  };
  return (
    <ul class="npe-breadcrumb" role="list" aria-label={__("Breadcrumb.BlockNavigation")}>
      <li class="npe-breadcrumb__item" aria-current={crumbs.length === 0 ? "true" : undefined}>
        {crumbs.length === 0 ? (
          <span class="npe-breadcrumb__current">{rootApp.data.type.label}</span>
        ) : (
          <Button class="npe-breadcrumb__button" onClick={root}>
            {rootApp.data.type.label}
          </Button>
        )}
      </li>
      {crumbs.map((crumb, index) => (
        <li
          class="npe-breadcrumb__item"
          key={crumb.pos}
          aria-current={index === crumbs.length - 1 ? "true" : undefined}
        >
          {index === crumbs.length - 1 ? (
            <span class="npe-breadcrumb__current">{crumb.label}</span>
          ) : (
            <Button
              class="npe-breadcrumb__button"
              onClick={() => {
                if (crumb.pos < 0) {
                  overlays?.close(true);
                  return;
                }
                selectBlockAt(crumb.pos)(view.state, view.dispatch);
                view.focus();
              }}
            >
              {crumb.label}
            </Button>
          )}
        </li>
      ))}
    </ul>
  );
}
