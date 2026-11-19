/** 分辨率只列出当前媒体真实存在的来源尺寸。 */
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { setImageResolution } from "../canvas/image-dimensions";
import { blockTarget } from "../canvas/blocks";
import { bindingsOf } from "../bindings/service";
import type { MediaInfo } from "../media/service";
import type { EditorStore } from "../ui/store";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { useViewportMatch } from "../app/components/useViewportMatch";
import { SelectControl } from "../app/sidebar/controls/controls";

export function ImageResolutionPanel({
  store,
  node,
  prefix,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
}) {
  const mobile = useViewportMatch("(max-width: 781px)");
  const [media, setMedia] = useState<MediaInfo | null>(null);
  const identity = JSON.stringify([node.attrs.id, node.attrs.media, bindingsOf(node)]);
  const latest = useRef(identity);
  latest.current = identity;
  useLayoutEffect(() => {
    let alive = true;
    setMedia(null);
    if (typeof node.attrs.media === "number")
      void store.media
        .get(node.attrs.media)
        .then((item) => {
          if (alive && latest.current === identity) setMedia(item);
        })
        .catch(() => {});
    return () => {
      alive = false;
    };
  }, [identity, store]);
  const { view } = store.canvas;
  const current = () =>
    !view.isDestroyed &&
    latest.current === identity &&
    blockTarget(view.state)?.node.attrs.id === node.attrs.id;
  const can = (size: string, resetSettings = false) =>
    !!media &&
    current() &&
    setImageResolution(node, media, size, store.canvas, resetSettings)(view.state, undefined, view);
  const apply = (size: string, resetSettings = false) => {
    if (can(size, resetSettings)) {
      setImageResolution(
        node,
        media!,
        size,
        store.canvas,
        resetSettings,
      )(view.state, view.dispatch, view);
      view.dispatch(closeHistory(view.state.tr));
    }
  };
  const options = [
    { value: "thumbnail", label: __("GallerySettings.Thumbnail") },
    { value: "medium", label: __("GallerySettings.Medium") },
    { value: "large", label: __("GallerySettings.Large") },
    { value: "full", label: __("GallerySettings.Full") },
  ].filter(({ value }) => (value === "full" ? !!media?.url : !!media?.variants?.[value]?.url));
  if (!options.length) return null;
  const modified = (node.attrs.size || "full") !== "full";
  return (
    <section
      id={`${prefix}-image-resolution`}
      class="npe-image-resolution npe-image-media"
      aria-label={__("Navigation.Settings")}
    >
      <div class="npe-image-media__heading">
        <h2>{__("Navigation.Settings")}</h2>
        <DropdownMenu
          icon="more-vertical"
          label={__("ImageDimensions.SettingsOptions")}
          toggleProps={{ size: "small" }}
          placement={mobile ? "bottom-end" : "left-start"}
          popoverProps={{ offset: mobile ? 13 : 259, class: "npe-image-media-menu", width: 240 }}
          groups={[
            {
              label: __("Navigation.Settings"),
              items: [
                {
                  id: "resolution",
                  label: __("GallerySettings.Resolution"),
                  ariaLabel: modified
                    ? `${__("Common.Reset")} ${__("GallerySettings.Resolution")}`
                    : __("GallerySettings.Resolution"),
                  checked: modified ? undefined : true,
                  shortcut: modified ? __("Common.Reset") : undefined,
                  accessibleWhenDisabled: true,
                  disabled: !modified || !can("full"),
                  onSelect: () => apply("full"),
                },
              ],
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("BindingsPanel.ResetAll"),
                  accessibleWhenDisabled: true,
                  disabled: (!modified && node.attrs.lightbox == null) || !can("full", true),
                  onSelect: () => apply("full", true),
                },
              ],
            },
          ]}
        />
      </div>
      <fieldset
        class="npe-image-resolution__select"
        disabled={!options.some(({ value }) => can(value))}
      >
        <SelectControl
          label={__("GallerySettings.Resolution")}
          help={__("ImageDimensions.ResolutionHelp")}
          value={node.attrs.size || "full"}
          options={options}
          onChange={apply}
        />
      </fieldset>
    </section>
  );
}
