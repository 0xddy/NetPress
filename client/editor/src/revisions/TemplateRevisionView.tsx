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

interface PartHistory {
  readonly entityVersion: TemplatePartRecord["entityVersion"];
  readonly requiresEntity: boolean;
  readonly revisions: readonly TemplateRevision[];
}

interface Props {
  readonly app: AppServices;
  readonly historyPath: string;
  readonly selection: string;
  readonly revisionEntity: string | null;
  readonly select: (id: number, entityId?: number | null) => void;
  readonly exit: () => void;
  readonly restored: (record: TemplatePartRecord) => void;
  readonly classicHistoryUrl?: string | undefined;
  readonly part?: { readonly title: string; readonly dirty: () => boolean; readonly linked: () => boolean } | undefined;
}

/** 模板历史沿用区块差异画布，恢复时核对当前模板实体的版本。 */
export function TemplateRevisionView({ app, historyPath, selection, revisionEntity, select, exit, restored, classicHistoryUrl, part }: Props) {
  const endpoint = app.context.apiBase + historyPath;
  const isPart = !!part || app.data.region?.partHistory === true;
  const [history, setHistory] = useState<PartHistory | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [restoring, setRestoring] = useState(false);
  const pending = useRef(false);
  const entries = history?.revisions;
  const entityId = history?.entityVersion?.id ?? null;
  const missing = isPart && history && selection !== "latest" &&
    (revisionEntity !== null ? revisionEntity !== String(entityId) : history.requiresEntity);
  const latest = entries?.at(-1)?.version;
  const selected = selection === "latest" ? latest : Number(selection);
  const index = missing ? -1 : entries?.findIndex((entry) => entry.version === selected) ?? -1;
  const fallbackTitle = part?.title ?? app.post.current().title;
  const snapshot = (entry: TemplateRevision | undefined): VisualRevisionSnapshot | null => entry
    ? { title: entry.document.title || fallbackTitle, excerpt: null, body: entry.document.body } : null;
  const classic = classicHistoryUrl && index >= 0 && selected !== undefined
    ? new URL(classicHistoryUrl, window.location.href) : null;
  if (classic && selected !== undefined) {
    classic.searchParams.set("revision", String(selected));
    if (entityId !== null) classic.searchParams.set("revisionEntity", String(entityId));
  }
  const selectRevision = (id: number) => select(id, isPart ? entityId : undefined);

  useEffect(() => {
    const controller = new AbortController();
    const request = { signal: controller.signal };
    const url = new URL(endpoint, window.location.origin);
    if (isPart) url.searchParams.set("snapshot", "true");
    const load = isPart
      ? apiFetch<PartHistory>(app.context, url.href, request)
      : apiFetch<TemplateRevision[]>(app.context, endpoint, request).then(revisions => ({
        revisions, entityVersion: null, requiresEntity: false,
      }));
    void load.then((result) => {
      if (!controller.signal.aborted) setHistory({ ...result, revisions: result.revisions.slice().reverse() });
    }).catch((failure: Error) => {
      if (!controller.signal.aborted) setError(failure instanceof ApiError && failure.status === 409 && isPart
        ? __("TemplateWorkbench.HistoryConflict") : failure.message);
    });
    return () => controller.abort();
  }, [app, endpoint, attempt, isPart]);
  useEffect(() => {
    if (selection === "latest" && latest !== undefined) select(latest, isPart ? entityId : undefined);
  }, [selection, latest, select, isPart, entityId]);

  const restore = async () => {
    const entityVersion = isPart ? history?.entityVersion : readRegionEntityVersion(app.post.get().record);
    if (pending.current || selected === undefined || index < 0 || !entityVersion) return;
    const overlays = navigationOverlays(app);
    if (part ? part.linked() : app.sharedTemplatePart?.hasLinkedChanges || overlays.linkedTemplate) {
      setError(__("TemplateWorkbench.LinkedMove"));
      return;
    }
    const dirty = part ? part.dirty() : app.post.isDirty() ||
      (!app.sharedTemplatePart && (blockGlobals(app.store).pending || overlays.pending.length > 0));
    if (dirty && !window.confirm(__("VisualRevision.DiscardEdits"))) return;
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
      setError(failure instanceof ApiError && failure.status === 409
        ? isPart ? __("TemplateWorkbench.HistoryConflict") : __("VisualRevision.VersionConflict") :
        failure instanceof Error ? failure.message : __("VisualRevision.RestoreFailed"));
      pending.current = false;
      setRestoring(false);
    }
  };

  return <VisualRevisionScreen app={app} entries={(entries ?? []).map((entry) => ({
    id: entry.version, kind: "revision", authorId: entry.authorId ?? null, authorName: entry.authorName ?? null, createdAt: entry.savedAt,
    title: entry.document.title || fallbackTitle,
  }))} selectedId={index >= 0 ? selected ?? null : null} snapshot={snapshot(entries?.[index])}
    previous={snapshot(entries?.[index - 1])} loading={history === null && error === null} restoring={restoring}
    error={error ?? (missing || entries?.length && index < 0 ? __("VisualRevision.Missing") : null)} classicHref={classic?.href ?? null}
    onSelect={selectRevision} onExit={exit} onRestore={() => void restore()} onRetry={error ? () => {
      setError(null);
      setHistory(null);
      setAttempt(attempt + 1);
    } : null} />;
}
