/** 原生播放列表设置和波形；曲目文字仅修改当前块的快照。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";
import { findById } from "../serialize/ids";
import { sortPlaylist } from "../media/playlist";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { FieldFrame, SelectControl, TextControl, ToggleControl, helpId } from "./controls";
import { ColorRow } from "./colors/ColorRow";
import { GradientRow } from "./colors/GradientRow";
import { SupportsPanels } from "./supports";
import "./RssPanel.css";

export function PlaylistPanel({
  store,
  node,
  definition,
  prefix,
  sidebar,
  announce,
  beforeAdvanced,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly sidebar: boolean;
  readonly announce: (text: string) => void;
  readonly beforeAdvanced?: ComponentChildren;
}) {
  const [tab, setTab] = useState<"settings" | "styles">("settings");
  const parent = definition.name === "core/playlist";
  const attrs = node.attrs;
  const view = store.canvas.view;
  const can = (patch: Readonly<Record<string, unknown>>) =>
    !view.isDestroyed &&
    view.editable &&
    blockTarget(view.state)?.node === node &&
    Object.keys(patch).every((key) => key in attrs && !bindingsOf(node)[key]);
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (!can(patch)) return;
    setBlockAttrs(patch)(view.state, (tr) => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const toggles = [
    "showTracklist",
    "showArtists",
    "showNumbers",
    "showTrackLength",
    "showImages",
    "showPlayButtonArtwork",
  ];
  const settings = Object.fromEntries(toggles.map((key) => [key, key !== "showPlayButtonArtwork"]));
  const waveform = {
    waveformStyle: "bars",
    waveformColor: null,
    waveformGradient: null,
    waveformBackgroundColor: null,
    waveformBackgroundGradient: null,
  };
  const labels: Record<string, () => string> = {
    showTracklist: () => __("Playlist.showTracklist"),
    showNumbers: () => __("Playlist.showNumbers"),
    showTrackLength: () => __("Playlist.showTrackLength"),
    showArtists: () => __("Playlist.showArtists"),
    showImages: () => __("Playlist.showImages"),
    showPlayButtonArtwork: () => __("Playlist.showPlayButtonArtwork"),
    order: () => __("Playlist.order"),
    waveformStyle: () => __("Playlist.waveformStyle"),
    waveformColor: () => __("Playlist.waveformColor"),
    waveformGradient: () => __("Playlist.waveformGradient"),
    waveformBackgroundColor: () => __("Playlist.waveformBackgroundColor"),
    waveformBackgroundGradient: () => __("Playlist.waveformBackgroundGradient"),
  };
  const reset = tab === "settings" ? { ...settings, order: "asc" } : waveform;
  const imageAltId = `${prefix}-imageAlt`;
  const image = async () => {
    if (!can({ image: "", imageAlt: "" })) return;
    const id = node.attrs.id;
    try {
      const chosen = await store.media.pick({ mime: "image/", multiple: false });
      const live = !view.isDestroyed && view.editable ? findById(view.state.doc, id) : null;
      const info = chosen?.find((item) => item.mimeType.startsWith("image/"));
      if (live && info && !bindingsOf(live.node).image && !bindingsOf(live.node).imageAlt)
        view.dispatch(
          closeHistory(
            view.state.tr.setNodeMarkup(live.pos, undefined, {
              ...live.node.attrs,
              image: info.url,
              imageAlt: info.alt,
            }),
          ),
        );
    } catch (error) {
      if (!view.isDestroyed)
        announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
    }
  };
  return (
    <>
      {parent && (
        <div class="npe-rss-tabs" role="tablist" aria-label={definition.title}>
          {(["settings", "styles"] as const).map((value) => (
            <button
              type="button"
              role="tab"
              aria-selected={tab === value}
              onClick={() => setTab(value)}
            >
              <WpIcon name={value === "settings" ? "settings" : "styles"} />
              <span class="np-sr">
                {(value === "settings" ? __("Cover.Settings") : __("Cover.Styles"))}
              </span>
            </button>
          ))}
        </div>
      )}
      <div role="tabpanel">
        <section class="npe-rss-settings">
          <div class="npe-rss-settings__heading">
            <h2>{(tab === "settings" ? __("Cover.Settings") : __("Playlist.Waveform"))}</h2>
            {parent && (
              <DropdownMenu
                icon="more-vertical"
                label={__("GallerySettings.Options")}
                groups={[
                  {
                    items: Object.entries(reset).map(([key, value]) => ({
                      id: key,
                      label: labels[key]!(),
                      shortcut: __("Common.Reset"),
                      disabled: !can({ [key]: value }),
                      onSelect: () => change({ [key]: value }),
                    })),
                  },
                  {
                    items: [
                      {
                        id: "reset-all",
                        label: __("GallerySettings.ResetAll"),
                        disabled: !can(reset),
                        onSelect: () => change(reset),
                      },
                    ],
                  },
                ]}
              />
            )}
          </div>
          <div class="npe-rss-settings__fields">
            {parent && tab === "settings" && (
              <>
                {toggles
                  .filter(
                    (key) =>
                      attrs.showTracklist !== false ||
                      !["showNumbers", "showTrackLength", "showArtists"].includes(key),
                  )
                  .map((key) => (
                    <ToggleControl
                      id={`${prefix}-${key}`}
                      label={labels[key]!()}
                      value={attrs[key] === true}
                      disabled={!can({ [key]: true })}
                      onChange={(value) => change({ [key]: value })}
                    />
                  ))}
                <SelectControl
                  id={`${prefix}-order`}
                  label={__("Playlist.order")}
                  segmented={false}
                  value={attrs.order}
                  disabled={!can({ order: "asc" })}
                  options={[
                    { value: "asc", label: __("Playlist.Ascending") },
                    { value: "desc", label: __("Playlist.Descending") },
                  ]}
                  onChange={(value) => {
                    if (can({ order: value }))
                      sortPlaylist(node.attrs.id, value === "desc" ? "desc" : "asc")(
                        view.state,
                        view.dispatch,
                      );
                  }}
                />
              </>
            )}
            {parent && tab === "styles" && (
              <>
                <SelectControl
                  id={`${prefix}-waveformStyle`}
                  label={__("Playlist.waveformStyle")}
                  value={attrs.waveformStyle ?? "bars"}
                  disabled={!can({ waveformStyle: "bars" })}
                  options={([["bars", () => __("Playlist.Shape.bars")], ["mirror", () => __("Playlist.Shape.mirror")], ["line", () => __("Playlist.Shape.line")], ["blocks", () => __("Playlist.Shape.blocks")], ["dots", () => __("Playlist.Shape.dots")], ["seekbar", () => __("Playlist.Shape.seekbar")]] as const).map(([value, label]) => ({
                    value,
                    label: label!(),
                  }))}
                  onChange={(value) => change({ waveformStyle: value })}
                />
                {["waveform", "waveformBackground"].map((base) => (
                  <div>
                    <h3>{labels[`${base}Color`]!()}</h3>
                    <ColorRow
                      id={`${prefix}-${base}Color`}
                      preset={null}
                      custom={attrs[`${base}Color`] ?? null}
                      palette={store.palette.colors}
                      disabled={!can({ [`${base}Color`]: null, [`${base}Gradient`]: null })}
                      onChange={(preset, custom) =>
                        change({
                          [`${base}Color`]: preset
                            ? (store.palette.colors.find((color) => color.slug === preset)?.value ??
                              null)
                            : custom,
                          [`${base}Gradient`]: null,
                        })
                      }
                    />
                    <GradientRow
                      id={`${prefix}-${base}Gradient`}
                      preset={null}
                      custom={attrs[`${base}Gradient`] ?? null}
                      palette={store.palette.gradients ?? []}
                      disabled={!can({ [`${base}Color`]: null, [`${base}Gradient`]: null })}
                      onChange={(preset, custom) =>
                        change({
                          [`${base}Gradient`]: preset
                            ? ((store.palette.gradients ?? []).find(
                                (gradient) => gradient.slug === preset,
                              )?.value ?? null)
                            : custom,
                          [`${base}Color`]: null,
                        })
                      }
                    />
                  </div>
                ))}
              </>
            )}
            {!parent && (
              <>
                {["artist", "album", "title"].map((key) => (
                  <TextControl
                    id={`${prefix}-${key}`}
                    label={(key === "title" ? __("Playlist.TrackName") : (key === "artist" ? __("Playlist.Artist") : __("Playlist.Album")))}
                    value={attrs[key] ?? ""}
                    disabled={!can({ [key]: "" })}
                    onChange={(value) => {
                      if (value.length <= 4096) change({ [key]: value });
                    }}
                  />
                ))}
                {(attrs.image || store.media.canPick) && (
                  <FieldFrame
                    id={`${prefix}-image`}
                    label={attrs.image ? __("Playlist.TrackImage") : undefined}
                    htmlFor={false}
                  >
                    {attrs.image && (
                      <img
                        class="npe-playlist-panel__image"
                        src={attrs.image}
                        alt={attrs.imageAlt ?? ""}
                      />
                    )}
                    <div>
                      {store.media.canPick && (
                        <button
                          type="button"
                          class="np-btn"
                          disabled={!can({ image: "", imageAlt: "" })}
                          onClick={() => void image()}
                        >
                          {attrs.image ? __("ImageReplace.Replace") : __("Playlist.TrackImage")}
                        </button>
                      )}
                      {attrs.image && (
                        <button
                          type="button"
                          class="np-btn"
                          disabled={!can({ image: "", imageAlt: "" })}
                          onClick={() => change({ image: "", imageAlt: "" })}
                        >
                          {__("MediaControl.Remove")}
                        </button>
                      )}
                    </div>
                  </FieldFrame>
                )}
                {attrs.image && (
                  <FieldFrame id={imageAltId} label={__("Playlist.ImageAlt")}>
                    <textarea
                      id={imageAltId}
                      class="np-textarea npe-ta"
                      aria-describedby={helpId(imageAltId)}
                      value={attrs.imageAlt ?? ""}
                      disabled={!can({ imageAlt: "" })}
                      maxLength={4096}
                      onInput={(event) => {
                        const value = event.currentTarget.value;
                        if (value.length <= 4096) change({ imageAlt: value });
                      }}
                    />
                    <span class="np-help" id={helpId(imageAltId)}>
                      <a
                        href="https://www.w3.org/WAI/tutorials/images/decision-tree/"
                        target="_blank"
                        rel="noopener noreferrer"
                      >
                        {__("BlockFormats.DescribeImagePurpose")}
                      </a>
                    </span>
                  </FieldFrame>
                )}
              </>
            )}
          </div>
        </section>
        <SupportsPanels
          store={store}
          node={node}
          definition={definition}
          palette={store.palette}
          prefix={prefix}
          sidebar={sidebar}
          section={tab === "settings" ? "advanced" : "styles"}
          announce={announce}
          beforeAdvanced={beforeAdvanced}
          onChange={(key, value) => change({ [key]: value })}
          onChangeMany={change}
        />
      </div>
    </>
  );
}
