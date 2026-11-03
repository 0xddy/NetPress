import { __, apiFetch } from "@netpress/editor-sdk";
import { useContext, useEffect, useId, useRef, useState } from "preact/hooks";
import { AppContext } from "../app/services";
import { navigationOverlays, overlaySlug, overlayURL, type OverlayRecord } from "../app/navigation-overlays";
import { Button } from "../app/components/Button";
import { FieldFrame } from "./controls";

/** 与当前主题匹配的模板引用；独立检查器没有外壳时不提供无法完成的入口。 */
export function NavigationOverlayControl({ value, disabled, onChange }: {
  readonly value: unknown;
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
    void apiFetch<NonNullable<typeof index>>(app.context, `${app.context.apiBase}/admin/themes/active/navigation-overlays`)
      .then((next) => { if (current) setIndex(next); })
      .catch((reason: unknown) => { if (current) setError(reason instanceof Error ? reason.message : __("Actions.SavingFailed")); });
    return () => { current = false; mounted.current = false; };
  }, [app, allowed, revision]);
  if (!app || !allowed) return null;
  const slug = index ? overlaySlug(value, index.theme) : null;
  const run = async (create: boolean) => {
    if (!index || busy || disabled) return;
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
      await manager.open(record);
    } catch (reason) {
      if (mounted.current) setError(reason instanceof Error ? reason.message : __("Actions.SavingFailed"));
    } finally { if (mounted.current) setBusy(false); }
  };
  return <div class="npe-navigation-template">
    <FieldFrame id={id} label={__("Navigation.OverlayTemplate")}>
      {index?.items.length || value ? <select id={id} class="np-select np-select--sm" value={slug ?? ""}
        disabled={disabled || busy || !index} onChange={(event) => onChange(event.currentTarget.value || null)}>
        <option value="">{__("Navigation.SelectOverlay")}</option>
        {slug && !index?.items.some((item) => item.slug === slug) && <option value={slug}>{slug}</option>}
        {index?.items.map((item) => <option key={item.slug} value={item.slug}>{item.title}</option>)}
      </select> : <Button id={id} aria-label={__("Navigation.CreateOverlay")} variant="secondary" disabled={disabled || busy || !index} busy={busy} onClick={() => void run(true)}>{__("Navigation.CreateOverlay")}</Button>}
    </FieldFrame>
    {slug && <Button variant="secondary" disabled={disabled || busy} onClick={() => void run(false)}>{__("Navigation.EditOverlay")}</Button>}
    {value && <Button variant="link" disabled={disabled || busy} onClick={() => onChange(null)}>{__("Navigation.DetachOverlay")}</Button>}
    {(!!index?.items.length || !!value) && <Button variant="secondary" disabled={disabled || busy || !index} busy={busy} onClick={() => void run(true)}>{__("Navigation.CreateOverlay")}</Button>}
    <p class="np-help">{__("Navigation.OverlayTemplateHelp")}</p>
    {error && <p role="alert">{error}</p>}
  </div>;
}
