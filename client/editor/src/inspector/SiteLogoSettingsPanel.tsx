/** 站点 Logo 面板复用媒体替换和标准设置控件。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { syncSiteLogoIcon } from "../canvas/site-logo";
import { useSiteIdentity } from "../site-identity";
import { SiteLogoMediaControl } from "../toolbar/SiteLogoControls";
import type { EditorStore } from "../ui/store";
import { NumberControl, ToggleControl } from "./controls";
import { Box } from "./supports";

export function SiteLogoSettingsPanel({ store, node, prefix, sidebar, onChange }: {
  readonly store: EditorStore; readonly node: Node; readonly prefix: string; readonly sidebar: boolean;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  const identity = useSiteIdentity(store.canvas.siteIdentity);
  const snapshot = identity?.get();
  const disabled = !store.canvas.view.editable;
  return <>
    <Box title={__("SiteLogo.Media")} sidebar={sidebar}><SiteLogoMediaControl store={store} id={String(node.attrs.id)} /></Box>
    {!!snapshot?.logoId && <Box title={__("SiteLogo.Settings")} sidebar={sidebar}>
      <NumberControl id={`${prefix}-width`} label={__("SiteLogo.Width")} value={Number(node.attrs.width) || 120} min={1} step={1} disabled={disabled}
        onChange={(width) => onChange({ width: width === null ? null : Math.max(1, Math.round(width)) }, true)} />
      <ToggleControl id={`${prefix}-isLink`} label={__("SiteIdentity.LinkToHome")} value={node.attrs.isLink !== false} disabled={disabled}
        onChange={(isLink) => onChange({ isLink }, true)} />
      {node.attrs.isLink !== false && <ToggleControl id={`${prefix}-linkTarget`} label={__("ImageLink.OpenInNewWindow")} value={node.attrs.linkTarget === "_blank"} disabled={disabled}
        onChange={(value) => onChange({ linkTarget: value ? "_blank" : "_self" }, true)} />}
      {snapshot.editable && <ToggleControl id={`${prefix}-sync`} label={__("SiteLogo.UseAsIcon")} help={__("SiteLogo.IconHelp")} value={node.attrs.shouldSyncIcon === true} disabled={disabled}
        onChange={(sync) => syncSiteLogoIcon(identity, String(node.attrs.id), sync)(store.canvas.view.state, store.canvas.view.dispatch, store.canvas.view)} />}
    </Box>}
  </>;
}
