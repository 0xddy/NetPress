/** 按真实 WordPress 图库设置提供列数、分辨率、裁剪、随机与比例。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { SelectControl, ToggleControl } from "../app/sidebar/controls/controls";
import type { MediaInfo } from "../media/service";
import type { EditorStore } from "../ui/store";
import { GalleryNavigationControl } from "./GalleryNavigationControl";
import { attachedGallery, attachedGalleryMedia, gallerySourceCommand, galleryImages, gallerySettingsCommand } from "./gallery-settings";
import { findById } from "../serialize/ids";
import { Button } from "../app/components/Button";
import "./GallerySettingsPanel.css";

export function GallerySettingsPanel({
  store,
  node,
  prefix,
  onChange,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  const [pending, setPending] = useState(false);
  const ticket = useRef(0);
  const alive = useRef(true);
  useLayoutEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      ticket.current++;
    };
  }, []);
  const id = String(node.attrs.id);
  const dynamic = attachedGallery(node);
  const count = dynamic ? 100 : galleryImages(node).length;
  const { view } = store.canvas;
  const can = (patch: Readonly<Record<string, unknown>>) =>
    !pending && view.editable && gallerySettingsCommand(id, patch)(view.state);
  const apply = async (patch: Readonly<Record<string, unknown>>) => {
    if (!can(patch)) return;
    const version = ++ticket.current;
    const snapshot = node;
    const media = new Map<number, MediaInfo | null>();
    if (typeof patch.sizeSlug === "string") {
      setPending(true);
      const ids = [
        ...new Set(
          galleryImages(snapshot)
            .map(({ node }) => node.attrs.media)
            .filter((value): value is number => typeof value === "number"),
        ),
      ];
      await Promise.all(
        ids.map(async (value) => {
          try {
            media.set(value, await store.media.get(value));
          } catch {
            media.set(value, null);
          }
        }),
      );
    }
    if (!alive.current || version !== ticket.current) return;
    setPending(false);
    if (
      view.editable &&
      gallerySettingsCommand(id, patch, media, snapshot)(view.state, view.dispatch)
    )
      view.dispatch(closeHistory(view.state.tr));
  };
  const convert = async () => {
    if (!view.editable || !gallerySourceCommand(id, null, [], node)(view.state, undefined, view)) return;
    const location = findById(view.state.doc, id);
    const owner = location ? Number((view.nodeDOM(location.pos) as HTMLElement | null)?.dataset.npPostId) : 0;
    const apiBase = store.context?.apiBase ?? store.canvas.plugins?.host.apiBase;
    if (!owner || !apiBase) { setError(__("Gallery.AttachedImagesFailed")); return; }
    const version = ++ticket.current;
    setPending(true);
    try {
      const media = await attachedGalleryMedia(apiBase, owner, node);
      if (!alive.current || version !== ticket.current || !view.editable || view.isDestroyed) return;
      const current = findById(view.state.doc, id);
      if (!current || Number((view.nodeDOM(current.pos) as HTMLElement | null)?.dataset.npPostId) !== owner) return;
      gallerySourceCommand(id, null, media, node, store.palette.imageLightboxEnabled === true)(view.state, view.dispatch, view);
      view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
    } catch {
      if (alive.current && version === ticket.current) setError(__("Gallery.AttachedImagesFailed"));
    } finally { if (alive.current && version === ticket.current) setPending(false); }
  };
  const [error, setError] = useState("");
  useLayoutEffect(() => { ticket.current++; setPending(false); setError(""); }, [id, node.attrs.dynamicContent]);
  if (count === 0) return null;
  const attrs = node.attrs;
  const defaults = {
    ...(dynamic ? { dynamicContent: { source: "core/attached-media" } } : {}),
    columns: null,
    sizeSlug: "large",
    imageCrop: true,
    randomOrder: false,
    aspectRatio: "auto",
    navigationButtonType: "icon",
    linkTarget: null,
  };
  const resetAll: Record<string, unknown> = { ...defaults };
  if ((attrs.sizeSlug || "large") === "large") delete resetAll.sizeSlug;
  const hasLightbox = galleryImages(node).some(({ node }) => {
    const override = node.attrs.lightbox as { enabled?: boolean } | null;
    return override ? override.enabled === true : store.palette.imageLightboxEnabled === true;
  });
  const fields = [
    ...(dynamic ? [{ key: "dynamicContent", label: __("QueryPanel.Order"), modified: !!attrs.dynamicContent?.args }] : []),
    ...(count > 1
      ? [
          {
            key: "columns",
            label: __("GallerySettings.Columns"),
            modified: !!attrs.columns && attrs.columns !== count,
          },
        ]
      : []),
    {
      key: "sizeSlug",
      label: __("GallerySettings.Resolution"),
      modified: (attrs.sizeSlug || "large") !== "large",
    },
    {
      key: "imageCrop",
      label: __("GallerySettings.CropImages"),
      modified: attrs.imageCrop === false,
    },
    {
      key: "randomOrder",
      label: __("GallerySettings.RandomOrder"),
      modified: attrs.randomOrder === true,
    },
    {
      key: "aspectRatio",
      label: __("GallerySettings.AspectRatio"),
      modified: !!attrs.aspectRatio && attrs.aspectRatio !== "auto",
    },
    ...(attrs.linkTo && attrs.linkTo !== "none"
      ? [
          {
            key: "linkTarget",
            label: __("GallerySettings.OpenInNewTab"),
            modified: attrs.linkTarget === "_blank",
          },
        ]
      : []),
    ...(hasLightbox
      ? [
          {
            key: "navigationButtonType",
            label: __("GalleryLink.NavigationType"),
            modified: (attrs.navigationButtonType || "icon") !== "icon",
          },
        ]
      : []),
  ];
  const max = Math.min(8, count);
  const columns =
    typeof attrs.columns === "number"
      ? Math.max(1, Math.min(max, attrs.columns))
      : Math.min(3, count);
  const changeColumns = (raw: string) => {
    const value = Number(raw);
    if (raw && Number.isInteger(value) && value >= 1 && value <= max)
      void apply({ columns: value });
  };
  return (
    <section
      class="npe-gallery-settings"
      aria-label={__("GallerySettings.Settings")}
      aria-busy={pending}
    >
      <div class="npe-gallery-settings__heading">
        <h2>{__("GallerySettings.Settings")}</h2>
        <DropdownMenu
          label={__("GallerySettings.Options")}
          icon="more-vertical"
          toggleProps={{ size: "small" }}
          groups={[
            {
              label: __("GallerySettings.Settings"),
              items: fields.map((field) => ({
                id: field.key,
                label: field.label,
                checked: field.modified ? undefined : true,
                shortcut: field.modified ? __("Common.Reset") : undefined,
                disabled:
                  !field.modified ||
                  !can({ [field.key]: defaults[field.key as keyof typeof defaults] }),
                onSelect: () =>
                  void apply({ [field.key]: defaults[field.key as keyof typeof defaults] }),
              })),
            },
            {
              items: [
                {
                  id: "reset-all",
                  label: __("GallerySettings.ResetAll"),
                  disabled: !fields.some((field) => field.modified) || !can(resetAll),
                  onSelect: () => void apply(resetAll),
                },
              ],
            },
          ]}
        />
      </div>
      <div class="npe-gallery-settings__fields">
        {dynamic && <>
          <fieldset disabled={!can({ dynamicContent: node.attrs.dynamicContent })}>
            <SelectControl label={__("QueryPanel.Order")} value={`${node.attrs.dynamicContent?.args?.orderBy || "date"}/${node.attrs.dynamicContent?.args?.order || "desc"}`}
              options={[{ value: "date/desc", label: __("QueryPanel.NewestToOldest") }, { value: "date/asc", label: __("QueryPanel.OldestToNewest") }, { value: "title/asc", label: __("QueryPanel.AZ") }, { value: "title/desc", label: __("QueryPanel.ZA") }]}
              onChange={value => {
                const [orderBy, order] = value.split("/");
                const args = { ...node.attrs.dynamicContent?.args }; delete args.orderBy; delete args.order;
                if (value !== "date/desc") Object.assign(args, { orderBy, order });
                const source = { ...node.attrs.dynamicContent }; delete source.args;
                void apply({ dynamicContent: { ...source, ...(Object.keys(args).length ? { args } : {}) } });
              }} />
          </fieldset>
          <Button variant="secondary" disabled={pending || !view.editable || !gallerySourceCommand(id, null, [], node)(view.state, undefined, view)} onClick={() => void convert()}>{__("Gallery.ConvertToStatic")}</Button>
          {error && <p role="alert">{error}</p>}
        </>}
        {count > 1 && (
          <div>
            <label class="npe-sb-label" for={`${prefix}-columns`}>
              {__("GallerySettings.Columns")}
            </label>
            <div class="npe-gallery-settings__columns">
              <input
                type="range"
                aria-label={__("GallerySettings.Columns")}
                min={1}
                max={max}
                value={columns}
                disabled={!can({ columns })}
                onInput={(event) => changeColumns(event.currentTarget.value)}
              />
              <input
                id={`${prefix}-columns`}
                class="npe-sb-input"
                type="number"
                min={1}
                max={max}
                value={columns}
                disabled={!can({ columns })}
                onInput={(event) => changeColumns(event.currentTarget.value)}
              />
            </div>
          </div>
        )}
        <fieldset class="npe-gallery-settings__select" disabled={!can({ sizeSlug: "large" })}>
          <SelectControl
            label={__("GallerySettings.Resolution")}
            help={__("GallerySettings.ResolutionHelp")}
            value={attrs.sizeSlug || "large"}
            options={[
              { value: "thumbnail", label: __("GallerySettings.Thumbnail") },
              { value: "medium", label: __("GallerySettings.Medium") },
              { value: "large", label: __("GallerySettings.Large") },
              { value: "full", label: __("GallerySettings.Full") },
            ]}
            onChange={(value) => void apply({ sizeSlug: value })}
          />
        </fieldset>
        <ToggleControl
          label={__("GallerySettings.CropImages")}
          checked={attrs.imageCrop !== false}
          disabled={!can({ imageCrop: true })}
          onChange={(value) => void apply({ imageCrop: value })}
        />
        <ToggleControl
          label={__("GallerySettings.RandomOrder")}
          checked={attrs.randomOrder === true}
          disabled={!can({ randomOrder: false })}
          onChange={(value) => void apply({ randomOrder: value })}
        />
        <fieldset class="npe-gallery-settings__select" disabled={!can({ aspectRatio: "auto" })}>
          <SelectControl
            label={__("GallerySettings.AspectRatio")}
            help={__("GallerySettings.AspectRatioHelp")}
            value={attrs.aspectRatio || "auto"}
            options={[
              { value: "auto", label: __("GallerySettings.Original") },
              ...["1", "4/3", "3/4", "3/2", "2/3", "16/9", "9/16"].map((value) => ({
                value,
                label: value === "1" ? "1:1" : value.replace("/", ":"),
              })),
            ]}
            onChange={(value) => void apply({ aspectRatio: value })}
          />
        </fieldset>
        <GalleryNavigationControl store={store} node={node} prefix={prefix} onChange={onChange} />
        {attrs.linkTo && attrs.linkTo !== "none" && (
          <ToggleControl
            label={__("GallerySettings.OpenInNewTab")}
            checked={attrs.linkTarget === "_blank"}
            disabled={!can({ linkTarget: null })}
            onChange={(value) => void apply({ linkTarget: value ? "_blank" : null })}
          />
        )}
      </div>
    </section>
  );
}
