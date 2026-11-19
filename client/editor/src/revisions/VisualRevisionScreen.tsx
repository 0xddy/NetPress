import { __, sprintf, WpIcon, Icon, type BlockTree } from "@netpress/editor-sdk";
import { useEffect, useId, useMemo, useRef, useState } from "preact/hooks";
import { MIN_PREVIEW_WIDTH, RegionResizeHandle, useCanvasLimits } from "../app/canvas/RegionResizeHandle";
import { useViewportMatch } from "../app/components/useViewportMatch";
import { treeToDoc } from "../serialize/json";
import { outlineStats, READING_RATE } from "../list-view/outline";
import { diffTrees, type BlockRow, type ChangeKind } from "./diff";
import { VisualRevisionCanvas } from "./VisualRevisionCanvas";
import type { VisualRevisionScreenProps } from "./visual-model";
import "./visual-screen.css";

const EMPTY_TREE: BlockTree = { v: 1, blocks: [] };

/** 修订工具条的图标与参考站保持相同的尺寸。 */
function Glyph({
  name,
}: {
  name: "back" | "eye" | "settings" | "close" | "more" | "user" | "jump" | "post";
}) {
  if (name === "user") return <Icon name="user" size={20} />;
  const names = {
    back: "chevron-left",
    eye: "seen",
    settings: "sidebar",
    close: "close",
    more: "more-vertical",
    jump: "arrow-down",
    post: "post",
  };
  return <WpIcon name={names[name]} />;
}

function changeLabel(kind: ChangeKind): string {
  switch (kind) {
    case "added":
      return __("VisualRevision.Added");
    case "removed":
      return __("VisualRevision.Removed");
    case "moved":
      return __("VisualRevision.Moved");
    case "changed":
      return __("VisualRevision.Changed");
    default:
      return __("VisualRevision.Unchanged");
  }
}

/** 按站点时区显示快照时间，不依赖客户端当前时间。 */
function dateLabel(value: string, props: VisualRevisionScreenProps): string {
  const date = new Date(value);
  if (!Number.isFinite(date.getTime())) return value;
  return new Intl.DateTimeFormat(props.app.context.locale, {
    year: "numeric",
    month: "long",
    day: "numeric",
    hour: "2-digit",
    minute: "2-digit",
    timeZone: props.app.data.site.timeZone,
  }).format(date);
}

function AttributeValue({ value }: { value: unknown }) {
  return (
    <span>{typeof value === "string" ? value : value == null ? "—" : JSON.stringify(value)}</span>
  );
}

/** 可视修订外壳仅管理浏览状态，正文与恢复操作由宿主提供。 */
export function VisualRevisionScreen(props: VisualRevisionScreenProps) {
  const { app, entries, selectedId, snapshot, previous, loading, restoring, error, design } = props;
  const contentCanvas = props.contentTitle !== undefined;
  const compact = useViewportMatch("(width < 782px)");
  const resizable = !contentCanvas && design !== "template" && !compact;
  const [showChanges, setShowChanges] = useState(true);
  const [sidebarOpen, setSidebarOpen] = useState(() => !contentCanvas || app.ui.get().sidebarOpen);
  const [tab, setTab] = useState<"revisions" | "block">("revisions");
  const [selectedBlockId, setSelectedBlockId] = useState<string | null>(null);
  const [stage, setStage] = useState<HTMLElement | null>(null);
  const [previewWidth, setPreviewWidth] = useState<number>();
  const frameId = useId();
  const { width: limit } = useCanvasLimits(resizable ? stage : null);
  const width = resizable && limit > MIN_PREVIEW_WIDTH ? Math.min(previewWidth ?? limit, limit) : undefined;
  const slider = useRef<HTMLInputElement>(null);
  const initiallyFocused = useRef(false);
  const settings = useRef<HTMLButtonElement>(null);
  const root = useRef<HTMLDivElement>(null);
  const selection = entries.findIndex((entry) => entry.id === selectedId);
  const selected = entries[selection];
  const rows = useMemo(
    () =>
      snapshot
        ? diffTrees(previous?.body ?? EMPTY_TREE, snapshot.body, app.store.canvas.codec.definitions)
            .rows
        : [],
    [snapshot, previous, app],
  );
  const changedRows = rows.filter((row) => row.kind !== "same");
  const selectedRow = rows.find((row) => row.id === selectedBlockId);
  const blocked = loading || restoring;
  const wordCount = useMemo(
    () => (snapshot ? outlineStats(treeToDoc(app.store.canvas.codec, snapshot.body)).words : 0),
    [app, snapshot],
  );

  useEffect(() => {
    if (!initiallyFocused.current && entries.length > 1 && !restoring && !loading && snapshot) {
      slider.current?.focus();
      initiallyFocused.current = true;
    }
  }, [entries.length, restoring, loading, snapshot]);
  useEffect(() => {
    setSelectedBlockId(null);
  }, [selectedId]);
  useEffect(() => {
    if (error && compact) setSidebarOpen(false);
  }, [error, compact]);

  function selectRevision(index: number) {
    const entry = entries[index];
    if (!restoring && entry && entry.id !== selectedId) props.onSelect(entry.id);
  }

  function selectBlock(id: string) {
    setSelectedBlockId(id);
    setTab("block");
  }

  function focusBlock(id: string) {
    const focus = () => {
      const canvas = root.current?.querySelector<HTMLIFrameElement>(
        "iframe.npe-visual-revision-canvas",
      );
      const element = Array.from(
        canvas?.contentDocument?.querySelectorAll<HTMLElement>("[data-revision-block]") ?? [],
      ).find((node) => node.dataset.revisionBlock === id);
      element?.focus();
    };
    if (compact && sidebarOpen) {
      setSidebarOpen(false);
      requestAnimationFrame(focus);
    } else {
      focus();
    }
  }

  function nextChange() {
    const index = changedRows.findIndex((row) => row.id === selectedBlockId);
    const row = changedRows[(index + 1) % changedRows.length];
    if (row) {
      selectBlock(row.id);
      focusBlock(row.id);
    }
  }

  function tabKey(event: KeyboardEvent) {
    if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
    event.preventDefault();
    const next =
      event.key === "Home"
        ? "revisions"
        : event.key === "End"
          ? "block"
          : tab === "revisions"
            ? "block"
            : "revisions";
    setTab(next);
    root.current?.querySelector<HTMLButtonElement>(`#npe-vr-tab-${next}`)?.focus();
  }

  return (
    <div ref={root} class={`npe-visual-revisions${sidebarOpen ? " has-sidebar" : ""}`}>
      <header class="npe-vr__toolbar" aria-label={__("VisualRevision.Revisions")}>
        <div class="npe-vr__tools">
          <button
            type="button"
            class="npe-vr__icon"
            aria-label={__("VisualRevision.BackToEditor")}
            title={__("VisualRevision.BackToEditor")}
            onClick={props.onExit}
            disabled={restoring}
          >
            <Glyph name="back" />
          </button>
          <button
            type="button"
            class="npe-vr__icon"
            aria-label={__("VisualRevision.ShowChanges")}
            title={__("VisualRevision.ShowChanges")}
            aria-pressed={showChanges}
            onClick={() => setShowChanges(!showChanges)}
            disabled={!snapshot || blocked}
          >
            <Glyph name="eye" />
          </button>
        </div>
        <div
          class="npe-vr__range"
          style={{
            "--npa-vr-position": `${entries.length > 1 ? (Math.max(0, selection) / (entries.length - 1)) * 100 : 0}%`,
          }}
        >
          <div class="npe-vr__range-rail" aria-hidden="true">
            {entries.map((entry, index) => (
              <span
                key={entry.id}
                class="npe-vr__range-tick"
                style={{
                  left: `${entries.length > 1 ? (index / (entries.length - 1)) * 100 : 0}%`,
                }}
              />
            ))}
          </div>
          <input
            ref={slider}
            type="range"
            min="0"
            max={Math.max(0, entries.length - 1)}
            step="1"
            value={Math.max(0, selection)}
            aria-label={__("VisualRevision.Revisions")}
            aria-valuetext={
              selected ? dateLabel(selected.createdAt, props) : __("VisualRevision.NoRevisions")
            }
            disabled={entries.length < 2 || restoring}
            onInput={(event) => selectRevision(Number(event.currentTarget.value))}
            onKeyDown={(event) => {
              if (event.key !== "PageUp" && event.key !== "PageDown") return;
              event.preventDefault();
              selectRevision(
                Math.max(
                  0,
                  Math.min(entries.length - 1, selection + (event.key === "PageUp" ? 1 : -1)),
                ),
              );
            }}
          />
          {selected && (
            <output class="npe-vr__range-date">{dateLabel(selected.createdAt, props)}</output>
          )}
        </div>
        <div class="npe-vr__actions">
          <button
            ref={settings}
            type="button"
            class="npe-vr__icon"
            aria-label={__("VisualRevision.Settings")}
            title={__("VisualRevision.Settings")}
            aria-pressed={sidebarOpen}
            aria-controls="npe-vr-sidebar"
            onClick={() => setSidebarOpen(!sidebarOpen)}
          >
            <Glyph name="settings" />
          </button>
          <button type="button" class="npe-vr__button" onClick={props.onExit} disabled={restoring}>
            {__("VisualRevision.Exit")}
          </button>
          <button
            type="button"
            class="npe-vr__button is-primary"
            onClick={props.onRestore}
            disabled={blocked || !snapshot || !selected || !!error}
          >
            {restoring ? __("VisualRevision.Restoring") : __("VisualRevision.Restore")}
          </button>
          <button
            type="button"
            class="npe-vr__icon"
            aria-label={__("VisualRevision.Options")}
            disabled
          >
            <Glyph name="more" />
          </button>
        </div>
      </header>
      <div class="npe-vr__workspace">
        <main ref={setStage} class={`npe-vr__main${snapshot && !error && !loading ? " has-canvas" : ""}${contentCanvas ? " is-content-canvas" : ""}${design ? " is-design-canvas" : ""}${resizable ? " can-resize" : ""}`}
          aria-busy={loading} inert={compact && sidebarOpen}>
          {error ? (
            <div class="npe-vr__message" role="alert">
              <p>{error}</p>
              {props.onRetry && <button
                type="button"
                class="npe-vr__button"
                onClick={props.onRetry}
                disabled={blocked}
              >
                {__("VisualRevision.Retry")}
              </button>}
            </div>
          ) : loading ? (
            <div class="npe-vr__message" role="status">
              {__("VisualRevision.Loading")}
            </div>
          ) : snapshot ? (
            <div class="npe-vr__canvas-frame" id={frameId}
              style={width === undefined ? undefined : { "--npe-vr-frame-width": `${width}px` }}>
              <VisualRevisionCanvas
                app={app}
                contentTitle={props.contentTitle}
                design={design}
                centerDesign={Boolean(design && resizable)}
                snapshot={snapshot}
                previous={previous}
                rows={rows}
                showChanges={showChanges}
                selectedBlockId={selectedBlockId}
                onSelectBlock={selectBlock}
              />
              {width !== undefined && (["left", "right"] as const).map(side => (
                <RegionResizeHandle key={side} side={side} frameId={frameId} width={width} limit={limit}
                  onChange={setPreviewWidth} />
              ))}
            </div>
          ) : (
            <div class="npe-vr__message" role="status">
              {__("VisualRevision.NoRevisions")}
            </div>
          )}
          {showChanges && snapshot && !error && !loading && (
            <div class="npe-vr__change-nav">
              <div class="npe-vr__legend">
                <span class="is-removed">{__("VisualRevision.Removed")}</span>
                <span class="is-added">{__("VisualRevision.Added")}</span>
                <span class="is-changed">{__("VisualRevision.Changed")}</span>
              </div>
              <button
                type="button"
                class="npe-vr__icon npe-vr__jump"
                aria-label={__("VisualRevision.NextChangedBlock")}
                title={__("VisualRevision.NextChangedBlock")}
                onClick={nextChange}
                disabled={changedRows.length === 0 || blocked}
              >
                <Glyph name="jump" />
              </button>
            </div>
          )}
        </main>
        {sidebarOpen && (
          <aside
            id="npe-vr-sidebar"
            class="npe-vr__sidebar"
            aria-label={__("VisualRevision.Settings")}
          >
            <div class="npe-vr__tabs" role="tablist" aria-label={__("VisualRevision.Settings")}>
              <button
                id="npe-vr-tab-revisions"
                type="button"
                role="tab"
                aria-selected={tab === "revisions"}
                aria-controls="npe-vr-panel-revisions"
                tabIndex={tab === "revisions" ? 0 : -1}
                onClick={() => setTab("revisions")}
                onKeyDown={tabKey}
              >
                {__("VisualRevision.Revisions")}
              </button>
              <button
                id="npe-vr-tab-block"
                type="button"
                role="tab"
                aria-selected={tab === "block"}
                aria-controls="npe-vr-panel-block"
                tabIndex={tab === "block" ? 0 : -1}
                onClick={() => setTab("block")}
                onKeyDown={tabKey}
              >
                {__("VisualRevision.Block")}
              </button>
              <button
                type="button"
                class="npe-vr__icon npe-vr__close"
                aria-label={__("VisualRevision.CloseSettings")}
                onClick={() => {
                  setSidebarOpen(false);
                  settings.current?.focus();
                }}
              >
                <Glyph name="close" />
              </button>
            </div>
            <div
              id="npe-vr-panel-revisions"
              role="tabpanel"
              aria-labelledby="npe-vr-tab-revisions"
              hidden={tab !== "revisions"}
            >
              <div class="npe-vr__document">
                <div class="npe-vr__document-title">
                  <Glyph name="post" />
                  <strong>
                    {(props.contentTitle ?? snapshot?.title ?? selected?.title) || __("VisualRevision.Untitled")}
                  </strong>
                </div>
                {props.classicHref && <a href={props.classicHref} target="_blank" rel="noopener">
                  {__("VisualRevision.Classic")}
                  <span aria-hidden="true"> ↗</span>
                </a>}
              </div>
              {entries.length === 0 ? (
                <p class="npe-vr__empty">{__("VisualRevision.NoRevisions")}</p>
              ) : (
                <ol class="npe-vr__timeline">
                  {[...entries].reverse().map((entry) => (
                    <li key={entry.id}>
                      <button
                        type="button"
                        class="npe-vr__entry"
                        aria-current={entry.id === selectedId ? "true" : undefined}
                        disabled={restoring}
                        onClick={() => props.onSelect(entry.id)}
                      >
                        <time dateTime={entry.createdAt}>{dateLabel(entry.createdAt, props)}</time>
                        {entry.id === selectedId && contentCanvas && entry.title !== props.contentTitle && entry.title && (
                          <span>{entry.title}</span>
                        )}
                        {entry.id === selectedId && snapshot && !loading && (
                          <span class="npe-vr__muted">
                            {sprintf(
                              __("VisualRevision.ReadingTime"),
                              wordCount,
                              Math.max(1, Math.ceil(wordCount / READING_RATE)),
                            )}
                          </span>
                        )}
                        {entry.kind === "autosave" && <span>{__("VisualRevision.Autosave")}</span>}
                        <span class="npe-vr__author">
                          <Glyph name="user" />
                          <span>{entry.authorName || __("VisualRevision.Author")}</span>
                        </span>
                      </button>
                    </li>
                  ))}
                </ol>
              )}
            </div>
            <div
              id="npe-vr-panel-block"
              role="tabpanel"
              aria-labelledby="npe-vr-tab-block"
              hidden={tab !== "block"}
            >
              {!selectedRow ? (
                <p class="npe-vr__empty">{__("VisualRevision.NoBlock")}</p>
              ) : (
                <div class="npe-vr__block-details">
                  <h2>{selectedRow.title}</h2>
                  <p class={`npe-vr__kind is-${selectedRow.kind}`}>
                    {changeLabel(selectedRow.kind)}
                  </p>
                  <button type="button" class="npe-vr__button" onClick={() => focusBlock(selectedRow.id)}>
                    {__("VisualRevision.JumpSelected")}
                  </button>
                  {selectedRow.moved && (
                    <p>
                      {sprintf(
                        __("VisualRevision.MovedPosition"),
                        selectedRow.moved.from,
                        selectedRow.moved.to,
                      )}
                    </p>
                  )}
                  {selectedRow.text && (
                    <section>
                      <h3>{__("VisualRevision.Content")}</h3>
                      <p class="npe-vr__text-diff">
                        {selectedRow.text.map((part, index) =>
                          part.kind === "del" ? (
                            <del key={index}>{part.text}</del>
                          ) : part.kind === "ins" ? (
                            <ins key={index}>{part.text}</ins>
                          ) : (
                            <span key={index}>{part.text}</span>
                          ),
                        )}
                      </p>
                    </section>
                  )}
                  {selectedRow.attrs.length > 0 && (
                    <section>
                      <h3>{__("VisualRevision.ChangedAttributes")}</h3>
                      {selectedRow.attrs.map((attr) => (
                        <div class="npe-vr__attribute" key={attr.name}>
                          <h4>{attr.label}</h4>
                          <del>
                            <AttributeValue value={attr.before} />
                          </del>
                          <ins>
                            <AttributeValue value={attr.after} />
                          </ins>
                        </div>
                      ))}
                    </section>
                  )}
                </div>
              )}
              {changedRows.length > 0 && (
                <nav class="npe-vr__blocks" aria-label={__("VisualRevision.ChangedBlocks")}>
                  <h3>{__("VisualRevision.ChangedBlocks")}</h3>
                  {changedRows.map((row: BlockRow) => (
                    <button
                      type="button"
                      key={row.id}
                      aria-current={row.id === selectedBlockId ? "true" : undefined}
                      onClick={() => selectBlock(row.id)}
                    >
                      <span class={`npe-vr__dot is-${row.kind}`} />
                      <span>{row.title}</span>
                      <span class="npe-vr__muted">{changeLabel(row.kind)}</span>
                    </button>
                  ))}
                </nav>
              )}
            </div>
          </aside>
        )}
      </div>
    </div>
  );
}
