/**
 * 贴底的面包屑（照 WordPress 的 BlockBreadcrumb）：「文章 › 分栏 › 栏 › 段落」——根是内容类型名，
 * 往下是当前区块的各层祖先（只算区块，不算列表项这类内部节点）；点一层选中那一层（根：取消选中、回到「文章」标签）。
 * 最后一层是当前区块，不能点（aria-current）。
 */
import { __ } from "@netpress/editor-sdk";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { blockTarget, definitionOf, selectBlockAt } from "../../canvas/blocks";
import { useEditorState } from "../../ui/store";
import { Button } from "../components/Button";
import { useApp } from "../services";

interface Crumb {
  readonly label: string;
  readonly pos: number;
}

/** 面包屑。 */
export function Breadcrumb() {
  const app = useApp();
  const state = useEditorState(app.store);
  const { codec, view } = app.store.canvas;
  const target =
    view.hasFocus() || state.selection instanceof NodeSelection ? blockTarget(state) : null;
  const crumbs: Crumb[] = [];
  if (target) {
    const $pos = state.doc.resolve(target.pos);
    for (let depth = 1; depth <= $pos.depth; depth++) {
      const definition = definitionOf(codec, $pos.node(depth).type);
      if (definition) crumbs.push({ label: definition.title, pos: $pos.before(depth) });
    }
    const own = definitionOf(codec, target.node.type);
    crumbs.push({ label: own?.title ?? target.node.type.name, pos: target.pos });
  }
  const root = () => {
    const tr = state.tr.setSelection(TextSelection.create(state.doc, 0));
    view.dispatch(tr);
    app.ui.set({ sidebarTab: "post" });
  };
  return (
    <ul class="npe-breadcrumb" role="list" aria-label={__("区块导航")}>
      <li class="npe-breadcrumb__item" aria-current={crumbs.length === 0 ? "true" : undefined}>
        {crumbs.length === 0 ? (
          <span class="npe-breadcrumb__current">{app.data.type.label}</span>
        ) : (
          <Button class="npe-breadcrumb__button" onClick={root}>
            {app.data.type.label}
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
