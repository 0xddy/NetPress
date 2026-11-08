/** 评论族的原生参数、单项重置和整组重置；所有修改走同一历史与绑定检查。 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, createBlockNode, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { NumberControl, SelectControl, TextControl, ToggleControl } from "./controls";
import {
  postDateExample,
  postDateFormats,
  postDatePresetLabel,
  postDateWpFormat,
  type PostDateSite,
} from "./post-date";
import "./LatestPostsPanel.css";
import "./PostDateSettingsPanel.css";

type Patch = Readonly<Record<string, unknown>>;
export interface CommentsPanelProps {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly site?: PostDateSite | undefined;
}
export function CommentsPanel({ store, node, definition, prefix, site }: CommentsPanelProps) {
  const attrs = node.attrs;
  const can = (patch: Patch) => {
    const view = store.canvas.view;
    return (
      !view.isDestroyed &&
      view.editable &&
      blockTarget(view.state)?.node === node &&
      findById(view.state.doc, String(attrs.id))?.node === node &&
      Object.keys(patch).every((key) => key in attrs && !bindingsOf(node)[key]) &&
      setBlockAttrs(patch)(view.state)
    );
  };
  const equal = (patch: Patch) =>
    Object.entries(patch).every(
      ([key, value]) => JSON.stringify(attrs[key] ?? null) === JSON.stringify(value ?? null),
    );
  const change = (patch: Patch) => {
    if (!can(patch) || equal(patch)) return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, (tr) => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const items: { key: string; label: string; reset: Patch; control: ComponentChildren }[] = [];
  const toggle = (key: string, label: string, fallback = true) => {
    const reset = { [key]: fallback };
    items.push({
      key,
      label,
      reset,
      control: (
        <ToggleControl
          id={`${prefix}-${key}`}
          label={label}
          value={attrs[key] !== false}
          disabled={!can(reset)}
          onChange={(value) => change({ [key]: value })}
        />
      ),
    });
  };
  const select = (
    key: string,
    label: string,
    fallback: string,
    options: readonly { value: string; label: string }[],
    segmented?: boolean,
  ) => {
    const value = String(attrs[key] ?? fallback);
    const patch = (value: string) => ({
      [key]: value,
      ...(key === "displayContent" ? { displayExcerpt: null } : {}),
    });
    items.push({
      key,
      label,
      reset: patch(fallback),
      control: (
        <SelectControl
          id={`${prefix}-${key}`}
          label={label}
          value={value}
          options={options}
          segmented={segmented}
          disabled={!can(patch(fallback))}
          onChange={(value) => change(patch(value))}
        />
      ),
    });
  };
  const name = definition.name;
  if (name === "core/latest-comments") {
    toggle("displayAvatar", __("CommentsUI.DisplayAvatar"));
    toggle("displayDate", __("CommentsUI.DisplayDate"));
    select(
      "displayContent",
      __("CommentsUI.DisplayContent"),
      "excerpt",
      [
        { value: "none", label: __("ThemeSettingsPage.NoContent") },
        { value: "excerpt", label: __("LatestPosts.Excerpt") },
        { value: "full", label: __("CommentsUI.Full") },
      ],
      false,
    );
    const label = __("CommentsUI.Count");
    const reset = { commentsToShow: 5 };
    const value = Number(attrs.commentsToShow);
    const disabled = !can(reset);
    const changeCount = (count: number | null) => {
      if (count !== null && Number.isInteger(count) && count >= 1 && count <= 100)
        change({ commentsToShow: count });
    };
    items.push({
      key: "commentsToShow",
      label,
      reset,
      control: (
        <div class="npe-latest-comments-settings__count">
          <label class="np-label" for={`${prefix}-commentsToShow-range`}>
            {label}
          </label>
          <input
            id={`${prefix}-commentsToShow-range`}
            type="range"
            min={1}
            max={100}
            step={1}
            value={value}
            disabled={disabled}
            onInput={(event) => changeCount(event.currentTarget.valueAsNumber)}
          />
          <NumberControl
            id={`${prefix}-commentsToShow`}
            label={label}
            value={value}
            min={1}
            max={100}
            step={1}
            disabled={disabled}
            onChange={changeCount}
          />
        </div>
      ),
    });
  }
  if (name === "core/comments")
    select(
      "tagName",
      __("CommentsUI.Tag"),
      "div",
      ["div", "section", "aside"].map((value) => ({ value, label: value })),
    );
  if (name === "core/comments-title") {
    toggle("showPostTitle", __("CommentsUI.ShowPostTitle"));
    toggle("showCommentsCount", __("CommentsUI.ShowCount"));
  }
  if (["core/comment-author-name", "core/comment-date"].includes(name))
    toggle(
      "isLink",
      (name === "core/comment-author-name" ? __("CommentsUI.AuthorLink") : __("CommentsUI.Link")),
    );
  if (
    name === "core/comment-edit-link" ||
    (name === "core/comment-author-name" && attrs.isLink !== false)
  ) {
    const reset = { linkTarget: "_self" };
    items.push({
      key: "linkTarget",
      label: __("CommentsUI.NewTab"),
      reset,
      control: (
        <ToggleControl
          id={`${prefix}-linkTarget`}
          label={__("CommentsUI.NewTab")}
          value={attrs.linkTarget === "_blank"}
          disabled={!can(reset)}
          onChange={(value) => change({ linkTarget: value ? "_blank" : "_self" })}
        />
      ),
    });
  }
  if (name === "core/comment-date") {
    const reset = { format: null, wpDateFormat: null };
    items.push({
      key: "format",
      label: __("CommentsUI.DateFormat"),
      reset,
      control: (
        <CommentDateFormatPicker
          key={String(attrs.id)}
          prefix={prefix}
          node={node}
          site={site}
          locale={store.context?.locale}
          disabled={!can(reset)}
          onChange={change}
        />
      ),
    });
  }
  if (name === "core/comments-pagination") {
    select("paginationArrow", __("QueryPaginationPanel.Arrow"), "none", [
      { value: "none", label: __("ColorControl.None") },
      { value: "arrow", label: __("QueryPaginationPanel.Arrow") },
      { value: "chevron", label: __("QueryPaginationPanel.Chevron") },
    ]);
    select("orientation", __("GroupLayout.Orientation"), "horizontal", [
      { value: "horizontal", label: __("GroupLayout.Horizontal") },
      { value: "vertical", label: __("GroupLayout.Vertical") },
    ]);
    select(
      "justifyContent",
      __("GroupLayout.Alignment"),
      "left",
      ["left", "center", "right", "space-between"].map((value, index) => ({
        value,
        label: [() => __("LayoutPanel.JustifyItemsLeft"), () => __("LayoutPanel.JustifyItemsCenter"), () => __("LayoutPanel.JustifyItemsRight"), () => __("ButtonGroupLayout.SpaceBetween")][index]!(),
      })),
    );
    toggle("flexWrap", __("GroupLayout.AllowWrap"));
  }
  const defaults = Object.assign(
    name === "core/comment-author-name" ? { linkTarget: "_self" } : {},
    ...items.map((item) => item.reset),
  );
  return (
    <>
      {name === "core/comments" && attrs.legacy === true && (
        <button
          type="button"
          class="np-btn"
          disabled={!store.canvas.view.editable || !can({ legacy: false })}
          onClick={() => {
            if (!can({ legacy: false })) return;
            const fresh = createBlockNode(store.canvas.codec, definition, {
              ...attrs,
              legacy: false,
            });
            const target = blockTarget(store.canvas.view.state);
            if (fresh && target)
              store.canvas.view.dispatch(
                closeHistory(
                  store.canvas.view.state.tr.replaceWith(
                    target.pos,
                    target.pos + node.nodeSize,
                    fresh.type.create({ ...fresh.attrs, id: attrs.id }, fresh.content),
                  ),
                ),
              );
          }}
        >
          {__("CommentsUI.Convert")}
        </button>
      )}
      {items.length > 0 && (
        <section class="npe-latest-posts-settings" aria-label={__("CommandPalette.Settings")}>
          <div class="npe-latest-posts-settings__heading">
            <h2>{__("CommandPalette.Settings")}</h2>
            <DropdownMenu
              icon="more-vertical"
              label={__("GallerySettings.Options")}
              groups={[
                {
                  items: items.map((item) => ({
                    id: item.key,
                    label: item.label,
                    disabled: !can(item.reset) || equal(item.reset),
                    checked: equal(item.reset) ? true : undefined,
                    shortcut: equal(item.reset) ? undefined : __("Common.Reset"),
                    onSelect: () => change(item.reset),
                  })),
                },
                {
                  items: [
                    {
                      id: "reset-all",
                      label: __("GallerySettings.ResetAll"),
                      disabled: !can(defaults) || equal(defaults),
                      onSelect: () => change(defaults),
                    },
                  ],
                },
              ]}
            />
          </div>
          <div class="npe-latest-posts-settings__fields">
            {items.map((item) => (
              <div key={item.key}>{item.control}</div>
            ))}
          </div>
        </section>
      )}
    </>
  );
}

/** 评论只选择显示格式，不提供文章日期来源、日期变体或日期值入口。 */
function CommentDateFormatPicker({
  node,
  prefix,
  site,
  locale,
  disabled,
  onChange,
}: {
  readonly node: Node;
  readonly prefix: string;
  readonly site?: PostDateSite | undefined;
  readonly locale: string | undefined;
  readonly disabled: boolean;
  readonly onChange: (patch: Patch) => void;
}) {
  const formats = postDateFormats(locale);
  const legacy = String(node.attrs.format || "");
  const format = String(node.attrs.wpDateFormat || (legacy ? postDateWpFormat(legacy) : ""));
  const defaultFormat = !format && !legacy;
  const [customState, setCustomState] = useState({ format, value: !formats.includes(format) });
  const custom = customState.format === format ? customState.value : !formats.includes(format);
  const setCustom = (value: boolean) => setCustomState({ format, value });
  const [example] = useState(postDateExample);
  const siteFormat = site?.dateFormat ? postDateWpFormat(site.dateFormat) : "F j, Y";
  const changeFormat = (value: string | null) => onChange({ wpDateFormat: value, format: null });
  return (
    <div class="npe-post-date-settings">
      <ToggleControl
        id={`${prefix}-date-default`}
        label={__("PostDateSettings.DefaultFormat")}
        value={defaultFormat}
        disabled={disabled}
        help={
          formats.includes(siteFormat)
            ? sprintf(
                __("PostDateSettings.Example"),
                postDatePresetLabel(siteFormat, example, site, locale),
              )
            : undefined
        }
        onChange={(value) => {
          setCustom(!formats.includes(siteFormat));
          changeFormat(value ? null : siteFormat);
        }}
      />
      {!defaultFormat && (
        <>
          <SelectControl
            id={`${prefix}-date-format`}
            label={__("PostDateSettings.ChooseFormat")}
            value={!custom && formats.includes(format) ? format : "custom"}
            disabled={disabled}
            segmented={false}
            options={[
              ...formats.map((value) => ({
                value,
                label: postDatePresetLabel(value, example, site, locale),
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
              value={format}
              disabled={disabled}
              help={__("PostDateSettings.FormatHelp")}
              onChange={(value) => changeFormat(value || null)}
            />
          )}
          {format && formats.includes(format) && (
            <p class="np-help" aria-live="polite">
              {sprintf(
                __("PostDateSettings.Example"),
                postDatePresetLabel(format, example, site, locale),
              )}
            </p>
          )}
        </>
      )}
    </div>
  );
}
