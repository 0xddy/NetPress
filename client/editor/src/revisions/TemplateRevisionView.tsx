import { __, ApiError, apiFetch, type BlockTree } from "@netpress/editor-sdk";
import { useEffect, useRef, useState } from "preact/hooks";
import { blockGlobals } from "../app/block-global";
import { navigationOverlays, type TemplatePartRecord } from "../app/navigation-overlays";
import { readRegionEntityVersion } from "../app/region";
import type { AppServices } from "../app/services";
import { VisualRevisionScreen } from "./VisualRevisionScreen";
import type { VisualRevisionSnapshot } from "./visual-model";

interface TemplateRevision {
  readonly version: number;
  readonly savedAt: string;
  readonly authorId?: number | null;
  readonly authorName?: string | null;
  readonly document: { readonly title: string | null; readonly body: BlockTree };
}

interface Props {
  readonly app: AppServices;
  readonly historyPath: string;
  readonly selection: string;
  readonly select: (id: number) => void;
  readonly exit: () => void;
  readonly restored: (record: TemplatePartRecord) => void;
  readonly classicHistoryUrl?: string | undefined;
  readonly part?: { readonly version: TemplatePartRecord["entityVersion"]; readonly title: string; readonly dirty: () => boolean; readonly linked: () => boolean } | undefined;
}

/** 模板历史沿用区块差异画布，恢复时核对当前模板实体的版本。 */
export function TemplateRevisionView({ app, historyPath, selection, select, exit, restored, classicHistoryUrl, part }: Props) {
  const endpoint = app.context.apiBase + historyPath;
  const [entries, setEntries] = useState<readonly TemplateRevision[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [restoring, setRestoring] = useState(false);
  const pending = useRef(false);
  const latest = entries?.at(-1)?.version;
  const selected = selection === "latest" ? latest : Number(selection);
  const index = entries?.findIndex((entry) => entry.version === selected) ?? -1;
  const fallbackTitle = part?.title ?? app.post.current().title;
  const snapshot = (entry: TemplateRevision | undefined): VisualRevisionSnapshot | null => entry
    ? { title: entry.document.title || fallbackTitle, excerpt: null, body: entry.document.body } : null;
  const classic = classicHistoryUrl && index >= 0 && selected !== undefined
    ? new URL(classicHistoryUrl, window.location.href) : null;
  if (classic && selected !== undefined) classic.searchParams.set("revision", String(selected));

  useEffect(() => {
    const controller = new AbortController();
    void apiFetch<TemplateRevision[]>(app.context, endpoint, { signal: controller.signal })
      .then((result) => { if (!controller.signal.aborted) setEntries(result.slice().reverse()); })
      .catch((failure: Error) => { if (!controller.signal.aborted) setError(failure.message); });
    return () => controller.abort();
  }, [app, endpoint, attempt]);
  useEffect(() => {
    if (selection === "latest" && latest !== undefined) select(latest);
  }, [selection, latest, select]);

  const restore = async () => {
    const entityVersion = part ? part.version : readRegionEntityVersion(app.post.get().record);
    if (pending.current || selected === undefined || index < 0 || !entityVersion) return;
    const overlays = navigationOverlays(app);
    if (part ? part.linked() : app.sharedTemplatePart?.hasLinkedChanges || overlays.linkedTemplate) {
      setError(__("TemplateWorkbench.LinkedMove"));
      return;
    }
    if ((part ? part.dirty() : app.post.isDirty() || blockGlobals(app.store).pending || overlays.pending.length > 0) &&
        !window.confirm(__("VisualRevision.DiscardEdits"))) return;
    pending.current = true;
    setRestoring(true);
    setError(null);
    try {
      const url = new URL(endpoint, window.location.origin);
      url.pathname += "/restore";
      url.searchParams.set("revision", String(selected));
      const record = await apiFetch<TemplatePartRecord>(app.context, url.href, { method: "POST", body: { entityVersion } });
      restored(record);
    } catch (failure) {
      setError(failure instanceof ApiError && failure.status === 409 ? __("VisualRevision.VersionConflict") :
        failure instanceof Error ? failure.message : __("VisualRevision.RestoreFailed"));
      pending.current = false;
      setRestoring(false);
    }
  };

  return <VisualRevisionScreen app={app} entries={(entries ?? []).map((entry) => ({
    id: entry.version, kind: "revision", authorId: entry.authorId ?? null, authorName: entry.authorName ?? null, createdAt: entry.savedAt,
    title: entry.document.title || fallbackTitle,
  }))} selectedId={index >= 0 ? selected ?? null : null} snapshot={snapshot(entries?.[index])}
    previous={snapshot(entries?.[index - 1])} loading={entries === null && error === null} restoring={restoring}
    error={error ?? (entries?.length && index < 0 ? __("VisualRevision.Missing") : null)} classicHref={classic?.href ?? null}
    onSelect={select} onExit={exit} onRestore={() => void restore()} onRetry={() => {
      setError(null);
      setEntries(null);
      setAttempt(attempt + 1);
    }} />;
}
