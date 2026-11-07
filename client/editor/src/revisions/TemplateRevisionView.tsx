import { __, ApiError, apiFetch, type BlockTree } from "@netpress/editor-sdk";
import { useEffect, useRef, useState } from "preact/hooks";
import { blockGlobals } from "../app/block-global";
import { navigationOverlays } from "../app/navigation-overlays";
import { readRegionEntityVersion } from "../app/region";
import type { AppServices } from "../app/services";
import { VisualRevisionScreen } from "./VisualRevisionScreen";
import type { VisualRevisionSnapshot } from "./visual-model";

interface TemplateRevision {
  readonly version: number;
  readonly savedAt: string;
  readonly document: { readonly title: string | null; readonly body: BlockTree };
}

interface Props {
  readonly app: AppServices;
  readonly historyPath: string;
  readonly selection: string;
  readonly select: (id: number) => void;
  readonly exit: () => void;
  readonly restored: () => void;
}

/** 模板历史沿用区块差异画布，恢复时核对当前模板实体的版本。 */
export function TemplateRevisionView({ app, historyPath, selection, select, exit, restored }: Props) {
  const endpoint = app.context.apiBase + historyPath;
  const [entries, setEntries] = useState<readonly TemplateRevision[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [restoring, setRestoring] = useState(false);
  const pending = useRef(false);
  const latest = entries?.at(-1)?.version;
  const selected = selection === "latest" ? latest : Number(selection);
  const index = entries?.findIndex((entry) => entry.version === selected) ?? -1;
  const snapshot = (entry: TemplateRevision | undefined): VisualRevisionSnapshot | null => entry
    ? { title: entry.document.title || app.post.current().title, excerpt: null, body: entry.document.body } : null;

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
    const entityVersion = readRegionEntityVersion(app.post.get().record);
    if (pending.current || selected === undefined || index < 0 || !entityVersion) return;
    if ((app.post.isDirty() || blockGlobals(app.store).pending || navigationOverlays(app).pending.length > 0) &&
        !window.confirm(__("VisualRevision.DiscardEdits"))) return;
    pending.current = true;
    setRestoring(true);
    setError(null);
    try {
      const url = new URL(endpoint, window.location.origin);
      url.pathname += "/restore";
      url.searchParams.set("revision", String(selected));
      await apiFetch(app.context, url.href, { method: "POST", body: { entityVersion } });
      restored();
    } catch (failure) {
      setError(failure instanceof ApiError && failure.status === 409 ? __("VisualRevision.VersionConflict") :
        failure instanceof Error ? failure.message : __("VisualRevision.RestoreFailed"));
      pending.current = false;
      setRestoring(false);
    }
  };

  return <VisualRevisionScreen app={app} entries={(entries ?? []).map((entry) => ({
    id: entry.version, kind: "revision", authorId: null, authorName: null, createdAt: entry.savedAt,
    title: entry.document.title || app.post.current().title,
  }))} selectedId={index >= 0 ? selected ?? null : null} snapshot={snapshot(entries?.[index])}
    previous={snapshot(entries?.[index - 1])} loading={entries === null && error === null} restoring={restoring}
    error={error ?? (entries?.length && index < 0 ? __("VisualRevision.Missing") : null)} classicHref={null}
    onSelect={select} onExit={exit} onRestore={() => void restore()} onRetry={() => {
      setError(null);
      setEntries(null);
      setAttempt(attempt + 1);
    }} />;
}
