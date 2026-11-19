/** 最新文章的四组原生设置：单项重置保留其它参数，整组重置仅作用于本组。 */
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { useEffect, useRef, useState } from "preact/hooks";
import type { ComponentChildren } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { useTermsList } from "../terms-list";
import type { EditorStore } from "../ui/store";
import { ToggleGroupControl } from "../app/sidebar/controls/controls";
import { DropdownMenu } from "../app/components/DropdownMenu";
import {
  NumberControl,
  RangeNumberControl,
  RefControl,
  SelectControl,
  ToggleControl,
} from "./controls";
import { QueryTermPicker } from "./query/QueryTermPicker";
import { SupportsPanels } from "./supports";
import "./LatestPostsPanel.css";

interface ImageSize {
  readonly name: string;
  readonly label: string;
  readonly width: number;
  readonly height: number;
}
const imageSizes = new Map<string, Promise<readonly ImageSize[]>>();
function useImageSizes(apiBase: string | undefined) {
  const [sizes, setSizes] = useState<readonly ImageSize[]>([]);
  useEffect(() => {
    if (!apiBase) return;
    let active = true;
    let request = imageSizes.get(apiBase);
    if (!request) {
      request = fetch(`${apiBase.replace(/\/$/u, "")}/media/defaults`, {
        credentials: "same-origin",
        headers: { Accept: "application/json" },
      })
        .then(async (response) => {
          if (!response.ok) throw new Error("media-defaults");
          const body = (await response.json()) as { sizes?: readonly ImageSize[] };
          return (body.sizes ?? []).filter(
            (size) => typeof size.name === "string" && typeof size.label === "string",
          );
        })
        .catch(() => []);
      imageSizes.set(apiBase, request);
    }
    void request.then((value) => {
      if (active) setSizes(value);
    });
    return () => {
      active = false;
    };
  }, [apiBase]);
  return sizes;
}

type Patch = Readonly<Record<string, unknown>>;
interface Item {
  readonly label: string;
  readonly reset: Patch;
  readonly content: ComponentChildren;
}
function ToolsPanel({
  title,
  items,
  defaults,
  attrs,
  can,
  change,
}: {
  readonly title: string;
  readonly items: readonly Item[];
  readonly defaults: Patch;
  readonly attrs: Patch;
  readonly can: (patch: Patch) => boolean;
  readonly change: (patch: Patch) => void;
}) {
  const heading = useRef<HTMLDivElement>(null);
  const equal = (patch: Patch) =>
    Object.entries(patch).every(
      ([key, value]) => JSON.stringify(attrs[key] ?? null) === JSON.stringify(value ?? null),
    );
  const reset = (patch: Patch) => {
    change(patch);
    heading.current?.querySelector<HTMLButtonElement>("button")?.focus();
  };
  return (
    <section class="npe-latest-posts-settings" aria-label={title}>
      <div class="npe-latest-posts-settings__heading" ref={heading}>
        <h2>{title}</h2>
        <DropdownMenu
          icon="more-vertical"
          label={sprintf(__("QueryPanel.Options"), title)}
          toggleProps={{ size: "small" }}
          groups={[
            {
              label: title,
              items: items.map((item, index) => ({
                id: String(index),
                label: item.label,
                checked: equal(item.reset) ? true : undefined,
                shortcut: !equal(item.reset) ? __("Common.Reset") : undefined,
                disabled: equal(item.reset) || !can(item.reset),
                accessibleWhenDisabled: true,
                onSelect: () => reset(item.reset),
              })),
            },
            {
              items: [
                {
                  id: "reset-all",
                  label: __("GallerySettings.ResetAll"),
                  disabled: equal(defaults) || !can(defaults),
                  onSelect: () => reset(defaults),
                },
              ],
            },
          ]}
        />
      </div>
      <div class="npe-latest-posts-settings__fields">
        {items.map((item) => (
          <div key={item.label}>{item.content}</div>
        ))}
      </div>
    </section>
  );
}

export function LatestPostsPanel({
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
  const attrs = node.attrs;
  const sizes = useImageSizes(store.context?.apiBase);
  const sizeOptions = sizes
    .filter((size) => size.name !== "full")
    .map((size) => ({ value: size.name, label: size.label }));
  const sourceSize = sizes.find(
    (size) => size.name === (attrs.featuredImageSizeSlug ?? "thumbnail"),
  );
  const sourceWidth = Number.isFinite(sourceSize?.width) ? sourceSize!.width : 0;
  const sourceHeight = Number.isFinite(sourceSize?.height) ? sourceSize!.height : 0;
  const scaleWidth = (scale: number) => Math.round((sourceWidth * scale) / 100);
  const scaleHeight = (scale: number) => Math.round((sourceHeight * scale) / 100);
  const imagePresets = [25, 50, 75, 100];
  const imagePreset = imagePresets.find(
    (scale) =>
      (attrs.featuredImageSizeWidth ?? sourceWidth) === scaleWidth(scale) &&
      (attrs.featuredImageSizeHeight ?? sourceHeight) === scaleHeight(scale),
  );
  if (
    attrs.featuredImageSizeSlug !== "full" &&
    !sizeOptions.some((item) => item.value === (attrs.featuredImageSizeSlug ?? "thumbnail"))
  )
    sizeOptions.unshift({
      value: String(attrs.featuredImageSizeSlug ?? "thumbnail"),
      label: String(attrs.featuredImageSizeSlug ?? "thumbnail"),
    });
  const { data, terms } = useTermsList(store.canvas.view, "category", store.context?.apiBase);
  const can = (patch: Patch) => {
    const view = store.canvas.view;
    return (
      !view.isDestroyed &&
      view.editable &&
      findById(view.state.doc, String(attrs.id))?.node === node &&
      blockTarget(view.state)?.node === node &&
      Object.keys(patch).every((key) => key in attrs && !bindingsOf(node)[key])
    );
  };
  const change = (patch: Patch) => {
    if (
      !can(patch) ||
      Object.entries(patch).every(
        ([key, value]) => JSON.stringify(attrs[key] ?? null) === JSON.stringify(value ?? null),
      )
    )
      return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, (tr) => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const toggle = (key: string, label: string): Item => ({
    label: label,
    reset: { [key]: false },
    content: (
      <ToggleControl
        id={`${prefix}-${key}`}
        label={label}
        value={attrs[key] === true}
        disabled={!can({ [key]: false })}
        onChange={(value) => change({ [key]: value })}
      />
    ),
  });
  const rangeNumber = (
    key: string,
    label: string,
    min: number,
    max: number,
    fallback: number,
  ) => (
    <RangeNumberControl
      id={`${prefix}-${key}`}
      label={label}
      value={typeof attrs[key] === "number" ? attrs[key] : fallback}
      min={min}
      max={max}
      disabled={!can({ [key]: fallback })}
      onChange={(value) => {
        if (value === null || (Number.isFinite(value) && value >= min && value <= max))
          change({ [key]: value ?? fallback });
      }}
    />
  );
  const contentDefaults = {
    displayPostContent: false,
    displayPostContentRadio: "excerpt",
    excerptLength: 55,
  };
  const imageSizeDefaults = {
    featuredImageSizeSlug: "thumbnail",
    featuredImageSizeWidth: null,
    featuredImageSizeHeight: null,
  };
  const imageDefaults = {
    displayFeaturedImage: false,
    featuredImageAlign: null,
    ...imageSizeDefaults,
    addLinkToFeaturedImage: false,
  };
  const sortDefaults = {
    order: "desc",
    orderBy: "date",
    postsToShow: 5,
    categories: null,
    selectedAuthor: null,
  };
  const categories = (Array.isArray(attrs.categories) ? attrs.categories : []) as {
    id: number;
    name: string;
  }[];
  const orderOptions = [
    { value: "date/desc", label: __("QueryPanel.NewestToOldest") },
    { value: "date/asc", label: __("QueryPanel.OldestToNewest") },
    { value: "title/asc", label: __("QueryPanel.AZ") },
    { value: "title/desc", label: __("QueryPanel.ZA") },
  ];
  const groups = [
    {
      title: "LatestPosts.Content", get label() { return __("LatestPosts.Content"); },
      defaults: contentDefaults,
      items: [
        toggle("displayPostContent", __("LatestPosts.DisplayContent")),
        ...(attrs.displayPostContent
          ? [
              {
                label: __("LatestPosts.ContentLength"),
                reset: { displayPostContentRadio: "excerpt" },
                content: (
                  <fieldset
                    id={`${prefix}-displayPostContentRadio`}
                    class="npe-latest-posts-settings__radio"
                    disabled={!can({ displayPostContentRadio: "excerpt" })}
                  >
                    <legend>{__("LatestPosts.ContentLength")}</legend>
                    {[
                      { value: "excerpt", label: __("LatestPosts.Excerpt") },
                      { value: "full_post", label: __("LatestPosts.FullPost") },
                    ].map((option) => (
                      <label key={option.value}>
                        <input
                          type="radio"
                          name={`${prefix}-content-length`}
                          value={option.value}
                          checked={(attrs.displayPostContentRadio ?? "excerpt") === option.value}
                          onChange={() => change({ displayPostContentRadio: option.value })}
                        />
                        {option.label}
                      </label>
                    ))}
                  </fieldset>
                ),
              },
              ...(attrs.displayPostContentRadio !== "full_post"
                ? [
                    {
                      label: __("LatestPosts.ExcerptLength"),
                      reset: { excerptLength: 55 },
                      content: rangeNumber(
                        "excerptLength",
                        __("LatestPosts.ExcerptLength"),
                        10,
                        100,
                        55,
                      ),
                    },
                  ]
                : []),
            ]
          : []),
      ],
    },
    {
      title: "LatestPosts.Metadata", get label() { return __("LatestPosts.Metadata"); },
      defaults: { displayAuthor: false, displayPostDate: false },
      items: [
        toggle("displayAuthor", __("LatestPosts.DisplayAuthor")),
        toggle("displayPostDate", __("LatestPosts.DisplayDate")),
      ],
    },
    {
      title: "LatestPosts.FeaturedImage", get label() { return __("LatestPosts.FeaturedImage"); },
      defaults: imageDefaults,
      items: [
        toggle("displayFeaturedImage", __("LatestPosts.DisplayImage")),
        ...(attrs.displayFeaturedImage
          ? [
              {
                label: __("LatestPosts.ImageSize"),
                reset: imageSizeDefaults,
                content: (
                  <>
                    <SelectControl
                      id={`${prefix}-featuredImageSizeSlug`}
                      label={__("GallerySettings.Resolution")}
                      help={__("ImageDimensions.ResolutionHelp")}
                      value={String(attrs.featuredImageSizeSlug ?? "thumbnail")}
                      options={sizeOptions}
                      segmented={false}
                      disabled={!can(imageSizeDefaults)}
                      onChange={(value) => {
                        if (sizeOptions.some((item) => item.value === value))
                          change({
                            featuredImageSizeSlug: value,
                            featuredImageSizeWidth: null,
                            featuredImageSizeHeight: null,
                          });
                      }}
                    />
                    <div class="npe-latest-posts-settings__dimensions">
                      {[
                        {
                          key: "featuredImageSizeWidth",
                          label: __("Common.Width"),
                          fallback: sourceWidth,
                        },
                        {
                          key: "featuredImageSizeHeight",
                          label: __("Common.Height"),
                          fallback: sourceHeight,
                        },
                      ].map(({ key, label, fallback }) => (
                        <NumberControl
                          key={key}
                          id={`${prefix}-${key}`}
                          label={label}
                          value={attrs[key] ?? fallback}
                          min={1}
                          max={10000}
                          disabled={!can({ [key]: null })}
                          onChange={(value) => {
                            if (
                              value === null ||
                              (Number.isInteger(value) && value >= 1 && value <= 10000)
                            )
                              change({ [key]: value });
                          }}
                        />
                      ))}
                    </div>
                    <fieldset
                      class="npe-latest-posts-settings__group"
                      disabled={
                        !can({ featuredImageSizeWidth: null, featuredImageSizeHeight: null })
                      }
                    >
                      <ToggleGroupControl
                        label={__("LatestPosts.ImageSizePresets")}
                        value={imagePreset === undefined ? "" : String(imagePreset)}
                        options={imagePresets.map((scale) => ({
                          value: String(scale),
                          label: `${scale}%`,
                        }))}
                        isBlock
                        onChange={(value) => {
                          const scale = Number(value);
                          if (imagePresets.includes(scale))
                            change({
                              featuredImageSizeWidth: scaleWidth(scale),
                              featuredImageSizeHeight: scaleHeight(scale),
                            });
                        }}
                      />
                    </fieldset>
                  </>
                ),
              },
              {
                label: __("LatestPosts.ImageAlign"),
                reset: { featuredImageAlign: null },
                content: (
                  <fieldset
                    id={`${prefix}-featuredImageAlign`}
                    class="npe-latest-posts-settings__group"
                    disabled={!can({ featuredImageAlign: null })}
                  >
                    <ToggleGroupControl
                      label={__("LatestPosts.ImageAlign")}
                      hideLabel={false}
                      value={String(attrs.featuredImageAlign ?? "none")}
                      options={[
                        { value: "none", icon: "align-none", label: __("ButtonGroupLayout.None") },
                        {
                          value: "left",
                          icon: "position-left",
                          label: __("Labels.Left"),
                        },
                        {
                          value: "center",
                          icon: "position-center",
                          label: __("Main.AlignCenter"),
                        },
                        {
                          value: "right",
                          icon: "position-right",
                          label: __("Labels.Right"),
                        },
                      ]}
                      isBlock
                      onChange={(value) => {
                        if (["none", "left", "center", "right"].includes(value))
                          change({ featuredImageAlign: value === "none" ? null : value });
                      }}
                    />
                  </fieldset>
                ),
              },
              toggle("addLinkToFeaturedImage", __("LatestPosts.LinkImage")),
            ]
          : []),
      ],
    },
    {
      title: "LatestPosts.Sorting", get label() { return __("LatestPosts.Sorting"); },
      defaults: sortDefaults,
      items: [
        {
          label: __("LatestPosts.SortFilter"),
          reset: sortDefaults,
          content: (
            <>
              <SelectControl
                id={`${prefix}-order`}
                label={__("QueryPanel.OrderBy")}
                value={`${attrs.orderBy}/${attrs.order}`}
                options={orderOptions}
                segmented={false}
                disabled={!can({ order: "desc", orderBy: "date" })}
                onChange={(value) => {
                  if (orderOptions.some((item) => item.value === value)) {
                    const [orderBy, order] = value.split("/");
                    change({ orderBy, order });
                  }
                }}
              />
              <fieldset
                class="npe-latest-posts-settings__categories"
                disabled={terms.status !== "ready" || !can({ categories: null })}
              >
                <QueryTermPicker
                  context={store.context ?? undefined}
                  taxonomy="category"
                  id={`${prefix}-categories`}
                  label={__("QueryPanel.Categories")}
                  value={{ ids: categories.map((item) => item.id), slugs: [] }}
                  onChange={(value) => {
                    const known = new Map(
                      [...categories, ...terms.items].map((item) => [item.id, item]),
                    );
                    const selected = value.ids.map((id) => known.get(id));
                    if (selected.every((item) => !!item))
                      change({ categories: selected.map(({ id, name }) => ({ id, name })) });
                  }}
                />
              </fieldset>
              {terms.status !== "ready" && (
                <p role={terms.status === "error" ? "alert" : "status"}>
                  {(terms.status === "error" ? __("TermsList.LoadError") : __("TermsList.Loading"))}
                  {terms.status === "error" && (
                    <button type="button" onClick={() => data.retry("category")}>
                      {__("Preview.Retry")}
                    </button>
                  )}
                </p>
              )}
              <RefControl
                id={`${prefix}-selectedAuthor`}
                label={__("Rows.Author")}
                to="user"
                apiBase={store.context?.apiBase}
                value={typeof attrs.selectedAuthor === "number" ? attrs.selectedAuthor : null}
                disabled={!can({ selectedAuthor: null })}
                onChange={(value) => change({ selectedAuthor: value })}
              />
              {rangeNumber("postsToShow", __("LatestPosts.Count"), 1, 100, 5)}
            </>
          ),
        },
      ],
    },
  ];
  return (
    <>
      <div class="npe-latest-posts-tabs" role="tablist" aria-label={definition.title}>
        {(["settings", "styles"] as const).map((value) => (
          <button
            key={value}
            type="button"
            role="tab"
            id={`${prefix}-tab-${value}`}
            aria-selected={tab === value}
            aria-controls={`${prefix}-${value}`}
            onClick={() => setTab(value)}
          >
            <WpIcon name={value === "settings" ? "settings" : "styles"} />
            <span class="np-sr">
              {(value === "settings" ? __("Cover.Settings") : __("Cover.Styles"))}
            </span>
          </button>
        ))}
      </div>
      <div role="tabpanel" id={`${prefix}-${tab}`} aria-labelledby={`${prefix}-tab-${tab}`}>
        {tab === "settings" &&
          groups.map((group) => (
            <ToolsPanel
              key={group.title}
              title={group.label}
              items={group.items}
              defaults={group.defaults}
              attrs={attrs}
              can={can}
              change={change}
            />
          ))}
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
          onChange={(name, value) => change({ [name]: value })}
          onChangeMany={change}
        />
      </div>
    </>
  );
}
