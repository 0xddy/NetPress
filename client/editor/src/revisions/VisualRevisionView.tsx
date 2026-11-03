import { __, apiFetch, ApiError } from "@netpress/editor-sdk";
import { useEffect, useRef, useState } from "preact/hooks";
import type { AppServices } from "../app/services";
import { blockGlobals } from "../app/block-global";
import { VisualRevisionScreen } from "./VisualRevisionScreen";
import type { VisualRevisionEntry, VisualRevisionSnapshot } from "./visual-model";

interface Props {
  readonly app: AppServices;
  readonly selection: string;
  readonly select: (id: number) => void;
  readonly exit: () => void;
  readonly restored: () => void;
}

export function VisualRevisionView({ app, selection, select, exit, restored }: Props) {
  const { id, version, type } = app.post.get().record;
  const base = `${app.context.apiBase}/content/${encodeURIComponent(type)}/${id}/revisions`;
  const [entries, setEntries] = useState<readonly VisualRevisionEntry[] | null>(null);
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
  const latest = entries?.at(-1)?.id;
  const selected = selection === "latest" ? latest : Number(selection);
  const index = entries?.findIndex((entry) => entry.id === selected) ?? -1;
  const previousId = index > 0 ? entries![index - 1]!.id : null;
  const classicHref = new URL(app.data.urls.revisions!.replace("{id}", String(id)), location.href);
  if (index >= 0) classicHref.searchParams.set("revision", String(selected));

  useEffect(() => {
    const controller = new AbortController();
    void apiFetch<{ items: VisualRevisionEntry[] }>(app.context, base + "?summary=1", {
      signal: controller.signal,
    })
      .then(({ items }) => {
        if (!controller.signal.aborted) setEntries(items.slice().reverse());
      })
      .catch((e: Error) => {
        if (!controller.signal.aborted) setError(e.message);
      });
    return () => controller.abort();
  }, [app, base, attempt]);

  useEffect(() => {
    if (selection === "latest" && latest) select(latest);
  }, [selection, latest]);

  useEffect(() => {
    if (index < 0 || !selected) return;
    const controller = new AbortController();
    const load = async (key: number) => {
      const saved = cache.current.get(key);
      if (saved) return saved;
      const body = await apiFetch<VisualRevisionSnapshot>(app.context, base + "/" + key, {
        signal: controller.signal,
      });
      if (!controller.signal.aborted) {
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
  }, [app, base, selected, previousId, index, attempt]);

  const restore = async () => {
    if (busy.current || !selected || pair?.id !== selected) return;
    if (
      (app.post.isDirty() || blockGlobals(app.store).pending) &&
      !window.confirm(__("VisualRevision.DiscardEdits"))
    )
      return;
    busy.current = true;
    setRestoring(true);
    setError(null);
    try {
      await apiFetch(app.context, base + "/" + selected + "/restore", {
        method: "POST",
        body: {},
        ifMatch: `W/"${version}"`,
      });
      document.cookie = `np_flash=${encodeURIComponent(JSON.stringify({ tone: "success", text: __("RevisionsApp.Restored") }))}; path=/; max-age=300; samesite=lax`;
      restored();
    } catch (e) {
      setError(
        e instanceof ApiError && (e.status === 409 || e.status === 412)
          ? __("VisualRevision.VersionConflict")
          : e instanceof Error
            ? e.message
            : __("VisualRevision.RestoreFailed"),
      );
      busy.current = false;
      setRestoring(false);
    }
  };

  const current = index >= 0 && pair?.id === selected ? pair : null;
  const missing = entries !== null && index < 0;
  return (
    <VisualRevisionScreen
      app={app}
      entries={entries ?? []}
      selectedId={index >= 0 ? selected! : null}
      snapshot={current?.snapshot ?? null}
      previous={current?.previous ?? null}
      loading={!error && !missing && !current}
      restoring={restoring}
      error={error ?? (missing ? __("VisualRevision.Missing") : null)}
      classicHref={classicHref.href}
      onSelect={select}
      onExit={exit}
      onRestore={() => void restore()}
      onRetry={() => {
        cache.current.clear();
        setEntries(null);
        setPair(null);
        setError(null);
        setAttempt(attempt + 1);
      }}
    />
  );
}
