import { __, sprintf } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { isPublished, saveDraft, update } from "../actions";
import { Button } from "../components/Button";
import { useRelatedDiscussions } from "../components/useRelatedDiscussions";
import { useBlockGlobals } from "../components/useBlockGlobals";
import { useApp, usePost } from "../services";
import { CheckboxControl } from "./controls/controls";
import "./site-changes.css";
import { useNavigationMenus } from "../../navigation-menus";
import { useNavigationOverlays } from "../navigation-overlays";
import { useSiteIdentity, type IdentityField } from "../../site-identity";
import { PanelBody } from "../components/PanelBody";

/** 分别保存站点样式与文章；站点写入失败时不继续写文章。 */
export function SiteChangesPanel() {
  const app = useApp();
  const overlays = useNavigationOverlays(app);
  const menus = useNavigationMenus(app);
  const [excludedMenus, setExcludedMenus] = useState<ReadonlySet<number>>(new Set());
  const root = overlays.root;
  const post = usePost(root.post);
  const related = useRelatedDiscussions(root.store.canvas.relatedDiscussions);
  const relatedDrafts = related?.pending ?? [];
  const [excludedDiscussions, setExcludedDiscussions] = useState<ReadonlySet<string>>(new Set());
  const selectedDiscussions = relatedDrafts.filter((item) => !excludedDiscussions.has(item.key)).map((item) => item.key);
  const globals = useBlockGlobals(root.store);
  const identity = useSiteIdentity(root.siteIdentity);
  const siteFields = identity?.pending ?? [];
  const [excludedFields, setExcludedFields] = useState<readonly IdentityField[]>([]);
  const selectedFields = siteFields.filter((key) => !excludedFields.includes(key));
  const linked = overlays.linkedParts;
  const linkedTemplate = overlays.linkedTemplate;
  const partsOnly = linked.size > 0 && !linkedTemplate;
  const postDirty = root.post.isDirty() || linkedTemplate;
  const templates = overlays.pending.filter(session => !linked.has(session));
  const [excludedTemplates, setExcludedTemplates] = useState<ReadonlySet<string>>(new Set());
  const [stylesSelected, setStylesSelected] = useState(true);
  const [postSelected, setPostSelected] = useState(true);
  const [partsSelected, setPartsSelected] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const inFlight = useRef(false);
  const panel = useRef<HTMLDivElement>(null);
  const busy = saving || !!related?.busy || menus.busy || overlays.busy || globals.busy || post.saving !== null;
  const count = relatedDrafts.length + Number(globals.pending) + Number(postDirty) + Number(partsOnly) + templates.length + menus.pending.length + siteFields.length;
  const selected = selectedDiscussions.length > 0 || menus.pending.some((item) => !excludedMenus.has(item.record.id)) || selectedFields.length > 0 || (globals.pending && stylesSelected) || (postDirty && postSelected) || (partsOnly && partsSelected) || templates.some((item) => !excludedTemplates.has(`${item.record.theme}//${item.record.slug}`));

  useLayoutEffect(() => {
    const previous = document.activeElement;
    panel.current?.querySelector<HTMLButtonElement>("button")?.focus();
    return () => {
      if (previous instanceof HTMLElement && previous.isConnected) previous.focus();
    };
  }, []);

  const save = async () => {
    if (inFlight.current || busy || !selected) return;
    inFlight.current = true;
    overlays.busy = true;
    overlays.notify();
    setSaving(true);
    setError(null);
    try {
      for (const menu of menus.pending) if (!excludedMenus.has(menu.record.id)) await menus.save(menu);
      if (selectedFields.length) await identity?.save(selectedFields);
      if (stylesSelected && globals.pending) await globals.save();
      for (const template of templates) {
        if (!excludedTemplates.has(`${template.record.theme}//${template.record.slug}`)) await overlays.save(template);
      }
      if (selectedDiscussions.length) await related?.save(selectedDiscussions);
      if (partsOnly && partsSelected || linkedTemplate && postSelected) {
        await overlays.saveLinkedParts();
      }
      if (!linkedTemplate && postSelected && root.post.isDirty()) {
        const ok = await (isPublished(root.post.get().record.status) ? update(root) : saveDraft(root));
        if (!ok) {
          setError(__("Actions.SavingFailed"));
          return;
        }
      }
      app.ui.set({ publishPanel: null });
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : __("Actions.SavingFailed"));
    } finally {
      inFlight.current = false;
      overlays.busy = false;
      overlays.notify();
      setSaving(false);
    }
  };

  return (
    <div
      class="npe-publish-panel npe-site-changes"
      ref={panel}
      onKeyDown={(event) => {
        if (event.key === "Escape" && !busy) {
          event.preventDefault();
          event.stopPropagation();
          app.ui.set({ publishPanel: null });
        }
      }}
    >
      <div class="npe-publish-panel__header">
        <div class="npe-publish-panel__header-cancel">
          <Button
            variant="secondary"
            size="compact"
            disabled={busy}
            onClick={() => app.ui.set({ publishPanel: null })}
          >
            {__("Common.Cancel")}
          </Button>
        </div>
        <div class="npe-publish-panel__header-publish">
          <Button
            variant="primary"
            size="compact"
            busy={busy}
            disabled={busy || !selected}
            onClick={() => void save()}
          >
            {busy
              ? __("PublishButton.Saving")
              : error
                ? __("SiteChanges.Retry")
                : __("Common.Save")}
          </Button>
        </div>
      </div>
      <div class="npe-publish-panel__content">
        <div class="npe-site-changes__intro">
          <h2>{__("SiteChanges.ReadyToSave")}</h2>
          <p>{sprintf(__("SiteChanges.PendingCount"), count)}</p>
        </div>
        {error && (
          <div class="npe-site-changes__error" role="alert">
            <p>{error}</p>
            {globals.pending && (
              <Button
                variant="link"
                disabled={busy}
                onClick={() => {
                  globals.undo();
                  setError(null);
                }}
              >
                {__("Header.Undo")}
              </Button>
            )}
          </div>
        )}
        {siteFields.length > 0 && <PanelBody title={__("AccountPage.Site")}>
          <p>{siteFields.length === 1 ? __("SiteIdentity.AffectsSite") : __("SiteIdentity.ChangesAffectSite")}</p>
          {siteFields.map((field) => <CheckboxControl key={field}
            label={field === "name" ? __("Decorations.Title") : field === "description" ? __("SetupPage.Tagline") : field === "logoId" ? __("SiteIdentity.Logo") : __("SiteIdentity.Icon")}
            checked={!excludedFields.includes(field)} disabled={busy}
            onChange={(checked) => setExcludedFields((previous) => checked ? previous.filter((key) => key !== field) : [...previous, field])}
          />)}
        </PanelBody>}
        {globals.pending && (
          <section class="npe-site-changes__entity">
            <CheckboxControl
              label={__("SiteChanges.GlobalStyles")}
              checked={stylesSelected}
              disabled={busy}
              onChange={setStylesSelected}
            />
            <div class="npe-site-changes__details">
              <strong>{__("SiteChanges.CustomStyles")}</strong>
              <p>{__("SiteChanges.SeparatorBlocks")}</p>
            </div>
          </section>
        )}
        {relatedDrafts.length > 0 && <PanelBody title={__("RelatedDiscussions.Title")}>
          {relatedDrafts.map((draft) => {
            const title = draft.owner.title.trim() || __("RelatedDiscussions.Untitled");
            return <section class="npe-site-changes__entity" key={draft.key}>
              <CheckboxControl
                label={sprintf((draft.commentsOpen ? __("RelatedDiscussions.EnableFor") : __("RelatedDiscussions.DisableFor")), title)}
                checked={!excludedDiscussions.has(draft.key)} disabled={busy}
                onChange={(checked) => setExcludedDiscussions((previous) => {
                  const next = new Set(previous);
                  if (checked) next.delete(draft.key); else next.add(draft.key);
                  return next;
                })}
              />
              <div class="npe-site-changes__details">
                {draft.error && <p role="alert">{draft.error}</p>}
                {draft.conflict && <Button variant="link" disabled={busy} onClick={() => {
                  setError(null);
                  void related?.reload(draft.key).catch((reason: unknown) => setError(reason instanceof Error ? reason.message : __("Actions.SavingFailed")));
                }}>{__("RelatedDiscussions.ReloadConflict")}</Button>}
                <Button variant="link" disabled={busy} onClick={() => related?.discard(draft.key)}>{__("RelatedDiscussions.Discard")}</Button>
              </div>
            </section>;
          })}
        </PanelBody>}
        {postDirty && (
          <section class="npe-site-changes__entity">
            <CheckboxControl
              label={root.data.type.label}
              checked={postSelected}
              disabled={busy}
              onChange={setPostSelected}
            />
            <div class="npe-site-changes__details">
              <p>{__("SiteChanges.ModifiedContent")}</p>
              <strong>{root.post.current().title.trim() || __("PublishPanel.NoTitle")}</strong>
              <p>{root.data.type.label}</p>
              {linkedTemplate && <p>{__("TemplateWorkbench.LinkedMove")} {[...linked].map(session => session.record.title).join(" / ")}</p>}
            </div>
          </section>
        )}
        {partsOnly && <section class="npe-site-changes__entity">
          <CheckboxControl label={__("Navigation.TemplatePart")} checked={partsSelected} disabled={busy} onChange={setPartsSelected} />
          <div class="npe-site-changes__details">
            <strong>{[...linked].map(session => session.record.title).join(" / ")}</strong>
            <p>{__("TemplateWorkbench.LinkedMove")}</p>
          </div>
        </section>}
        {menus.pending.map((menu) => <section class="npe-site-changes__entity" key={`menu:${menu.record.id}`}>
          <CheckboxControl label={__("CommandPalette.Navigation")} checked={!excludedMenus.has(menu.record.id)} disabled={busy}
            onChange={(checked) => setExcludedMenus((previous) => { const next = new Set(previous); if (checked) next.delete(menu.record.id); else next.add(menu.record.id); return next; })} />
          <div class="npe-site-changes__details"><strong>{menu.record.title}</strong>
            <Button variant="link" disabled={busy} onClick={() => menus.discard(menu)}>{__("Navigation.DiscardMenu")}</Button>
          </div>
        </section>)}
        {templates.map((template) => {
          const key = `${template.record.theme}//${template.record.slug}`;
          return <section class="npe-site-changes__entity" key={key}>
            <CheckboxControl label={__("Navigation.TemplatePart")} checked={!excludedTemplates.has(key)} disabled={busy}
              onChange={(checked) => setExcludedTemplates((previous) => {
                const next = new Set(previous);
                if (checked) next.delete(key); else next.add(key);
                return next;
              })} />
            <div class="npe-site-changes__details"><strong>{template.record.title}</strong></div>
          </section>;
        })}
      </div>
    </div>
  );
}
