import { __, apiFetch, sprintf, WpIcon } from "@netpress/editor-sdk";
import { useContext, useEffect, useId, useRef, useState } from "preact/hooks";
import { AppContext, type AppServices } from "../app/services";
import { navigationOverlays, overlaySlug, overlayURL, useNavigationOverlays, type OverlayRecord } from "../app/navigation-overlays";
import { Button } from "../app/components/Button";
import { PreviewFrame } from "../inserter/PreviewFrame";

function OverlayThumbnail({ app, theme, slug }: { readonly app: AppServices; readonly theme: string; readonly slug: string }) {
  const manager = useNavigationOverlays(app);
  const session = manager.sessions.get(`${theme}//${slug}`);
  const doc = session?.store.canvas.view.state.doc;
  const revision = manager.indexRevision;
  const patterns = app.store.canvas.patterns;
  const [preview, setPreview] = useState<string | null>();
  useEffect(() => {
    const request = new AbortController();
    setPreview(undefined);
    const render = async () => {
      const body = session?.store.canvas.getTree() ?? (await apiFetch<OverlayRecord>(app.context, overlayURL(app, theme, slug), { signal: request.signal })).body;
      if (request.signal.aborted) return;
      const html = await patterns.preview(body, true);
      if (!request.signal.aborted) setPreview(html);
    };
    void render().catch(() => { if (!request.signal.aborted) setPreview(null); });
    return () => request.abort();
  }, [app, theme, slug, patterns, session, doc, revision]);
  return <div class="npe-navigation-template__preview" role="region" aria-label={__("Navigation.OverlayTemplatePreview")} tabIndex={0}>
    {preview === undefined ? <span class="npe-navigation-template__preview-status" role="status" aria-label={__("ThemeDesign.PreviewLoading")}>
      <span class="np-spinner" aria-hidden="true" />
    </span> : preview === null ? <p class="npe-navigation-template__preview-status" role="status">{__("ThemeDesign.PreviewUnavailable")}</p> :
      <PreviewFrame html={preview} viewport={400} width={248} minHeight={198} class="is-directory-preview" wrapperClass="npe-navigation-template__preview" />}
  </div>;
}

/** 与当前主题匹配的模板引用；独立检查器没有外壳时不提供无法完成的入口。 */
export function NavigationOverlayControl({ value, mode, disabled, onChange }: {
  readonly value: unknown;
  readonly mode?: unknown;
  readonly disabled: boolean;
  readonly onChange: (slug: string | null) => void;
}) {
  const app = useContext(AppContext);
  const id = useId();
  const [index, setIndex] = useState<{ theme: string; items: { slug: string; title: string }[] } | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const mounted = useRef(true);
  const allowed = !!app?.context.user.capabilities.includes("site:themes");
  const [revision, setRevision] = useState(0);
  useEffect(() => {
    if (!app) return;
    const manager = navigationOverlays(app);
    return manager.subscribe(() => setRevision(manager.indexRevision));
  }, [app]);
  useEffect(() => {
    mounted.current = true;
    if (!app || !allowed) return;
    let current = true;
    setIndex(null);
    setError(null);
    void apiFetch<NonNullable<typeof index>>(app.context, `${app.context.apiBase}/admin/themes/active/navigation-overlays`)
      .then((next) => { if (current) setIndex(next); })
      .catch((reason: unknown) => { if (current) setError(reason instanceof Error ? reason.message : __("Actions.SavingFailed")); });
    return () => { current = false; mounted.current = false; };
  }, [app, allowed, revision]);
  if (!app || !allowed) return null;
  const slug = index ? overlaySlug(value, index.theme) : null;
  const selected = index?.items.find((item) => item.slug === slug);
  const missing = !!slug && !!index?.items.length && !selected;
  const inactive = disabled || busy || !index;
  const run = async (create: boolean) => {
    if (!index || busy || disabled || (!create && !selected)) return;
    setBusy(true);
    setError(null);
    try {
      const manager = navigationOverlays(app);
      const cached = !create && slug ? manager.sessions.get(`${index.theme}//${slug}`) : null;
      const record = cached?.record ?? await apiFetch<OverlayRecord>(app.context,
        overlayURL(app, index.theme, create ? undefined : slug!), { method: create ? "POST" : "GET" });
      if (create) {
        onChange(record.slug);
        setIndex({ ...index, items: [...index.items, { slug: record.slug, title: record.title }] });
      }
      const device = app.data.siteEditor ? (mode === "always" ? app.ui.get().device : "mobile") : undefined;
      await manager.open(record, device);
    } catch (reason) {
      if (mounted.current) setError(reason instanceof Error ? reason.message : __("Actions.SavingFailed"));
    } finally { if (mounted.current) setBusy(false); }
  };
  // 整句保留占位符，由译文决定链接顺序，不解析 HTML 或拆散自然语言。
  const warning = __("Navigation.MissingOverlayWarning").split(/(\{[01]\})/).map((part) => {
    if (part === "{0}") return <Button variant="link" disabled={inactive} onClick={() => onChange(null)}>{__("Navigation.ResetDefaultOverlay")}</Button>;
    if (part === "{1}") return <Button variant="link" disabled={inactive} busy={busy} onClick={() => void run(true)}>{__("Navigation.CreateNewOverlay")}</Button>;
    return part;
  });
  return <div class="npe-navigation-template">
    <h3 id={`${id}-label`} class="npe-navigation-template__heading">{__("Navigation.OverlayTemplate")}</h3>
    {index && !index.items.length ?
      <Button id={id} class="npe-navigation-template__create-prominent" aria-label={__("Navigation.CreateOverlay")} variant="secondary" disabled={inactive} busy={busy} onClick={() => void run(true)}>{__("Navigation.CreateOverlay")}</Button> : <>
        <Button class="npe-navigation-template__create" size="small" icon="plus" label={__("Navigation.CreateNewOverlayTemplate")}
          disabled={inactive} busy={busy} onClick={() => void run(true)} />
        <div class="npe-navigation-template__controls">
          <div class="npe-navigation-template__select">
            <div class="npe-navigation-template__field">
            <select id={id} class="np-select" aria-labelledby={`${id}-label`} aria-describedby={`${id}-help`} value={slug ?? ""}
              disabled={inactive} onChange={(event) => { if (!inactive) onChange(event.currentTarget.value || null); }}>
              <option value="">{__("Common.Default")}</option>
              {missing && <option value={slug!}>{sprintf(__("Navigation.MissingOverlayTitle"), slug!)}</option>}
              {index?.items.map((item) => <option key={item.slug} value={item.slug}>{item.title}</option>)}
            </select>
              <WpIcon name="chevron-down" size={24} />
            </div>
            <p id={`${id}-help`} class="np-help">{__("Navigation.SelectOverlayHelp")}</p>
          </div>
          {selected && <Button class="npe-navigation-template__edit" variant="secondary" label={sprintf(__("Navigation.EditOverlayTitle"), selected.title)}
            disabled={inactive} onClick={() => void run(false)}>{__("Navigation.EditOverlay")}</Button>}
        </div>
      </>}
    {missing && <div class="npe-navigation-template__warning" role="status" aria-label={__("Navigation.OverlayWarning")}>{warning}</div>}
    <p class="np-help">{__("Navigation.OverlayTemplateHelp")}</p>
    {index && selected && <OverlayThumbnail key={`${index.theme}//${selected.slug}`} app={app} theme={index.theme} slug={selected.slug} />}
    {error && <p role="alert">{error}</p>}
  </div>;
}
