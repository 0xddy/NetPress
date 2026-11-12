/** 站点 Logo 面板复用媒体替换和标准设置控件。 */
import { __ } from "@netpress/editor-sdk";
import { useEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { useViewportMatch } from "../app/components/useViewportMatch";
import { blockTarget } from "../canvas/blocks";
import {
  siteLogoDefaultWidth, siteLogoMediaUpdated, siteLogoResizeQuery, siteLogoSizeEditable,
  siteLogoWidthBounds, syncSiteLogoIcon,
} from "../canvas/site-logo";
import type { MediaInfo } from "../media/service";
import { useSiteIdentity } from "../site-identity";
import { SiteLogoMediaControl } from "../toolbar/SiteLogoControls";
import type { EditorStore } from "../ui/store";
import { RangeNumberControl, ToggleControl } from "./controls";
import { Box } from "./supports";

export function SiteLogoSettingsPanel({ store, node, prefix, sidebar, onChange }: {
  readonly store: EditorStore; readonly node: Node; readonly prefix: string; readonly sidebar: boolean;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  const identity = useSiteIdentity(store.canvas.siteIdentity);
  const snapshot = identity?.get();
  const logoId = snapshot?.logoId ?? 0;
  const desktop = useViewportMatch(siteLogoResizeQuery);
  const { view, media, events } = store.canvas;
  const target = blockTarget(view.state);
  const showSettings = desktop && logoId > 0 && target?.node === node && siteLogoSizeEditable(view.state, target.pos, node);
  const [source, setSource] = useState<{ id: number; bounds: ReturnType<typeof siteLogoWidthBounds> } | null>(null);
  useEffect(() => {
    if (!showSettings) return;
    let active = true;
    let sequence = 0;
    const read = async (request: Promise<MediaInfo | null>) => {
      const version = ++sequence;
      const item = await request;
      if (!item || !active || version !== sequence) return;
      let bounds = siteLogoWidthBounds(item.width, item.height);
      if (!bounds) {
        const image = new Image();
        image.src = item.url;
        await image.decode();
        bounds = siteLogoWidthBounds(image.naturalWidth, image.naturalHeight);
      }
      if (active && version === sequence) setSource({ id: logoId, bounds });
    };
    const changed = (event: Event) => {
      const item = (event as CustomEvent<MediaInfo>).detail;
      if (item.id === logoId) void read(Promise.resolve(item)).catch(() => {});
    };
    void read(media.get(logoId)).catch(() => {});
    events.addEventListener(siteLogoMediaUpdated, changed);
    return () => { active = false; events.removeEventListener(siteLogoMediaUpdated, changed); };
  }, [events, logoId, media, showSettings]);
  const bounds = showSettings && source?.id === logoId ? source.bounds : null;
  const disabled = !store.canvas.view.editable;
  return <>
    <Box title={__("SiteLogo.Media")} sidebar={sidebar}><SiteLogoMediaControl store={store} id={String(node.attrs.id)} /></Box>
    {bounds && <Box title={__("SiteLogo.Settings")} sidebar={sidebar}>
      <RangeNumberControl id={`${prefix}-width`} label={__("SiteLogo.Width")} value={Number(node.attrs.width) || null}
        initialValue={siteLogoDefaultWidth} min={bounds.min} max={bounds.max} disabled={disabled}
        onChange={(width) => onChange({ width: width === null ? null : Math.max(bounds.min, Math.min(bounds.max, Math.round(width))) }, true)} />
      <ToggleControl id={`${prefix}-isLink`} label={__("SiteIdentity.LinkToHome")} value={node.attrs.isLink !== false} disabled={disabled}
        onChange={(isLink) => onChange({ isLink }, true)} />
      {node.attrs.isLink !== false && <ToggleControl id={`${prefix}-linkTarget`} label={__("ImageLink.OpenInNewWindow")} value={node.attrs.linkTarget === "_blank"} disabled={disabled}
        onChange={(value) => onChange({ linkTarget: value ? "_blank" : "_self" }, true)} />}
      {snapshot?.editable && <ToggleControl id={`${prefix}-sync`} label={__("SiteLogo.UseAsIcon")} help={__("SiteLogo.IconHelp")} value={node.attrs.shouldSyncIcon === true} disabled={disabled}
        onChange={(sync) => syncSiteLogoIcon(identity, String(node.attrs.id), sync)(store.canvas.view.state, store.canvas.view.dispatch, store.canvas.view)} />}
    </Box>}
  </>;
}
