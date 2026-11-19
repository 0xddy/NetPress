/** 日期面板沿用 WordPress 的默认格式、预设、自定义与日期变体。 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useEffect, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { blockOf } from "../serialize/json";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";
import { DropMenu } from "../ui/menu";
import { SelectControl, TextControl, ToggleControl } from "./controls";
import { Box } from "./supports";
import {
  postDateBindings,
  postDateVariation,
  transformPostDate,
  postDateExample,
  postDateFormats,
  postDatePresetLabel,
  postDateWpFormat,
  type PostDateSite,
} from "./post-date";
import "./PostDateSettingsPanel.css";

export function PostDateSettingsPanel({
  store,
  node,
  definition,
  prefix,
  sidebar,
  site,
  onChange,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly sidebar: boolean;
  readonly site?: PostDateSite | undefined;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  const format = String(node.attrs.wpDateFormat || "");
  const legacy = String(node.attrs.format || "");
  const defaultFormat = !format && !legacy;
  const formats = postDateFormats(store.context?.locale);
  const [custom, setCustom] = useState(!formats.includes(format));
  const [example] = useState(postDateExample);
  const [previews, setPreviews] = useState<Readonly<Record<string, string>>>({});
  const bindings = postDateBindings(node, definition);
  const disabled = !store.canvas.view.editable;
  const formatDisabled = disabled || !!bindings.wpDateFormat || !!bindings.format;
  const preview = store.canvas.plugins?.preview;
  const currentBlock = blockOf(store.canvas.codec, node);
  // 默认格式和自定义格式才请求服务端；预设标签在本地生成。样例永不写回真实区块。
  useEffect(() => {
    if (!preview) return;
    let alive = true;
    const timer = setTimeout(() => {
      void preview
        .render({
          ...currentBlock,
          bindings: {},
          attrs: {
            ...currentBlock.attrs,
            datetime: example.toISOString(),
            displayType: "date",
            wpDateFormat: null,
            format: null,
            isLink: false,
          },
        })
        .then((result) => {
          if (alive)
            setPreviews((previous) => ({
              ...previous,
              "":
                new DOMParser()
                  .parseFromString(result.html, "text/html")
                  .body.textContent?.trim() || "",
            }));
        })
        .catch(() => {});
    }, 300);
    return () => {
      alive = false;
      clearTimeout(timer);
    };
  }, [preview, example, site?.dateFormat, site?.timeZone]);
  useEffect(() => {
    if (!preview || !format || formats.includes(format)) return;
    let alive = true;
    const controller = new AbortController();
    const timer = setTimeout(() => {
      void preview
        .render(
          {
            ...currentBlock,
            bindings: {},
            attrs: {
              ...currentBlock.attrs,
              datetime: example.toISOString(),
              displayType: "date",
              wpDateFormat: format,
              format: null,
              isLink: false,
            },
          },
          controller.signal,
        )
        .then((result) => {
          if (alive)
            setPreviews((previous) => ({
              ...previous,
              [format]:
                new DOMParser()
                  .parseFromString(result.html, "text/html")
                  .body.textContent?.trim() || "",
            }));
        })
        .catch(() => {});
    }, 300);
    return () => {
      alive = false;
      clearTimeout(timer);
      controller.abort();
    };
  }, [preview, example, format]);
  const variation = postDateVariation(node);
  const changeFormat = (value: string | null) =>
    onChange({ wpDateFormat: value, format: null }, true);
  return (
    <>
      <div class="npe-post-date-transform">
        <DropMenu
          label={__("PostDateSettings.Transform")}
          disabled={disabled}
          buttonClass="np-btn"
          items={[
            { value: "custom", label: __("DateTimePicker.Date") },
            { value: "date", label: __("PostDateSettings.PostDate") },
            { value: "modified", label: __("PostDateSettings.ModifiedDate") },
          ].map(({ value, label }) => ({
            id: value,
            label,
            checked: variation === value,
            onSelect: () => {
              const { view } = store.canvas;
              if (
                view.editable &&
                transformPostDate(String(node.attrs.id), value as typeof variation)(
                  view.state,
                  view.dispatch,
                )
              )
                view.dispatch(closeHistory(view.state.tr));
            },
          }))}
        >
          {__("PostDateSettings.Transform")}
        </DropMenu>
      </div>
      <Box title={__("PostDateSettings.Title")} sidebar={sidebar}>
        <div class="npe-post-date-settings" role="group" aria-label={__("SiteSettingsPage.DateFormat")}>
          <ToggleControl
            id={`${prefix}-date-default`}
            label={__("PostDateSettings.DefaultFormat")}
            value={defaultFormat}
            disabled={formatDisabled}
            help={previews[""] ? sprintf(__("PostDateSettings.Example"), previews[""]) : undefined}
            onChange={(value) => {
              const next = site?.dateFormat ? postDateWpFormat(site.dateFormat) : "F j, Y";
              setCustom(!formats.includes(next));
              changeFormat(value ? null : next);
            }}
          />
          {!defaultFormat && (
            <>
              <SelectControl
                id={`${prefix}-date-format`}
                label={__("PostDateSettings.ChooseFormat")}
                value={!custom && formats.includes(format) ? format : "custom"}
                disabled={formatDisabled}
                segmented={false}
                options={[
                  ...formats.map((value) => ({
                    value,
                    label: postDatePresetLabel(value, example, site, store.context?.locale),
                  })),
                  { value: "custom", label: __("PostDateSettings.Custom") },
                ]}
                onChange={(value) => {
                  setCustom(value === "custom");
                  if (value !== "custom") changeFormat(value);
                }}
              />
              {(custom || !formats.includes(format)) && (
                <TextControl
                  id={`${prefix}-date-custom`}
                  label={__("PostDateSettings.CustomFormat")}
                  value={format || legacy}
                  disabled={formatDisabled}
                  help={__("PostDateSettings.FormatHelp")}
                  onChange={(value) => onChange({ wpDateFormat: value || null, format: null })}
                />
              )}
              {format && (formats.includes(format) || previews[format]) && (
                <p class="np-help" aria-live="polite">
                  {sprintf(
                    __("PostDateSettings.Example"),
                    formats.includes(format)
                      ? postDatePresetLabel(format, example, site, store.context?.locale)
                      : previews[format],
                  )}
                </p>
              )}
            </>
          )}
          <ToggleControl
            id={`${prefix}-date-link`}
            label={__("CoreBlocks.LinkToPost")}
            value={node.attrs.isLink === true}
            disabled={disabled || !!bindings.isLink}
            onChange={(value) => onChange({ isLink: value }, true)}
          />
        </div>
      </Box>
    </>
  );
}
