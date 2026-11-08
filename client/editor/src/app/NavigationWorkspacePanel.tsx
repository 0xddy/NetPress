import { sprintf, __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import { Fragment, type Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import { useLayoutEffect, useState } from "preact/hooks";
import { canInsert, createBlockNode, insertionPoint } from "../canvas/blocks";
import type { SearchHit } from "../content-search";
import type { CatalogItem } from "../inserter/catalog";
import { ListView } from "../list-view/ListView";
import { nodeName } from "../schema/schema";
import { newId } from "../serialize/ids";
import { useEditorState } from "../ui/store";
import { WpLinkPopover } from "../toolbar/WpLinkPopover";
import { Button } from "./components/Button";
import { NavigationBlockInserter } from "./NavigationBlockInserter";
import { NavigationPageCreator } from "./NavigationPageCreator";
import { useApp, usePost } from "./services";

type LinkRequest = { query?: string; newTab?: boolean; mode?: "page" | "custom" };
type InsertPanel =
  | { kind: "link"; request: LinkRequest; returnTo?: "page" | "block" }
  | { kind: "page" | "block"; request: LinkRequest };

/** 菜单目录的结构、预览与完整画布共用区块树、历史和保存服务。 */
export function NavigationWorkspacePanel({ target, edit }: {
  readonly target: HTMLElement;
  readonly edit: () => void;
}) {
  const app = useApp();
  const { record, saving } = usePost(app.post);
  const { doc } = useEditorState(app.store);
  const dynamicPageList = doc.childCount === 1 && doc.firstChild?.type.name === nodeName("core/page-list");
  const [anchor, setAnchor] = useState<HTMLButtonElement | null>(null);
  const [panel, setPanel] = useState<InsertPanel>({ kind: "link", request: {} });
  const canCreatePage = app.context.user.capabilities.includes("content:page:create");
  const dirty = app.post.isDirty();
  useLayoutEffect(() => {
    const header = target.parentElement?.querySelector<HTMLElement>(".pg-navigation-manager__heading[data-nav-record]");
    if (!header) return;
    header.dataset.version = String(record.version);
    header.dataset.title = record.title;
    const title = header.querySelector("h1");
    if (title) title.textContent = record.title;
  }, [target, record.title, record.version]);

  const insert = (node: Node, select = false) => {
    const { view } = app.store.canvas;
    const pos = view.state.doc.content.size;
    if (view.isDestroyed || !view.editable || !canInsert(insertionPoint(view.state, pos), node.type)) return false;
    const tr = closeHistory(view.state.tr).insert(pos, node);
    if (select) tr.setSelection(NodeSelection.create(tr.doc, pos));
    view.dispatch(tr);
    view.dispatch(closeHistory(view.state.tr));
    return true;
  };
  const add = (href: string, newTab: boolean, hit?: SearchHit) => {
    const { schema } = app.store.canvas.view.state;
    const type = schema.nodes[nodeName("core/navigation-link")];
    if (!type) return false;
    const targetId = hit?.id && Number.isSafeInteger(hit.id) && hit.id > 0 ? hit.id : null;
    return insert(type.create({
      id: newId(), url: href, opensInNewTab: newTab, kind: targetId ? "post-type" : "custom",
      targetId, entityType: targetId ? hit?.type : null,
    }, schema.text(hit?.title || href)), true);
  };
  const close = () => {
    setAnchor(null);
    setPanel({ kind: "link", request: {} });
    requestAnimationFrame(() => anchor?.focus({ preventScroll: true }));
  };
  const choose = (item: CatalogItem) => {
    if (item.key === "page" || item.key === "custom") {
      setPanel({ kind: "link", request: { mode: item.key } });
      return;
    }
    const { codec } = app.store.canvas;
    const name = item.definition.name;
    const search = __("SearchBlock.Title");
    let node = createBlockNode(codec, item.definition, name === "core/search"
      ? { label: search, buttonText: search, showLabel: false, buttonPosition: "button-inside", buttonUseIcon: true }
      : item.variation?.attributes, true);
    if (node && name === "core/buttons") {
      const child = codec.schema.nodes[nodeName("core/button")]?.createAndFill({ id: newId() });
      if (child) node = node.copy(Fragment.from(child));
    }
    if (!node || !insert(node.type.create({ ...node.attrs, id: newId() }, node.content))) {
      app.announce(sprintf(__("InserterLibrary.CannotBeInsertedHere"), item.title));
      return;
    }
    app.announce(sprintf(__("InserterLibrary.Inserted"), item.title));
    close();
  };
  const back = (returnTo: "page" | "block") => setPanel({ kind: "link", request: panel.request, returnTo });
  const open = (kind: "page" | "block", query: string, newTab: boolean) =>
    setPanel({ kind, request: { ...panel.request, query, newTab } });
  return <div class="npe-navigation-workspace">
    <ListView store={app.store} announce={app.announce} />
    <div class="npe-navigation-workspace__controls">
      {!dynamicPageList && <Button size="compact" variant="primary" icon="plus" label={__("Navigation.AddLink")} onClick={(event) => setAnchor(event.currentTarget as HTMLButtonElement)} />}
      <Button size="compact" variant="tertiary" class="npe-navigation-workspace__edit" onClick={edit}>{__("Common.Edit")}</Button>
    </div>
    {!dynamicPageList && anchor?.isConnected && (panel.kind === "page"
      ? <NavigationPageCreator anchor={anchor} query={panel.request.query ?? ""} cancel={() => back("page")}
          attach={(href, page) => {
            if (!add(href, panel.request.newTab ?? false, page)) return false;
            close();
            app.announce(__("LinkPopover.LinkAdded"));
            return true;
          }} />
      : panel.kind === "block"
      ? <NavigationBlockInserter anchor={anchor} store={app.store} back={() => back("block")} close={close} choose={choose} />
      : <WpLinkPopover store={app.store} anchor={anchor} label={__("Navigation.AddLink")} class="npe-navigation-link-add"
          initialQuery={panel.request.query} returnTo={panel.kind === "link" ? panel.returnTo : undefined}
          newTab={panel.request.newTab} linkMode={panel.request.mode}
          onInsert={add} announce={app.announce} onClose={close}
          onCreatePage={canCreatePage && panel.request.mode !== "custom" ? (query, newTab) => open("page", query, newTab) : undefined}
          onAddBlock={(query, newTab) => open("block", query, newTab)} />)}
    {!app.workspace && <footer class="pg-navigation-manager__saved">
      <Button size="compact" variant={dirty ? "primary" : "tertiary"} busy={saving !== null}
        disabled={!dirty || saving !== null} onClick={() => app.ui.set({ publishPanel: "save" })}>
        {dirty ? __("ThemeDesign.ReviewChanges") : __("SavedState.Saved")}
      </Button>
    </footer>}
  </div>;
}
