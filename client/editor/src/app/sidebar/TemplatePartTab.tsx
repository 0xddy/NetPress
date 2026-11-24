import { __, ApiError, sprintf, type Block } from "@netpress/editor-sdk";
import { useContext, useEffect, useRef, useState } from "preact/hooks";
import { NodeSelection } from "prosemirror-state";
import { definitionOf } from "../../canvas/blocks";
import { blockEditingMode, isTemplatePartContentOnly } from "../../canvas/editing-mode";
import type { Canvas } from "../../canvas/create";
import { PreviewFrame, localHtml } from "../../inserter/PreviewFrame";
import type { PatternInfo } from "../../patterns/service";
import { newId } from "../../serialize/ids";
import { useEditorState } from "../../ui/store";
import { OpenVisualRevisions } from "../../revisions/visual-navigation";
import { Button } from "../components/Button";
import { DropdownMenu } from "../components/DropdownMenu";
import { Modal } from "../components/Modal";
import { PanelBody } from "../components/PanelBody";
import { useNavigationOverlays, type OverlaySession } from "../navigation-overlays";
import { useApp } from "../services";
import { lastEditedLabel } from "./post/format";
import "./post/post-actions.css";
import "./template-part.css";

type Action = "rename" | "duplicate" | "delete";
function TemplateAction({ session, action, onClose }: { readonly session: OverlaySession; readonly action: Action; readonly onClose: () => void }) {
  const manager = useNavigationOverlays(session.app);
  const [name, setName] = useState(action === "duplicate" ? sprintf(__("Navigation.OverlayCopyTitle"), session.record.title) : session.record.title);
  const [busy, setBusy] = useState(false);
  const running = useRef(false);
  const [error, setError] = useState<string | null>(null);
  const title = action === "rename" ? __("ListView.Rename") : action === "duplicate" ? __("Navigation.DuplicateTemplatePart") : __("Common.Delete");
  const submit = async () => {
    if (running.current || manager.busy || (action !== "delete" && !name.trim())) return;
    running.current = true;
    manager.busy = true;
    manager.notify();
    setBusy(true);
    setError(null);
    try {
      if (action === "rename") { manager.rename(session, name.trim()); await manager.save(session); }
      else if (action === "duplicate") {
        const record = await manager.duplicate(session, name.trim());
        session.app.notices.notify(sprintf(__("Navigation.Duplicated"), record.title));
      } else {
        await manager.remove(session);
        session.app.notices.notify(sprintf(__("Navigation.Deleted"), session.record.title));
      }
      onClose();
    } catch (reason) {
      setError(reason instanceof ApiError && reason.status === 409 ? __("Navigation.OverlayConflict") : reason instanceof Error ? reason.message : __("Actions.SavingFailed"));
    } finally {
      running.current = false;
      manager.busy = false;
      manager.notify();
      setBusy(false);
    }
  };
  return <Modal title={title} showHeader={action !== "delete"} busy={busy} onClose={() => { if (!running.current) onClose(); }}
    initialFocus={action === "delete" ? ".npe-post-action__cancel" : "input"} class="npe-post-action">
    <form onSubmit={(event) => { event.preventDefault(); void submit(); }}>
      {action === "delete" ? <p class="npe-post-action__message">{sprintf(__("Navigation.ConfirmDelete"), session.record.title)}</p> :
        <label class="npe-post-action__label"><span>{__("CreatePatternDialog.DisplayName")}</span>
          <input class="npe-post-action__input" required value={name} disabled={busy} onInput={(event) => setName(event.currentTarget.value)} />
        </label>}
      {error && <p role="alert" class="npe-post-action__error">{error}</p>}
      <div class="npe-post-action__buttons">
        <Button class="npe-post-action__cancel" variant="tertiary" disabled={busy} onClick={onClose}>{__("Common.Cancel")}</Button>
        <Button variant="primary" type="submit" busy={busy} disabled={busy || (action !== "delete" && !name.trim())}>
          {action === "rename" ? __("Common.Save") : action === "duplicate" ? __("Navigation.DuplicateAction") : __("Common.Delete")}
        </Button>
      </div>
    </form>
  </Modal>;
}

export function TemplateDesign({ pattern, canvas, onSelect, region = false }: { readonly pattern: PatternInfo; readonly canvas: Canvas; readonly onSelect: () => void; readonly region?: boolean }) {
  const [html, setHtml] = useState(() => localHtml(canvas.codec, pattern.content));
  useEffect(() => {
    let current = true;
    void canvas.patterns.preview(pattern.content).then((next) => { if (current) setHtml(next); }).catch(() => {});
    return () => { current = false; };
  }, [pattern, canvas]);
  return <button type="button" class={`npe-template-design${region ? " is-region-design" : ""}`} onClick={onSelect} aria-label={pattern.title} title={pattern.description ?? undefined}>
    <PreviewFrame html={html} viewport={region ? 1200 : 600} width={248} minHeight={region ? 0 : 124} wrapperClass={region ? "npe-template-design is-region-design" : "npe-template-design"} />
    <span>{pattern.title}</span>
  </button>;
}

/** 模板组件的设置只读模板实体；文章属性与发布设置留在根编辑器。 */
export function TemplatePartTab() {
  const app = useApp();
  const openHistory = useContext(OpenVisualRevisions);
  const manager = useNavigationOverlays(app);
  const state = useEditorState(app.store);
  const session = manager.active!;
  const [action, setAction] = useState<Action | null>(null);
  const card = useRef<HTMLDivElement>(null);
  const [patterns, setPatterns] = useState<readonly PatternInfo[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const service = app.store.canvas.patterns;
  const isShared = !!session?.part;
  useEffect(() => {
    if (isShared) return;
    let current = true;
    void service.list().then((list) => {
      if (current) setPatterns(list.items.filter((item) => item.blockTypes?.includes("core/template-part/navigation-overlay")));
    }).catch((reason: unknown) => { if (current) setError(reason instanceof Error ? reason.message : __("Actions.SavingFailed")); });
    return () => { current = false; };
  }, [service, isShared]);
  if (!session) return null;
  const partContentOnly = isTemplatePartContentOnly(state);
  const contents: { pos: number; title: string; id: string }[] = [];
  state.doc.descendants((node, pos) => {
    const definition = definitionOf(app.store.canvas.codec, node.type);
    if (!definition || !node.attrs.id) return true;
    if (partContentOnly && blockEditingMode(state, pos) !== "contentOnly") return true;
    if (definition.content.kind === "blocks" && definition.name !== "core/navigation") return true;
    contents.push({ pos, id: String(node.attrs.id), title: node.textContent.trim() || String(node.attrs.ariaLabel || definition.title) });
    return false;
  });
  const openAction = (next: Action) => {
    card.current?.querySelector<HTMLButtonElement>(".npe-c-dropdown > button")?.focus();
    setAction(next);
  };
  const applyDesign = (pattern: PatternInfo) => {
    let navigation: Block | undefined;
    const find = (blocks: readonly Block[]) => { for (const block of blocks) { if (block.type === "core/navigation") { navigation ??= block; } else if (block.children) find(block.children); } };
    find(app.store.canvas.getTree().blocks);
    const clone = (block: Block): Block => ({ ...block, id: newId(),
      ...(block.type === "core/navigation" && navigation ? {
        attrs: { ...block.attrs, ...(navigation.attrs?.ref ? { ref: navigation.attrs.ref } : {}) },
        ...(navigation.children ? { children: navigation.children.map(clone) } : {}),
      } : block.children ? { children: block.children.map(clone) } : {}),
    });
    manager.replaceBody(session, { ...pattern.content, blocks: pattern.content.blocks.map(clone) });
  };
  return <div class="npe-template-part-tab">
    <div class="npe-post-summary">
      <div class="npe-post-card" ref={card}>
        <h2 class="npe-post-card__title">{session.record.title}</h2>
        {!isShared && <DropdownMenu icon="more-vertical" label={__("PostSummary.Actions")} groups={[{ items: [
          { id: "duplicate", label: __("Navigation.DuplicateAction"), disabled: manager.busy, onSelect: () => openAction("duplicate") },
          { id: "rename", label: __("ListView.Rename"), disabled: manager.busy, onSelect: () => openAction("rename") },
          ...(session.record.version > 0 ? [{ id: "delete", label: __("Common.Delete"), destructive: true, disabled: manager.busy, onSelect: () => openAction("delete") }] : []),
        ] }]} />}
      </div>
      {session.record.updatedAt && <p class="npe-post-info__line">{lastEditedLabel(session.record.updatedAt)}</p>}
    </div>
    {session.part?.historyPath && session.part.entityVersion && <div class="npe-post-revisions">
      <Button variant="tertiary" onClick={openHistory}>{__("TemplateWorkbench.Revisions")}</Button>
    </div>}
    {contents.length > 0 && <PanelBody title={__("CommandPalette.Content")}>
      <div class="npe-template-content">{contents.map((item) => <Button key={item.id} variant="tertiary" onClick={() => {
        const { view } = app.store.canvas;
        view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, item.pos)));
        app.ui.set({ sidebarTab: "block" });
        view.focus();
      }}>{item.title}</Button>)}</div>
    </PanelBody>}
    {!isShared && <PanelBody title={__("Catalog.Design")}>
      {error && <p role="alert">{error}</p>}
      {!patterns && !error && <p>{__("PatternsPanel.LoadingPatterns")}</p>}
      {patterns?.length === 0 && <p>{__("Navigation.NoDesigns")}</p>}
      <div class="npe-template-designs">{patterns?.map((pattern) => <TemplateDesign key={pattern.name} pattern={pattern} canvas={session.store.canvas} onSelect={() => applyDesign(pattern)} />)}</div>
    </PanelBody>}
    {!isShared && action && <TemplateAction key={action} session={session} action={action} onClose={() => setAction(null)} />}
  </div>;
}
