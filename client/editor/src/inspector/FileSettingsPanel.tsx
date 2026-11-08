/** 原生条件、单项与全部重置；附件页只从媒体服务读取。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { fileUpdate, fileWritable } from "../canvas/file";
import type { EditorStore } from "../ui/store";
import { SelectControl, ToggleControl } from "./controls";
import "./FiniteSettingsPanel.css";
export function FileSettingsPanel({ store, node, prefix }: { readonly store: EditorStore; readonly node: Node; readonly prefix: string }) {
  const view = store.canvas.view;
  const [attachment, setAttachment] = useState<string | undefined>();
  useEffect(() => { let alive = true; setAttachment(undefined); if (typeof node.attrs.media === "number") void store.media.get(node.attrs.media).then(info => { if (alive) setAttachment(info?.attachmentUrl); }).catch(() => {}); return () => { alive = false; }; }, [store.media, node.attrs.media]);
  if (!node.attrs.href) return null;
  const update = (patch: Record<string, unknown>) => fileUpdate(node.attrs.id, patch)(view.state, view.dispatch, view);
  const disabled = (keys: string[]) => !fileWritable(view, node, keys, true);
  const embed = node.attrs.displayPreview === true;
  const height = node.attrs.previewHeight ?? 600;
  const maximum = Math.max(2000, height);
  const changeHeight = (value: string) => {
    const parsed = parseInt(value, 10);
    if (Number.isFinite(parsed)) update({ previewHeight: Math.max(200, Math.min(maximum, parsed)) });
  };
  const heading = (title: string, defaults: Record<string, unknown>, changed: (key: string) => boolean, labels: Record<string, string>, all = defaults) => <div class="npe-finite-settings__heading"><h2>{title}</h2><DropdownMenu icon="more-vertical" label={sprintf(__("QueryPanel.Options"), title)} toggleProps={{ size: "small" }} groups={[
    { items: Object.keys(defaults).map(key => ({ id: key, label: labels[key]!, checked: changed(key) ? undefined : true, shortcut: changed(key) ? __("Common.Reset") : undefined, disabled: !changed(key) || disabled([key]), accessibleWhenDisabled: true, onSelect: () => { update({ [key]: defaults[key] }); } })) },
    { items: [{ id: "all", label: __("GallerySettings.ResetAll"), disabled: !Object.keys(all).some(changed) || disabled(Object.keys(all)), onSelect: () => { update(all); } }] },
  ]} /></div>;
  const settings = { textLinkHref: node.attrs.href, textLinkTarget: null, showDownloadButton: true };
  const changed = (key: string) => key === "textLinkHref" ? node.attrs.textLinkHref !== node.attrs.href : key === "textLinkTarget" ? !!node.attrs.textLinkTarget : node.attrs.showDownloadButton === false;
  return <>
    {String(node.attrs.href).endsWith(".pdf") && <section class="npe-finite-settings" aria-label={__("FileBlock.PdfSettings")}>
      {heading(__("FileBlock.PdfSettings"), { displayPreview: true, ...(embed ? { previewHeight: 600 } : {}) }, key => key === "displayPreview" ? !embed : height !== 600, { displayPreview: __("FileBlock.ShowEmbed"), previewHeight: __("FileBlock.Height") }, { displayPreview: true, previewHeight: 600 })}
      <ToggleControl id={`${prefix}-preview`} label={__("FileBlock.ShowEmbed")} value={embed} help={embed ? __("FileBlock.EmbedHelp") : undefined} disabled={disabled(["displayPreview"])} onChange={value => update({ displayPreview: value })} />
      {embed && <div><label for={`${prefix}-height`}>{__("FileBlock.Height")}</label>
        <input id={`${prefix}-height`} aria-label={__("FileBlock.Height")} type="range" min={200} max={maximum} step={1} value={height} disabled={disabled(["previewHeight"])} onInput={event => changeHeight(event.currentTarget.value)} />
        <input id={`${prefix}-height-number`} aria-label={__("FileBlock.Height")} type="number" min={200} max={maximum} step={1} value={height} disabled={disabled(["previewHeight"])} onInput={event => changeHeight(event.currentTarget.value)} />
      </div>}
    </section>}
    <section class="npe-finite-settings" aria-label={__("Finite.Settings")}>
      {heading(__("Finite.Settings"), settings, changed, { textLinkHref: __("FileBlock.LinkTo"), textLinkTarget: __("FileBlock.NewTab"), showDownloadButton: __("FileBlock.ShowDownload") })}
      <SelectControl id={`${prefix}-link`} label={__("FileBlock.LinkTo")} value={node.attrs.textLinkHref ?? node.attrs.href} segmented={false} disabled={disabled(["textLinkHref"])} options={[
        { value: node.attrs.href, label: (attachment ? __("FileBlock.MediaFile") : __("Common.URL")) }, ...(attachment ? [{ value: attachment, label: __("FileBlock.AttachmentPage") }] : []),
      ]} onChange={value => update({ textLinkHref: value })} />
      <ToggleControl id={`${prefix}-target`} label={__("FileBlock.NewTab")} value={node.attrs.textLinkTarget === "_blank"} disabled={disabled(["textLinkTarget"])} onChange={value => update({ textLinkTarget: value ? "_blank" : null })} />
      <ToggleControl id={`${prefix}-download`} label={__("FileBlock.ShowDownload")} value={node.attrs.showDownloadButton !== false} disabled={disabled(["showDownloadButton"])} onChange={value => update({ showDownloadButton: value })} />
    </section>
  </>;
}
