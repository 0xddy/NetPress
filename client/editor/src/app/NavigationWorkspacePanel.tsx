import { __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { useLayoutEffect, useState } from "preact/hooks";
import { canInsertChildren } from "../canvas/locks";
import type { SearchHit } from "../content-search";
import { ListView } from "../list-view/ListView";
import { nodeName } from "../schema/schema";
import { newId } from "../serialize/ids";
import { useEditorState } from "../ui/store";
import { WpLinkPopover } from "../toolbar/WpLinkPopover";
import { Button } from "./components/Button";
import { NavigationPageCreator } from "./NavigationPageCreator";
import { useApp, usePost } from "./services";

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
  const [pageRequest, setPageRequest] = useState<{ query: string; newTab: boolean } | null>(null);
  const [creatingPage, setCreatingPage] = useState(false);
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

  const add = (href: string, newTab: boolean, hit?: SearchHit) => {
    const { view } = app.store.canvas;
    const { doc, schema } = view.state;
    const type = schema.nodes[nodeName("core/navigation-link")];
    if (!type || view.isDestroyed || !view.editable || !canInsertChildren(doc, null) || !doc.canReplaceWith(doc.childCount, doc.childCount, type)) return false;
    const pos = doc.content.size;
    const targetId = hit?.id && Number.isSafeInteger(hit.id) && hit.id > 0 ? hit.id : null;
    const link = type.create({
      id: newId(), url: href, opensInNewTab: newTab, kind: targetId ? "post-type" : "custom",
      targetId, entityType: targetId ? hit?.type : null,
    }, schema.text(hit?.title || href));
    const tr = closeHistory(view.state.tr).insert(pos, link);
    view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, pos)));
    view.dispatch(closeHistory(view.state.tr));
    return true;
  };
  const close = () => {
    setAnchor(null);
    setCreatingPage(false);
    setPageRequest(null);
    requestAnimationFrame(() => anchor?.focus({ preventScroll: true }));
  };
  return <div class="npe-navigation-workspace">
    <ListView store={app.store} announce={app.announce} />
    <div class="npe-navigation-workspace__controls">
      {!dynamicPageList && <Button size="compact" variant="primary" icon="plus" label={__("Navigation.AddLink")} onClick={(event) => setAnchor(event.currentTarget as HTMLButtonElement)} />}
      <Button size="compact" variant="tertiary" class="npe-navigation-workspace__edit" onClick={edit}>{__("Common.Edit")}</Button>
    </div>
    {!dynamicPageList && anchor?.isConnected && (creatingPage && pageRequest
      ? <NavigationPageCreator anchor={anchor} query={pageRequest.query} cancel={() => setCreatingPage(false)}
          attach={(href, page) => {
            if (!add(href, pageRequest.newTab, page)) return false;
            close();
            app.announce(__("LinkPopover.LinkAdded"));
            return true;
          }} />
      : <WpLinkPopover store={app.store} anchor={anchor} label={__("Navigation.AddLink")}
          initialQuery={pageRequest?.query} focusCreatePage={pageRequest !== null} newTab={pageRequest?.newTab}
          onInsert={add} announce={app.announce} onClose={close}
          onCreatePage={canCreatePage ? (search, target) => {
            setPageRequest({ query: search, newTab: target });
            setCreatingPage(true);
          } : undefined} />)}
    <footer class="pg-navigation-manager__saved">
      <Button size="compact" variant={dirty ? "primary" : "tertiary"} busy={saving !== null}
        disabled={!dirty || saving !== null} onClick={() => app.ui.set({ publishPanel: "save" })}>
        {dirty ? __("ThemeDesign.ReviewChanges") : __("SavedState.Saved")}
      </Button>
    </footer>
  </div>;
}
