import { __, sprintf } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { isPublished, saveDraft, update } from "../actions";
import { Button } from "../components/Button";
import { useSeparatorGlobals } from "../components/useSeparatorGlobals";
import { useApp, usePost } from "../services";
import { CheckboxControl } from "./controls/controls";
import "./site-changes.css";

/** 分别保存站点样式与文章；站点写入失败时不继续写文章。 */
export function SiteChangesPanel() {
  const app = useApp();
  const post = usePost(app.post);
  const globals = useSeparatorGlobals(app.store);
  const postDirty = app.post.isDirty();
  const [stylesSelected, setStylesSelected] = useState(true);
  const [postSelected, setPostSelected] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const inFlight = useRef(false);
  const panel = useRef<HTMLDivElement>(null);
  const busy = saving || globals.busy || post.saving !== null;
  const count = Number(globals.pending) + Number(postDirty);
  const selected = (globals.pending && stylesSelected) || (postDirty && postSelected);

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
    setSaving(true);
    setError(null);
    try {
      if (stylesSelected && globals.pending) await globals.save();
      if (postSelected && app.post.isDirty()) {
        const ok = await (isPublished(app.post.get().record.status) ? update(app) : saveDraft(app));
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
        {postDirty && (
          <section class="npe-site-changes__entity">
            <CheckboxControl
              label={app.data.type.label}
              checked={postSelected}
              disabled={busy}
              onChange={setPostSelected}
            />
            <div class="npe-site-changes__details">
              <p>{__("SiteChanges.ModifiedContent")}</p>
              <strong>{app.post.current().title.trim() || __("PublishPanel.NoTitle")}</strong>
              <p>{app.data.type.label}</p>
            </div>
          </section>
        )}
      </div>
    </div>
  );
}
