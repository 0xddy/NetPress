/** A versioned entity participating in the current site editor session. */
export interface WorkspaceChange {
  readonly key: string;
  readonly label: string;
  title(): string;
  dirty(): boolean;
  save(): Promise<boolean>;
  readonly conflictResolution?: {
    available(): boolean;
    overwrite(): Promise<boolean>;
  };
}

interface WorkspaceSession {
  readonly changes: Map<string, WorkspaceChange>;
  readonly sources: Set<() => WorkspaceChange[]>;
  readonly events: EventTarget;
  readonly stylePreviews: Map<string, () => Iterable<[string, string]> | undefined>;
  identityPreview?: () => IdentityPreview | undefined;
  relatedPatterns: number;
  reviewing: boolean;
}

interface IdentityPreview {
  readonly name: string;
  readonly description: string;
  readonly logoId: number;
  readonly iconId: number;
}

declare global {
  interface Window {
    netpressSiteWorkspace?: WorkspaceSession;
  }
}

const RELATED_PATTERN_PATH = /^\/admin\/(?:patterns|content\/pattern)\/[1-9][0-9]*$/;

/** Normalizes canonical and legacy related pattern editor routes. */
export function relatedPatternPath(url: URL): string | null {
  const path = url.pathname.replace(/\/$/, "");
  return RELATED_PATTERN_PATH.test(path) ? path : null;
}

/** A related pattern is a full, same-origin admin editor hosted by this workspace. */
export function relatedPatternOwner(): Window | null {
  return window.frameElement?.parentElement?.hasAttribute("data-np-related-pattern") === true &&
    relatedPatternPath(new URL(location.href)) !== null &&
    new URLSearchParams(location.search).get("np-related-editor") === "1" ? window.parent : null;
}

/** NP/UI and the block editor are delivered in separate bundles. */
export function siteWorkspace(): WorkspaceSession {
  const owner = relatedPatternOwner() ?? window;
  return (owner.netpressSiteWorkspace ??= {
    changes: new Map(),
    sources: new Set(),
    events: new EventTarget(),
    stylePreviews: new Map(),
    relatedPatterns: 0,
    reviewing: false,
  });
}

export function notifyWorkspace(): void {
  siteWorkspace().events.dispatchEvent(new Event("change"));
}

export function pendingWorkspaceChanges(): WorkspaceChange[] {
  const { changes, sources } = siteWorkspace();
  const pending = new Map([...changes].filter(([, change]) => change.dirty()));
  for (const source of sources) {
    for (const change of source()) {
      if (!pending.has(change.key) && change.dirty()) pending.set(change.key, change);
    }
  }
  return [...pending.values()];
}

export function registerWorkspaceSource(source: () => WorkspaceChange[]): () => void {
  const { sources } = siteWorkspace();
  sources.add(source);
  notifyWorkspace();
  return () => {
    sources.delete(source);
    notifyWorkspace();
  };
}

export function registerWorkspaceChange(change: WorkspaceChange): () => void {
  const { changes } = siteWorkspace();
  changes.set(change.key, change);
  notifyWorkspace();
  return () => {
    if (changes.get(change.key) === change) {
      changes.delete(change.key);
      notifyWorkspace();
    }
  };
}

export function openWorkspaceReview(): void {
  siteWorkspace().events.dispatchEvent(new CustomEvent("review", { detail: document.activeElement }));
}

const SITE_EDITOR =
  /^\/admin\/site-editor(?:\/(?:identity|pages|styles|templates(?:\/edit)?|patterns(?:\/parts\/[^/]+)?|navigation(?:\/\d+)?))?\/?$/;

/** Standalone content editors only join through a validated design return path. */
export function isWorkspaceUrl(url: URL): boolean {
  if (url.origin !== location.origin) return false;
  if (SITE_EDITOR.test(url.pathname)) return true;
  if (url.searchParams.get("editor") !== "block") return false;
  if (/^\/admin\/content\/navigation\/\d+\/?$/.test(url.pathname)) return true;
  if (!/^\/admin\/(?:pages|patterns|content\/(?:page|pattern))\/(?:new|\d+)\/?$/.test(url.pathname)) return false;
  const back = url.searchParams.get("siteEditorBack");
  return back !== null && SITE_EDITOR.test(back.split(/[?#]/, 1)[0] ?? "");
}

export function canReviewWorkspace(): boolean {
  return isWorkspaceUrl(new URL((relatedPatternOwner() ?? window).location.href)) || siteWorkspace().relatedPatterns > 0;
}
