/** 术语查询的原生设置；更新查询时保留扩展字段。 */
import { __ } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import {
  DEFAULT_TERM_QUERY,
  termQuerySettings,
  type TermQuerySettings,
} from "../schema/terms-query";
import { findById } from "../serialize/ids";
import { useTermsList } from "../terms-list";
import type { EditorStore } from "../ui/store";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { ToggleGroupControl } from "../app/sidebar/controls/controls";
import { RangeNumberControl, SelectControl, ToggleControl } from "./controls";
import { QueryTermPicker } from "./query/QueryTermPicker";
import { Box, SupportsPanels } from "./supports";
import "./LatestPostsPanel.css";

type Patch = Readonly<Record<string, unknown>>;
export function TermsQueryPanel({
  store,
  node,
  definition,
  prefix,
  sidebar,
  section,
  announce,
  beforeAdvanced,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly sidebar: boolean;
  readonly section?: "settings" | "styles" | undefined;
  readonly announce: (text: string) => void;
  readonly beforeAdvanced?: ComponentChildren;
}) {
  const [visibility, setVisibility] = useState<{ id: unknown; hidden: readonly string[] }>({
    id: node.attrs.id,
    hidden: [],
  });
  const hidden = visibility.id === node.attrs.id ? visibility.hidden : [];
  const setHidden = (next: readonly string[]) => setVisibility({ id: node.attrs.id, hidden: next });
  const query = termQuerySettings(node.attrs.termQuery);
  const { taxonomies } = useTermsList(store.canvas.view, query.taxonomy, store.context?.apiBase);
  const can = (patch: Patch) => {
    const view = store.canvas.view;
    return (
      !view.isDestroyed &&
      view.editable &&
      findById(view.state.doc, String(node.attrs.id))?.node === node &&
      blockTarget(view.state)?.node === node &&
      Object.keys(patch).every((key) => key in node.attrs && !bindingsOf(node)[key])
    );
  };
  const change = (patch: Patch) => {
    if (
      !can(patch) ||
      Object.entries(patch).every(
        ([key, value]) => JSON.stringify(node.attrs[key]) === JSON.stringify(value),
      )
    )
      return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, (tr) => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const setQuery = (patch: Partial<TermQuerySettings>) =>
    change({ termQuery: { ...query, ...patch } });
  const disabled = !can({ termQuery: query });
  const included = query.include.length > 0;
  const template = store.canvas.plugins?.preview.getContext?.()?.templateSlug ?? "";
  const showInherit = ["taxonomy", "category", "tag", "archive"].includes(template) ||
    ["taxonomy-", "category-", "tag-"].some(prefix => template.startsWith(prefix));
  const orderOptions = [
    { value: "name/asc", label: __("TermsQuery.NameAscending") },
    { value: "name/desc", label: __("TermsQuery.NameDescending") },
    { value: "count/desc", label: __("TermsQuery.CountDescending") },
    { value: "count/asc", label: __("TermsQuery.CountAscending") },
  ];
  const items: { label: string; reset: Partial<TermQuerySettings>; content: ComponentChildren }[] =
    definition.name === "core/terms-query"
      ? [
          ...(showInherit ? [{
            label: __("QueryPanel.QueryType"),
            reset: { inherit: false },
            content: (
              <fieldset disabled={disabled} class="npe-terms-query-fields">
                <ToggleGroupControl
                  label={__("QueryPanel.QueryType")}
                  hideLabel={false}
                  isBlock
                  value={query.inherit ? "default" : "custom"}
                  options={[
                    { value: "default", label: __("Common.Default") },
                    { value: "custom", label: __("ColorRow.Custom") },
                  ]}
                  onChange={(value) => setQuery({ inherit: value === "default" })}
                />
                <p class="npe-sb-help">
                  {query.inherit ? __("TermsQuery.InheritedDescription") : __("TermsQuery.CustomDescription")}
                </p>
              </fieldset>
            ),
          }] : []),
          {
            label: __("TermsQuery.Taxonomy"),
            reset: { taxonomy: "category" },
            content: (
              <SelectControl
                id={`${prefix}-taxonomy`}
                label={__("TermsQuery.Taxonomy")}
                value={query.taxonomy}
                options={
                  taxonomies.items.some((item) => item.name === query.taxonomy)
                    ? taxonomies.items.map((item) => ({ value: item.name, label: item.label }))
                    : [
                        { value: query.taxonomy, label: query.taxonomy },
                        ...taxonomies.items.map((item) => ({
                          value: item.name,
                          label: item.label,
                        })),
                      ]
                }
                segmented={false}
                disabled={disabled || taxonomies.status !== "ready"}
                onChange={(value) => {
                  if (taxonomies.items.some((item) => item.name === value))
                    setQuery({ taxonomy: value, include: [] });
                }}
              />
            ),
          },
          {
            label: __("TermsQuery.OrderBy"),
            reset: { orderBy: "name", order: "asc" },
            content: (
              <SelectControl
                id={`${prefix}-order`}
                label={__("TermsQuery.OrderBy")}
                value={`${query.orderBy}/${query.order}`}
                options={orderOptions}
                segmented={false}
                disabled={disabled || included}
                help={included ? __("TermsQuery.SelectionOrderHelp") : undefined}
                onChange={(value) => {
                  if (orderOptions.some((item) => item.value === value)) {
                    const [orderBy, order] = value.split("/");
                    setQuery({ orderBy: orderBy!, order: order as "asc" | "desc" });
                  }
                }}
              />
            ),
          },
          {
            label: __("TermsQuery.SelectedTerms"),
            reset: { include: [], orderBy: "name", order: "asc" },
            content: (
              <fieldset disabled={disabled} class="npe-terms-query-fields">
                <QueryTermPicker
                  context={store.context ?? undefined}
                  taxonomy={query.taxonomy}
                  id={`${prefix}-include`}
                  label={__("TermsQuery.SelectedTerms")}
                  value={{ ids: query.include, slugs: [] }}
                  onChange={(value) => setQuery({ include: value.ids })}
                />
              </fieldset>
            ),
          },
          {
            label: __("TermsQuery.ShowEmpty"),
            reset: { hideEmpty: true },
            content: (
              <ToggleControl
                id={`${prefix}-empty`}
                label={__("TermsQuery.ShowEmpty")}
                value={!query.hideEmpty}
                disabled={disabled}
                onChange={(value) => setQuery({ hideEmpty: !value })}
              />
            ),
          },
          ...(taxonomies.items.find((item) => item.name === query.taxonomy)?.hierarchical
            ? [
                {
                  label: __("TermsQuery.ShowNested"),
                  reset: { showNested: false },
                  content: (
                    <ToggleControl
                      id={`${prefix}-nested`}
                      label={__("TermsQuery.ShowNested")}
                      value={query.showNested}
                      disabled={disabled || included}
                      help={included ? __("TermsQuery.SelectedOnlyHelp") : undefined}
                      onChange={(value) => setQuery({ showNested: value })}
                    />
                  ),
                },
              ]
            : []),
          {
            label: __("TermsQuery.MaxTerms"),
            reset: { perPage: 10 },
            content: (
              <RangeNumberControl
                id={`${prefix}-max`}
                label={__("TermsQuery.MaxTerms")}
                value={query.perPage}
                min={0}
                max={100}
                disabled={disabled}
                help={__("TermsQuery.AllTermsHelp")}
                onChange={(value) => {
                  if (value !== null && Number.isInteger(value) && value >= 0 && value <= 100)
                    setQuery({ perPage: value });
                }}
              />
            ),
          },
        ]
      : [];
  // 继承时保留自定义分类和选择，只隐藏两项控件。
  const visibleItems = query.inherit
    ? items.filter((item) => !("taxonomy" in item.reset || "include" in item.reset))
    : items;
  const same = (patch: Partial<TermQuerySettings>) =>
    Object.entries(patch).every(
      ([key, value]) =>
        JSON.stringify(query[key as keyof TermQuerySettings]) === JSON.stringify(value),
    );
  return (
    <>
      {section !== "styles" && visibleItems.length > 0 && (
        <section class="npe-latest-posts-settings" aria-label={__("TermsQuery.Settings")}>
          <div class="npe-latest-posts-settings__heading">
            <h2>{__("TermsQuery.Settings")}</h2>
            <DropdownMenu
              icon="more-vertical"
              label={__("TermsQuery.Options")}
              toggleProps={{ size: "small" }}
              groups={[
                {
                  items: visibleItems.map((item, index) => ({
                    id: String(index),
                    label: item.label,
                    checked: !hidden.includes(item.label),
                    disabled,
                    accessibleWhenDisabled: true,
                    onSelect: () => {
                      if (!can({ termQuery: query })) return;
                      if (hidden.includes(item.label))
                        setHidden(hidden.filter((label) => label !== item.label));
                      else {
                        setQuery(item.reset);
                        setHidden([...hidden, item.label]);
                      }
                    },
                  })),
                },
                {
                  items: [
                    {
                      id: "reset-all",
                      label: __("TermsQuery.ResetAll"),
                      disabled: disabled || (same(DEFAULT_TERM_QUERY) && hidden.length === 0),
                      onSelect: () => {
                        if (!can({ termQuery: query })) return;
                        setQuery(DEFAULT_TERM_QUERY);
                        setHidden([]);
                      },
                    },
                  ],
                },
              ]}
            />
          </div>
          <div class="npe-latest-posts-settings__fields">
            {visibleItems
              .filter((item) => !hidden.includes(item.label))
              .map((item) => (
                <div key={item.label}>{item.content}</div>
              ))}
          </div>
        </section>
      )}
      {section !== "styles" && definition.name === "core/term-name" && (
        <Box title={__("TermsQuery.Settings")} sidebar={sidebar}>
          {!hidden.includes("isLink") && (
            <ToggleControl
              id={`${prefix}-link`}
              label={__("TermsQuery.LinkName")}
              value={node.attrs.isLink === true}
              disabled={!can({ isLink: false })}
              onChange={(value) => change({ isLink: value })}
            />
          )}
          <DropdownMenu
            icon="more-vertical"
            label={__("TermsQuery.Options")}
            groups={[
              {
                items: [
                  {
                    id: "link",
                    label: __("TermsQuery.LinkName"),
                    checked: !hidden.includes("isLink"),
                    disabled: !can({ isLink: false }),
                    onSelect: () => {
                      if (!can({ isLink: false })) return;
                      if (hidden.includes("isLink")) setHidden([]);
                      else {
                        change({ isLink: false });
                        setHidden(["isLink"]);
                      }
                    },
                  },
                  {
                    id: "reset-link",
                    label: __("TermsQuery.ResetAll"),
                    disabled:
                      !can({ isLink: false }) || (!node.attrs.isLink && hidden.length === 0),
                    onSelect: () => {
                      if (!can({ isLink: false })) return;
                      change({ isLink: false });
                      setHidden([]);
                    },
                  },
                ],
              },
            ]}
          />
        </Box>
      )}
      <SupportsPanels
        store={store}
        node={node}
        definition={definition}
        palette={store.palette}
        prefix={prefix}
        sidebar={sidebar}
        section={section === "settings" ? "advanced" : section}
        announce={announce}
        onChange={(name, value) => change({ [name]: value })}
        onChangeMany={change}
        beforeAdvanced={beforeAdvanced}
        advancedContent={
          definition.name === "core/terms-query" ? (
            <SelectControl
              id={`${prefix}-tag`}
              label={__("TermsQuery.HTMLElement")}
              value={node.attrs.tagName ?? "div"}
              options={["div", "main", "section", "aside"].map((value) => ({
                value,
                label: `<${value}>`,
              }))}
              segmented={false}
              disabled={!can({ tagName: "div" })}
              onChange={(value) => {
                if (["div", "main", "section", "aside"].includes(value)) change({ tagName: value });
              }}
            />
          ) : undefined
        }
      />
    </>
  );
}
