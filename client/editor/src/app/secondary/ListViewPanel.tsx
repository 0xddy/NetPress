/**
 * 次栏里的文档概览（照 WordPress 的 editor-list-view-sidebar）：页签「列表显示 / 大纲」+ ×，
 * 下面是整篇的区块树或标题大纲。页签与关闭按钮同一行（48 高），内容区自己滚。
 */
import { toggleBlockHtml } from "../../canvas/inline-html";
import { __, sprintf } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import { ListView } from "../../list-view/ListView";
import type { ListDocuments } from "../../list-view/documents";
import { rowKey } from "../../list-view/tree";
import { findById } from "../../serialize/ids";
import { DocumentOutline } from "../../list-view/DocumentOutline";
import { CreatePatternDialog, type CreatePatternRequest } from "../../patterns/CreatePatternDialog";
import { Button } from "../components/Button";
import { TabPanel, Tabs } from "../components/Tabs";
import { useViewportMatch } from "../components/useViewportMatch";
import { useApp } from "../services";
import { useNavigationOverlays } from "../navigation-overlays";
import type { EditorStore } from "../../ui/store";

/** 文档概览面板。 */
export function ListViewPanel({ onClose }: { readonly onClose: () => void }) {
  const TABS = [
    { id: "list", label: __("ListViewPanel.ListView") },
    { id: "outline", label: __("ListViewPanel.Outline") },
  ];
  const app = useApp();
  const compact = useViewportMatch("(max-width: 782px)");
  const overlays = useNavigationOverlays(app);
  const root = overlays.root.store;
  const region = overlays.root.data.region;
  const reference = overlays.inlineAnchor?.parentElement;
  const view = root.canvas.view;
  const pos = reference && view.dom.contains(reference) ? view.posAtDOM(reference, 0) : null;
  const node = pos === null ? null : view.state.doc.nodeAt(pos);
  const focusCanvas = (store: EditorStore) => {
    const editor = overlays.active?.store === store ? overlays.active.app : overlays.root;
    if (compact) editor.ui.set({ secondary: null, insertAt: null });
    requestAnimationFrame(() => {
      if (!store.canvas.view.isDestroyed) store.canvas.view.focus();
    });
  };
  const documents: ListDocuments | undefined = region?.versioned && region.parts?.length &&
    (app.store === root || (reference && overlays.active?.store === app.store)) ? {
      root,
      active: node && pos !== null ? rowKey(node, pos) : null,
      parts: new Map(region.parts.map(part => [part.name, part.label])),
      getPart: (name) => overlays.partSession(name)?.store,
      loadPart: (name) => {
        void overlays.preparePart(name).catch((error: unknown) => {
          app.notices.notify(error instanceof Error
            ? sprintf(__("Mount.CouldNotOpenTheEditor"), error.message)
            : __("Actions.SavingFailed"), undefined, "template-part-open");
        });
      },
      activate: (row) => {
        if (!row) return overlays.selectListDocument(null);
        const current = row.id ? findById(view.state.doc, row.id) : { pos: row.pos, node: view.state.doc.nodeAt(row.pos) };
        return !!current?.node && current.node.attrs.slug === row.node.attrs.slug &&
          overlays.selectListDocument(current.pos, row.node.attrs.slug);
      },
      focusCanvas,
      transfer: (sourceStore, source, destination) => overlays.transferPart(sourceStore, source, destination),
    } : undefined;
  const [tab, setTab] = useState("list");
  const [creating, setCreating] = useState<CreatePatternRequest | null>(null);
  return (
    <div class="npe-list-view-panel">
      <div class="npe-secondary__head">
        <Tabs
          tabs={TABS}
          selected={tab}
          onSelect={setTab}
          label={__("Header.DocumentOverview")}
          idPrefix="npe-lv-tab"
        />
        <Button size="compact" icon="close-small" label={__("Common.Close")} onClick={onClose} />
      </div>
      <TabPanel idPrefix="npe-lv-tab" id={tab} class="npe-list-view-panel__body">
        {tab === "list" && (
          <ListView
            store={app.store}
            documents={documents}
            partEditor={!documents && (app.data.region?.partHistory === true || app.data.type?.name === "template-part")}
            onFocusCanvas={focusCanvas}
            announce={app.announce}
            onCreatePattern={setCreating}
            onLockBlock={(lockBlockId) => app.ui.set({ lockBlockId })}
            onRenameBlock={(renameBlockId) => app.ui.set({ renameBlockId })}
            onEditBlockHtml={(id) =>
              toggleBlockHtml(app.store.canvas.view, app.store.canvas.codec, id)
            }
            onVisibilityBlock={(visibilityBlockIds) => app.ui.set({ visibilityBlockIds })}
            onBrowseAll={(at) => app.ui.toggleSecondary("inserter", at)}
          />
        )}
        {tab === "outline" ? <DocumentOutline store={app.store} /> : null}
      </TabPanel>
      {creating && (
        <CreatePatternDialog
          store={app.store}
          {...creating}
          onClose={() => setCreating(null)}
          onFocusCanvas={() => focusCanvas(app.store)}
          announce={app.announce}
        />
      )}
    </div>
  );
}
