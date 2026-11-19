import { __, apiFetch, ApiError } from "@netpress/editor-sdk";
import { useEffect, useRef, useState } from "preact/hooks";
import type { AppServices } from "../app/services";
import { VisualRevisionScreen } from "./VisualRevisionScreen";
import type { VisualRevisionEntry, VisualRevisionSnapshot } from "./visual-model";

interface Props {
  readonly app: AppServices;
  readonly selection: string;
  readonly select: (id: number) => void;
  readonly exit: () => void;
  readonly restored: () => void;
  readonly dirty: () => boolean;
  readonly navigationWorkspace?: boolean;
}

export function VisualRevisionView({ app, selection, select, exit, restored, dirty, navigationWorkspace }: Props) {
  const { id, version, type } = app.post.get().record;
  const contentUrl = `${app.context.apiBase}/content/${encodeURIComponent(type)}/${id}`;
  const base = contentUrl + "/revisions";
  const [history, setHistory] = useState<{ entries: readonly VisualRevisionEntry[]; version: number } | null>(null);
  const [pair, setPair] = useState<{
    id: number;
    snapshot: VisualRevisionSnapshot;
    previous: VisualRevisionSnapshot | null;
  } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [restoring, setRestoring] = useState(false);
  const busy = useRef(false);
  const cache = useRef(new Map<number, VisualRevisionSnapshot>());
  const entries = history?.entries;
  const latest = entries?.filter((entry) => entry.kind !== "autosave").at(-1)?.id ?? entries?.at(-1)?.id;
  const selected = selection === "latest" ? latest : Number(selection);
  const index = entries?.findIndex((entry) => entry.id === selected) ?? -1;
  const previousId = index > 0 ? entries![index - 1]!.id : null;
  const classicHref = new URL(app.data.urls.revisions!.replace("{id}", String(id)), location.href);
  const workspace = new URL(location.href).searchParams.get("siteEditorBack");
  classicHref.searchParams.set("editor", "block");
  if (workspace) classicHref.searchParams.set("siteEditorBack", workspace);
  if (navigationWorkspace) classicHref.searchParams.set("canvas", "edit");
  if (index >= 0) classicHref.searchParams.set("revision", String(selected));

  useEffect(() => {
    const controller = new AbortController();
    const request = { signal: controller.signal };
    async function loadHistory() {
      const expected = attempt > 0 ? (await apiFetch<{ version: number }>(app.context, contentUrl, request)).version : version;
      const { items } = await apiFetch<{ items: VisualRevisionEntry[] }>(app.context, base + "?summary=1&autosaves=true", request);
      if (!controller.signal.aborted) setHistory({ entries: items.slice().reverse(), version: expected });
    }
    void loadHistory()
      .catch((e: Error) => {
        if (!controller.signal.aborted) setError(e.message);
      });
    return () => controller.abort();
  }, [app, base, contentUrl, attempt, version]);

  useEffect(() => {
    if (selection === "latest" && latest) select(latest);
    else if (selection !== "latest" && history && index < 0) {
      app.notices.notify(__("VisualRevision.Missing"));
      exit();
    }
  }, [selection, latest, history, index, app, select, exit]);

  useEffect(() => {
    if (index < 0 || !selected) return;
    const controller = new AbortController();
    const load = async (key: number) => {
      const autosave = entries?.some((entry) => entry.id === key && entry.kind === "autosave");
      const saved = autosave ? undefined : cache.current.get(key);
      if (saved) return saved;
      const body = await apiFetch<VisualRevisionSnapshot>(app.context, base + "/" + key, {
        signal: controller.signal,
      });
      if (!autosave && !controller.signal.aborted) {
        cache.current.set(key, body);
        if (cache.current.size > 4) cache.current.delete(cache.current.keys().next().value!);
      }
      return body;
    };
    setError(null);
    void Promise.all([load(selected), previousId === null ? null : load(previousId)] as const)
      .then(([snapshot, previous]) => {
        if (!controller.signal.aborted) setPair({ id: selected, snapshot, previous });
      })
      .catch((e: Error) => {
        if (!controller.signal.aborted) setError(e.message);
      });
    return () => controller.abort();
  }, [app, base, selected, previousId, index, attempt, entries]);

  const restore = async () => {
    if (busy.current || !history || !selected || pair?.id !== selected) return;
    if (dirty() && !window.confirm(__("VisualRevision.DiscardEdits"))) return;
    busy.current = true;
    setRestoring(true);
    setError(null);
    try {
      const endpoint = new URL(base + "/" + selected + "/restore", location.href);
      if (entries?.[index]?.kind === "autosave" && pair.snapshot.createdAt)
        endpoint.searchParams.set("revisionAt", pair.snapshot.createdAt);
      await apiFetch(app.context, endpoint.href, {
        method: "POST",
        body: {},
        ifMatch: `W/"${history.version}"`,
      });
      document.cookie = `np_flash=${encodeURIComponent(JSON.stringify({ tone: "success", text: __("RevisionsApp.Restored") }))}; path=/; max-age=300; samesite=lax`;
      restored();
    } catch (e) {
      setError(
        e instanceof ApiError && (e.status === 409 || e.status === 412)
          ? __("VisualRevision.RefreshBeforeRestore")
          : e instanceof Error
            ? e.message
            : __("VisualRevision.RestoreFailed"),
      );
      busy.current = false;
      setRestoring(false);
    }
  };

  const current = index >= 0 && pair?.id === selected ? pair : null;
  return (
    <VisualRevisionScreen
      app={app}
      contentTitle={type === "post" || type === "page" ? app.post.get().record.title : undefined}
      design={type === "navigation" || type === "pattern" ? type : undefined}
      entries={entries ?? []}
      selectedId={index >= 0 ? selected! : null}
      snapshot={current?.snapshot ?? null}
      previous={current?.previous ?? null}
      loading={!error && (history === null || (index >= 0 && !current))}
      restoring={restoring}
      error={error}
      classicHref={index >= 0 ? classicHref.href : null}
      onSelect={select}
      onExit={exit}
      onRestore={() => void restore()}
      onRetry={() => {
        cache.current.clear();
        setHistory(null);
        setPair(null);
        setError(null);
        setAttempt(attempt + 1);
      }}
    />
  );
}
