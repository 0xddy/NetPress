/** 动态文章叶的原生设置；文字槽位由画布编辑，外观仍交给共享能力面板。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useContext, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { recreatePostAuthor } from "../canvas/author-recreate";
import { Button } from "../app/components/Button";
import { AppContext, usePost, type AppServices } from "../app/services";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { queryContext } from "../canvas/query";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { ImageDuotoneControl } from "../toolbar/ImageDuotoneControl";
import { AuthorCombobox } from "./AvatarPanel";
import { RangeNumberControl, SelectControl, TextControl, ToggleControl } from "./controls";
import { QuerySection } from "./query/QueryPanel";

export const POST_LEAVES = ["core/post-title", "core/post-excerpt", "core/post-author", "core/post-author-name"];

function CurrentPostAuthor({ app, prefix }: { readonly app: AppServices; readonly prefix: string }) {
  usePost(app.post);
  const { authorId, id } = app.post.current();
  if (id === null) return null;
  const name = app.data.authors.find(author => author.id === authorId)?.name;
  return <AuthorCombobox context={app.context} prefix={prefix} label={__("Rows.Author")} value={authorId ?? undefined}
    initialLabel={name} onChange={author => { if (author !== undefined && app.post.current().id === id) app.post.edit({ authorId: author }); }} />;
}
export function postTitleLevels(node: Node): number[] {
  const configured: unknown = node.attrs.levelOptions;
  return Array.isArray(configured)
    ? [...new Set(configured.filter((value): value is number => Number.isInteger(value) && value >= 0 && value <= 6))]
    : [1, 2, 3, 4, 5, 6, 0];
}

export function PostAuthorRecreate({ store, node, definition }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
}) {
  const { codec, view } = store.canvas;
  if (!codec.definitions.has("core/group")) return null;
  const recreate = recreatePostAuthor(codec);
  return (
    <div class="npe-insp__post-author-recreate">
      <p class="npe-sb-help">{definition.description || __("PostLeafSettings.AuthorDeprecatedDescription")}</p>
      <Button variant="primary" disabled={!view.editable || view.isDestroyed || !recreate(view.state, undefined, view)}
        onClick={() => {
          if (!view.editable || view.isDestroyed || blockTarget(view.state)?.node !== node) return;
          recreate(view.state, tr => view.dispatch(closeHistory(tr)), view);
        }}>{__("PostLeafSettings.Recreate")}</Button>
    </div>
  );
}

export function PostLeafSettingsPanel({ store, node, definition, prefix, announce }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
  readonly prefix: string; readonly announce: (text: string) => void;
}) {
  const title = definition.name === "core/post-title";
  const author = definition.name === "core/post-author";
  const authorName = definition.name === "core/post-author-name";
  const excerpt = definition.name === "core/post-excerpt";
  const app = useContext(AppContext);
  const [hidden, setHidden] = useState<readonly string[]>([]);
  const resetInPlace = title || authorName || excerpt;
  const shown = (key: string) => resetInPlace || !hidden.includes(key);
  const view = store.canvas.view;
  const can = (key: string) => !view.isDestroyed && view.editable
    && findById(view.state.doc, String(node.attrs.id))?.node === node
    && blockTarget(view.state)?.node === node && key in node.attrs && !bindingsOf(node)[key];
  const change = (patch: Record<string, unknown>) => {
    if (!Object.keys(patch).every(can)) return;
    setBlockAttrs(patch)(view.state, tr => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const toggle = (key: string, label: string, fallback = false) => shown(key) && <ToggleControl id={`${prefix}-${key}`} label={label}
    value={node.attrs[key] ?? fallback} disabled={!can(key)} onChange={value => change({ [key]: value })} />;
  const target = blockTarget(view.state);
  const defaults: Record<string, unknown> = excerpt ? { showMoreOnNewLine: true, excerptLength: 55 }
    : title ? { isLink: false, linkTarget: "_self", rel: "" }
    : !author ? { isLink: false, linkTarget: "_self" }
    : { showAvatar: true, avatarSize: 48, showBio: false, isLink: false, linkTarget: "_self" };
  const labels: Record<string, string> = { excerptLength: __("PostLeafSettings.MaxWords"), showMoreOnNewLine: __("PostLeafSettings.NewLine"),
    showAvatar: __("PostLeafSettings.ShowAvatar"), avatarSize: __("Avatar.Size"), showBio: __("PostLeafSettings.ShowBio"),
    isLink: title ? __("PostLeafSettings.LinkTitle") : __("PostLeafSettings.LinkAuthor"),
    linkTarget: title ? __("WpLinkPopover.OpenInNewTab") : __("Avatar.OpenNewTab"), rel: __("PostLeafSettings.Rel") };
  const keys = Object.keys(defaults).filter(key => (key !== "linkTarget" && key !== "rel" || node.attrs.isLink)
    && (key !== "avatarSize" || node.attrs.showAvatar));
  const modified = (key: string) => (node.attrs[key] ?? defaults[key]) !== defaults[key];
  // 摘要只重置可写的修改项，保留尚未切换到字数规则的旧摘要。
  const resetExcerpt = excerpt ? Object.fromEntries(keys.filter(key => modified(key) && can(key)).map(key => [key, defaults[key]])) : {};
  return <QuerySection title={__("Cover.Settings")} menu={[
    { label: excerpt ? __("Cover.Settings") : undefined, items: keys.map(key => resetInPlace ? {
      id: key, label: labels[key]!, checked: modified(key) ? undefined : true,
      disabled: !can(key) || !modified(key), accessibleWhenDisabled: true,
      ariaLabel: modified(key) ? sprintf(__("DimensionsPanel.Reset"), labels[key]!) : undefined,
      onSelect: () => change({ [key]: defaults[key] }),
    } : { id: key, label: labels[key]!, checked: shown(key), disabled: !can(key),
      onSelect: () => { if (shown(key)) change({ [key]: defaults[key] }); setHidden(shown(key) ? [...hidden, key] : hidden.filter(item => item !== key)); } }) },
    { items: [{ id: "reset-all", label: __("GallerySettings.ResetAll"),
      disabled: excerpt ? Object.keys(resetExcerpt).length === 0 : !Object.keys(defaults).every(can) ||
        (title || authorName) && !Object.keys(defaults).some(modified), accessibleWhenDisabled: excerpt || authorName,
      onSelect: () => { if (excerpt) change(resetExcerpt); else { change(defaults); setHidden([]); } } }] },
  ]}>
    {excerpt ? <>
      {toggle("showMoreOnNewLine", __("PostLeafSettings.NewLine"), true)}
      {node.attrs.excerptLength === null && <p class="npe-sb-help">{sprintf(__("PostLeafSettings.LegacyExcerpt"), node.attrs.length)}</p>}
      <RangeNumberControl id={`${prefix}-excerptLength`} label={__("PostLeafSettings.MaxWords")}
        value={node.attrs.excerptLength ?? 55} min={10} max={100} disabled={!can("excerptLength")}
        onChange={value => change({ excerptLength: Math.min(100, Math.max(10, Number(value) || 10)) })} />
    </> : <>
      {author && <>
        {app && target && view.editable && app.data.can.editOthers && app.data.type.supports.includes("author") &&
          !app.workspace && !app.overlayRoot && !app.data.region && !queryContext(view.state, target.pos) && <CurrentPostAuthor app={app} prefix={prefix} />}
        {toggle("showAvatar", __("PostLeafSettings.ShowAvatar"), true)}
        {node.attrs.showAvatar && shown("avatarSize") && <SelectControl id={`${prefix}-avatarSize`} label={__("Avatar.Size")}
          value={String(node.attrs.avatarSize ?? 48)} segmented={false} disabled={!can("avatarSize")}
          options={[...new Set([24, 48, 96, Number(node.attrs.avatarSize ?? 48)])].sort((a, b) => a - b).map(size => ({ value: String(size), label: `${size} × ${size}` }))}
          onChange={value => change({ avatarSize: Number(value) })} />}
        {toggle("showBio", __("PostLeafSettings.ShowBio"))}
      </>}
      {toggle("isLink", title ? __("PostLeafSettings.LinkTitle") : __("PostLeafSettings.LinkAuthor"))}
      {node.attrs.isLink && <>
        {shown("linkTarget") && <ToggleControl id={`${prefix}-linkTarget`} label={labels.linkTarget!} value={node.attrs.linkTarget === "_blank"}
          disabled={!can("linkTarget")} onChange={value => change({ linkTarget: value ? "_blank" : "_self" })} />}
        {title && shown("rel") && <TextControl id={`${prefix}-rel`} label={__("PostLeafSettings.Rel")} value={node.attrs.rel ?? ""}
          disabled={!can("rel")} onChange={value => change({ rel: value })} />}
      </>}
      {author && node.attrs.showAvatar && target && <ImageDuotoneControl props={{ store, target, definition, announce,
        openLink: () => {}, can: command => view.editable && command(view.state),
        run: command => { if (view.editable) command(view.state, view.dispatch); } }} />}
    </>}
  </QuerySection>;
}
