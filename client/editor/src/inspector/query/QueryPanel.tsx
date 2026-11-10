/** 循环查询的 WordPress 设置侧栏，所有编辑只回传扁平属性补丁。 */
import type { ComponentChildren } from "preact";
import { useContext, useEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { __, sprintf } from "@netpress/editor-sdk";
import { Button } from "../../app/components/Button";
import { AppContext } from "../../app/services";
import { DropdownMenu, type MenuGroup } from "../../app/components/DropdownMenu";
import { PanelBody } from "../../app/components/PanelBody";
import { TabPanel } from "../../app/components/Tabs";
import { postFormats } from "../../app/post-formats";
import {
  ToggleControl,
  SelectControl,
  TextControl,
  ToggleGroupControl,
} from "../../app/sidebar/controls/controls";
import type { BlockDefinition } from "../../schema/definitions";
import { isAnchor, supportsClassName } from "../../schema/supports";
import type { EditorStore } from "../../ui/store";
import { SupportsPanels } from "../supports";
import { bindingsOf } from "../../bindings/service";
import { querySupportsClientNavigation } from "../../canvas/query-navigation";
import { QueryAuthorPicker, QueryFormatPicker, QueryParentPicker, QueryTermPicker, type QueryTermSelection } from "./QueryTermPicker";
import "./query.css";

export interface QueryPanelProps {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly onChange: (patch: Readonly<Record<string, unknown>>) => void;
  readonly announce: (text: string) => void;
}

interface ContentType {
  readonly name: string;
  readonly label: string;
  readonly itemLabel?: string;
  readonly isPublic: boolean;
  readonly supports?: readonly string[];
  readonly taxonomies: readonly QueryTaxonomy[];
}

interface QueryTaxonomy {
  readonly name: string;
  readonly label: string;
}

interface QueryTermFilter {
  readonly taxonomy: string;
  readonly ids?: readonly number[];
  readonly slugs?: readonly string[];
  readonly exclude?: boolean;
  readonly includeChildren?: boolean;
}

type Filter = "termFilters" | "author" | "search" | "parents" | "formats" | "excludeCurrent";
type DisplayField = "perPage" | "offset" | "pages";

/** 使用侧栏原有菜单与标题样式，设置组本身常开。 */
export function QuerySection(props: {
  readonly title: string;
  readonly menu: readonly MenuGroup[];
  readonly empty?: boolean;
  readonly children: ComponentChildren;
}) {
  return (
    <section class="npe-query__section" aria-label={props.title}>
      <div class={`npe-query__heading${props.empty ? " is-empty" : ""}`}>
        <h2>{props.title}</h2>
        <DropdownMenu
          icon={props.empty ? "plus" : "more-vertical"}
          label={sprintf(__("QueryPanel.Options"), props.title)}
          groups={props.menu}
          toggleProps={{ size: "small" }}
        />
      </div>
      <div class="npe-query__fields">{props.children}</div>
    </section>
  );
}

/** 范围与数字共用一个值，暂时清空或越界的输入不会写入文档。 */
function QueryNumber(props: {
  readonly id: string;
  readonly label: string;
  readonly value: number;
  readonly min: number;
  readonly max?: number;
  readonly range?: boolean;
  readonly help?: string;
  readonly onChange: (value: number) => void;
}) {
  const [draft, setDraft] = useState(String(props.value));
  useEffect(() => setDraft(String(props.value)), [props.value]);
  const edit = (value: string) => {
    setDraft(value);
    const number = Number(value);
    if (
      value !== "" &&
      Number.isInteger(number) &&
      number >= props.min &&
      number <= (props.max ?? 2147483647)
    )
      props.onChange(number);
  };
  return (
    <div class="npe-sb-field">
      <label class="npe-sb-label" for={props.id}>
        {props.label}
      </label>
      <div class={props.range ? "npe-query__range" : undefined}>
        {props.range && (
          <input
            class="npe-query__slider"
            type="range"
            aria-label={props.label}
            min={props.min}
            max={props.max}
            step={1}
            value={props.value}
            style={{
              "--query-range-progress": `${((props.value - props.min) / (100 - props.min)) * 100}%`,
            }}
            onInput={(event) => edit(event.currentTarget.value)}
          />
        )}
        <input
          id={props.id}
          class="npe-sb-input"
          type="number"
          min={props.min}
          max={props.max}
          step={1}
          value={draft}
          aria-describedby={props.help ? `${props.id}-help` : undefined}
          onInput={(event) => edit(event.currentTarget.value)}
          onBlur={() => setDraft(String(props.value))}
        />
      </div>
      {props.help && (
        <p id={`${props.id}-help`} class="npe-sb-help">
          {props.help}
        </p>
      )}
    </div>
  );
}

/** 设置与样式分别呈现，高级属性只在设置页出现一次。 */
export function QueryPanel({
  store,
  node,
  definition,
  prefix,
  onChange,
  announce,
}: QueryPanelProps) {
  const [tab, setTab] = useState("settings");
  const [types, setTypes] = useState<readonly ContentType[]>([]);
  const [typeState, setTypeState] = useState<"loading" | "ready" | "failed">("loading");
  const [visible, setVisible] = useState<readonly Filter[]>([]);
  const [displayVisible, setDisplayVisible] = useState<readonly DisplayField[]>(["perPage"]);
  const apiBase = store.context?.apiBase;
  useEffect(() => {
    if (apiBase === undefined) return;
    const controller = new AbortController();
    setTypes([]);
    setTypeState("loading");
    void fetch(`${apiBase.replace(/\/+$/, "")}/types/`, {
      credentials: "same-origin",
      headers: { Accept: "application/json" },
      signal: controller.signal,
    })
      .then(async (response) => {
        if (!response.ok) throw new Error(String(response.status));
        const body = (await response.json()) as { types: ContentType[] };
        if (controller.signal.aborted) return;
        setTypes(body.types.filter((type) => type.isPublic));
        setTypeState("ready");
      })
      .catch(() => {
        if (!controller.signal.aborted) setTypeState("failed");
      });
    return () => controller.abort();
  }, [apiBase]);

  const text = (name: string, fallback = "") => String(node.attrs[name] ?? fallback);
  const inherit = node.attrs.inherit === true;
  const app = useContext(AppContext);
  const region = app?.data.region;
  const templateType = region?.templateSlug?.split("-")[0];
  const singular = !region || (templateType != null && ["404", "blank", "single", "page", "custom", "wp"].includes(templateType));
  const currentType = region ? (templateType === "single" ? "post" : templateType) : app?.data.type.name;
  const canExclude = (type: string) => !app || (singular && type === currentType);
  const postType = text("postType", "post");
  const typeDefinition = types.find((type) => type.name === postType);
  const hierarchical = typeDefinition?.supports?.includes("hierarchy") ?? postType === "page";
  const orderable = typeDefinition?.supports?.includes("ordering") ?? postType === "page";
  const siteFormats = app?.data.site.postFormats ?? app?.data.type.postFormats ?? [];
  const hasFormats = postType === "post" && siteFormats.length > 0;
  const parents = (node.attrs.parents ?? []) as readonly number[];
  const formats = (node.attrs.formats ?? []) as readonly string[];
  const orderBy = text("orderBy", "date");
  const order = text("order", "desc");
  const sort = `${orderBy}/${order}`;
  const sticky = text("sticky");
  const settingBindings = bindingsOf(node);
  const settingsFields = [
    { id: "query-type", label: __("QueryPanel.QueryType"), defaults: { inherit: true } },
    ...(!inherit ? [
      { id: "post-type", label: __("QueryPanel.PostType"), defaults: { postType: definition.attributes.postType?.default ?? "post" } },
      { id: "order-by", label: __("QueryPanel.OrderBy"), defaults: {
        orderBy: definition.attributes.orderBy?.default ?? "date", order: definition.attributes.order?.default ?? "desc",
      } },
      ...(postType === "post" ? [{ id: "sticky", label: __("QueryPanel.StickyPosts"), defaults: { sticky: "" } }] : []),
    ] : []),
  ].map((field) => {
    const attributes = Object.entries(field.defaults);
    const modified = attributes.some(([key, value]) => node.attrs[key] !== value);
    const writable = store.canvas.view.editable && attributes.every(([key]) => !settingBindings[key]);
    return { ...field, modified, writable };
  });
  const resetSettings = Object.fromEntries(settingsFields
    .filter((field) => field.modified && field.writable)
    .flatMap((field) => Object.entries(field.defaults)));
  const perPage = Number(node.attrs.perPage ?? app?.data.site.postsPerPage ?? 10);
  const offset = Number(node.attrs.offset ?? 0);
  const pages = Number(node.attrs.pages ?? 0);
  const author = typeof node.attrs.author === "number" && node.attrs.author !== 0 ? node.attrs.author : null;
  const authors = author !== null ? [author] : ((node.attrs.authors ?? []) as readonly number[]);
  const termFilters = [...((node.attrs.termFilters ?? []) as readonly QueryTermFilter[])];
  const legacyTaxonomy = text("taxonomy");
  const legacySlugs = text("terms")
    .split(/[,，]/u)
    .map((slug) => slug.trim())
    .filter(Boolean);
  if (legacyTaxonomy && legacySlugs.length > 0)
    termFilters.push({ taxonomy: legacyTaxonomy, slugs: legacySlugs });
  const taxonomies = (typeDefinition?.taxonomies ?? []).filter((taxonomy) => taxonomy.name !== "post-format" ||
    termFilters.some((filter) => filter.taxonomy === taxonomy.name));
  const registeredTaxonomies = new Set(
    types.flatMap((type) => type.taxonomies.map((taxonomy) => taxonomy.name)),
  );
  // 已保存的分类法即使已不在类型注册表里，也保留可见的移除入口。
  for (const filter of termFilters)
    if (
      !registeredTaxonomies.has(filter.taxonomy) &&
      !taxonomies.some((taxonomy) => taxonomy.name === filter.taxonomy)
    )
      taxonomies.push({ name: filter.taxonomy, label: filter.taxonomy });
  const fallbackTypes = [
    { value: "post", label: __("Linkoptions.Posts") },
    { value: "page", label: __("Linkoptions.Pages") },
  ];
  const typeOptions =
    apiBase === undefined
      ? fallbackTypes
      : types.map((type) => ({ value: type.name, label: type.label }));
  const typeLabel =
    typeOptions.find((type) => type.value === postType)?.label ??
    fallbackTypes.find((type) => type.value === postType)?.label ??
    postType;
  // 未安装的类型及旧排序仍明确显示，只有用户选了新值才替换。
  if (!typeOptions.some((type) => type.value === postType))
    typeOptions.push({ value: postType, label: typeLabel });
  const sortOptions = [
    { value: "date/desc", label: __("QueryPanel.NewestToOldest") },
    { value: "date/asc", label: __("QueryPanel.OldestToNewest") },
    { value: "title/asc", label: __("QueryPanel.AZ") },
    { value: "title/desc", label: __("QueryPanel.ZA") },
    ...(orderable ? [
      { value: "menu_order/asc", label: __("QueryPanel.MenuOrderAscending") },
      { value: "menu_order/desc", label: __("QueryPanel.MenuOrderDescending") },
    ] : []),
  ];
  if (!sortOptions.some((option) => option.value === sort))
    sortOptions.push({
      value: sort,
      label: sprintf(__("QueryPanel.SavedOrder"), orderBy, order),
    });
  const stickyOptions = [
    { value: "", label: __("QueryPanel.Include") },
    { value: "ignore", label: __("QueryPanel.Ignore") },
    { value: "exclude", label: __("QueryPanel.Exclude") },
    { value: "only", label: __("QueryPanel.Only") },
  ];
  if (!stickyOptions.some((option) => option.value === sticky))
    stickyOptions.push({ value: sticky, label: sprintf(__("QueryPanel.SavedValue"), sticky) });
  const filters: { name: Filter; label: string; active: boolean; reset: unknown }[] = [
    ...(taxonomies.length > 0
      ? [
          {
            name: "termFilters" as const,
            label: __("QueryPanel.Taxonomy"),
            active: termFilters.some((filter) =>
              taxonomies.some((taxonomy) => taxonomy.name === filter.taxonomy),
            ),
            reset: [],
          },
        ]
      : []),
    { name: "author", label: __("Rows.Author"), active: authors.length > 0, reset: null },
    { name: "search", label: __("QueryPanel.Keyword"), active: text("search") !== "", reset: "" },
    ...(hierarchical ? [{ name: "parents" as const, label: __("QueryPanel.Parents"), active: parents.length > 0, reset: [] }] : []),
    ...(hasFormats ? [{ name: "formats" as const, label: __("QueryPanel.Formats"), active: formats.length > 0, reset: [] }] : []),
    ...(canExclude(postType) ? [{
      name: "excludeCurrent",
      label: __("QueryPanel.Exclude"),
      active: typeof node.attrs.excludeCurrent === "boolean",
      reset: null,
    } as const] : []),
  ];
  const shown = (name: Filter) =>
    visible.includes(name) || filters.some((filter) => filter.name === name && filter.active);
  // 编辑已保存的筛选项时保留入口，清空值后仍可继续输入。
  const changeFilter = (name: Filter, value: unknown) => {
    setVisible((current) => (current.includes(name) ? current : [...current, name]));
    onChange({ [name]: value, ...(name === "author" ? { authors: [] } : {}) });
  };
  const changeTermFilter = (index: number, filter: QueryTermFilter, value: QueryTermSelection) => {
    const next = [...termFilters];
    const updated = { ...filter, ...value };
    if (index < 0) next.push(updated);
    else next[index] = updated;
    setVisible((current) =>
      current.includes("termFilters") ? current : [...current, "termFilters"],
    );
    onChange({
      termFilters: next.filter((item) => (item.ids?.length ?? 0) + (item.slugs?.length ?? 0) > 0),
      taxonomy: "",
      terms: "",
    });
  };
  const filterMenu: MenuGroup[] = [
    {
      label: __("QueryPanel.Filters"),
      items: filters.map((filter) => ({
        id: filter.name,
        label: filter.label,
        ariaLabel: shown(filter.name)
          ? sprintf(__("BindingsPanel.HideAndReset"), filter.label)
          : sprintf(__("BindingsPanel.Show"), filter.label),
        checked: shown(filter.name),
        onSelect: () => {
          if (shown(filter.name)) {
            setVisible(visible.filter((name) => name !== filter.name));
            onChange({
              [filter.name]: filter.reset,
              ...(filter.name === "termFilters" ? { taxonomy: "", terms: "" } : {}),
              ...(filter.name === "author" ? { authors: [] } : {}),
            });
          } else setVisible([...visible, filter.name]);
        },
      })),
    },
    {
      items: [
        {
          id: "reset",
          label: __("BindingsPanel.ResetAll"),
          disabled: !filters.some((filter) => shown(filter.name)),
          onSelect: () => {
            setVisible([]);
            onChange({
              author: null,
              authors: [],
              parents: [],
              formats: [],
              search: "",
              excludeCurrent: null,
              termFilters: [],
              taxonomy: "",
              terms: "",
            });
          },
        },
      ],
    },
  ];
  const displayFields: { name: DisplayField; label: string; value: number; reset: number }[] = [
    { name: "perPage", label: __("QueryPanel.ItemsPerPage"), value: perPage, reset: 10 },
    { name: "offset", label: __("QueryPanel.Offset"), value: offset, reset: 0 },
    { name: "pages", label: __("QueryPanel.MaxPagesToShow"), value: pages, reset: 0 },
  ];
  const displayShown = (name: DisplayField) =>
    displayVisible.includes(name) ||
    (name !== "perPage" && displayFields.some((field) => field.name === name && field.value !== field.reset));
  const changeDisplay = (name: DisplayField, value: number) => {
    setDisplayVisible((current) => (current.includes(name) ? current : [...current, name]));
    onChange({ [name]: value });
  };
  const displayMenu: MenuGroup[] = [
    {
      label: __("QueryPanel.Display"),
      items: displayFields.map((field) => ({
        id: field.name,
        closeOnSelect: false,
        label: field.label,
        ariaLabel: displayShown(field.name)
          ? sprintf(__("BindingsPanel.HideAndReset"), field.label)
          : sprintf(__("BindingsPanel.Show"), field.label),
        checked: displayShown(field.name),
        onSelect: () => {
          if (displayShown(field.name)) {
            setDisplayVisible(displayVisible.filter((name) => name !== field.name));
            if (field.name !== "perPage") onChange({ [field.name]: field.reset });
          } else setDisplayVisible([...displayVisible, field.name]);
        },
      })),
    },
    {
      items: [
        {
          id: "reset",
          label: __("BindingsPanel.ResetAll"),
          disabled: displayFields.every(
            (field) =>
              (field.name === "perPage" || field.value === field.reset) && !displayShown(field.name),
          ),
          onSelect: () => {
            setDisplayVisible([]);
            onChange({ offset: 0, pages: 0 });
          },
        },
      ],
    },
  ];
  const tabs = [
    { id: "settings", label: __("CommandPalette.Settings"), icon: "cog" },
    { id: "styles", label: __("Cover.Styles"), icon: "styles" },
  ];
  const tabPrefix = `${prefix}-query`;
  const tag = text("tagName", "div");
  const clientNavigationCompatible = querySupportsClientNavigation(node, store.canvas.codec);
  const tags = [...(definition.attributes.tagName?.values ?? ["div", "section", "main", "aside"])];
  if (!tags.includes(tag)) tags.push(tag);
  return (
    <div class="npe-query">
      <div
        class="npe-query__tabs"
        role="tablist"
        aria-label={__("QueryStarter.QueryLoop")}
        onKeyDown={(event) => {
          if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
          event.preventDefault();
          const next =
            event.key === "Home"
              ? "settings"
              : event.key === "End"
                ? "styles"
                : tab === "settings"
                  ? "styles"
                  : "settings";
          setTab(next);
          event.currentTarget.querySelector<HTMLButtonElement>(`[data-tab="${next}"]`)?.focus();
        }}
      >
        {tabs.map((item) => (
          <Button
            key={item.id}
            icon={item.icon}
            label={item.label}
            class="npe-query__tab"
            role="tab"
            id={`${tabPrefix}-${item.id}`}
            data-tab={item.id}
            aria-selected={tab === item.id}
            aria-controls={`${tabPrefix}-${item.id}-panel`}
            tabIndex={tab === item.id ? 0 : -1}
            onClick={() => setTab(item.id)}
          />
        ))}
      </div>
      <TabPanel idPrefix={tabPrefix} id={tab}>
        {tab === "settings" ? (
          <>
            <QuerySection
              title={__("CommandPalette.Settings")}
              menu={[
                {
                  items: settingsFields.map((field) => ({
                    id: field.id,
                    label: field.label,
                    checked: field.modified ? undefined : true,
                    ariaLabel: field.modified ? sprintf(__("DimensionsPanel.Reset"), field.label) : undefined,
                    disabled: !field.writable || !field.modified,
                    accessibleWhenDisabled: true,
                    onSelect: () => onChange(field.defaults),
                  })),
                },
                {
                  items: [
                    {
                      id: "reset",
                      label: __("BindingsPanel.ResetAll"),
                      disabled: Object.keys(resetSettings).length === 0,
                      accessibleWhenDisabled: true,
                      onSelect: () => onChange(resetSettings),
                    },
                  ],
                },
              ]}
            >
              <div>
                <ToggleGroupControl
                  label={__("QueryPanel.QueryType")}
                  hideLabel={false}
                  isBlock
                  value={inherit ? "default" : "custom"}
                  options={[
                    { value: "default", label: __("Common.Default") },
                    { value: "custom", label: __("ColorRow.Custom") },
                  ]}
                  onChange={(value) => onChange({ inherit: value === "default", ...(value === "default" ? { excludeCurrent: null } : {}) })}
                />
                <p class="npe-sb-help">
                  {inherit ? __("Query.InheritedDescription") : __("Query.CustomDescription")}
                </p>
                {inherit && app && singular && (
                  <p class="npe-query__warning" role="status">{__("QueryPanel.InheritSingularWarning")}</p>
                )}
              </div>
              {!inherit && (
                <>
                  <div>
                    <ToggleGroupControl
                      label={__("QueryPanel.PostType")}
                      hideLabel={false}
                      isBlock
                      value={postType}
                      options={typeOptions}
                      onChange={(value) => {
                        if (value === postType) return;
                        setVisible((current) => current.filter((name) =>
                          name !== "parents" && name !== "formats" && (name !== "excludeCurrent" || canExclude(value))));
                        onChange({
                          postType: value, parents: [],
                          ...(value !== "post" ? { sticky: "", formats: [] } : {}),
                          ...(!canExclude(value) ? { excludeCurrent: null } : {}),
                        });
                      }}
                    />
                    <p class="npe-sb-help">
                      {__("QueryPanel.SelectTheTypeOfContentToDisplayPostsPagesOr")}
                    </p>
                    {apiBase !== undefined && typeState !== "ready" && (
                      <p class="npe-sb-help" role="status">
                        {typeState === "failed"
                          ? __("QueryPanel.CouldNotLoadPostTypes")
                          : __("QueryPanel.LoadingPostTypes")}
                      </p>
                    )}
                  </div>
                  <SelectControl
                    label={__("QueryPanel.OrderBy")}
                    value={sort}
                    options={sortOptions}
                    onChange={(value) => {
                      if (value === sort) return;
                      const [nextOrderBy, nextOrder] = value.split("/");
                      onChange({ orderBy: nextOrderBy, order: nextOrder });
                    }}
                  />
                  {postType === "post" && <SelectControl
                    label={__("QueryPanel.StickyPosts")}
                    value={sticky}
                    options={stickyOptions}
                    help={__("QueryPanel.StickyPostsAlwaysAppearFirstRegardlessOfTheirPublishDate")}
                    onChange={(value) => onChange({ sticky: value })}
                  />}
                </>
              )}
            </QuerySection>
            {!inherit && (
              <>
                <QuerySection
                  title={__("QueryPanel.Display")}
                  menu={displayMenu}
                  empty={!displayFields.some((field) => displayShown(field.name))}
                >
                  {!displayFields.some((field) => displayShown(field.name)) && (
                    <p class="npe-sb-visually-hidden">
                      {__("QueryPanel.AllOptionsAreCurrentlyHidden")}
                    </p>
                  )}
                  {displayShown("perPage") && (
                    <QueryNumber
                      id={`${prefix}-perPage`}
                      label={__("QueryPanel.ItemsPerPage")}
                      value={perPage}
                      min={1}
                      max={100}
                      range
                      onChange={(value) => changeDisplay("perPage", value)}
                    />
                  )}
                  {displayShown("offset") && (
                    <QueryNumber
                      id={`${prefix}-offset`}
                      label={__("QueryPanel.Offset")}
                      value={offset}
                      min={0}
                      max={100}
                      onChange={(value) => changeDisplay("offset", value)}
                    />
                  )}
                  {displayShown("pages") && (
                    <QueryNumber
                      id={`${prefix}-pages`}
                      label={__("QueryPanel.MaxPagesToShow")}
                      value={pages}
                      min={0}
                      help={__("QueryPanel.LimitTheNumberOfPagesToShowEvenIfThe")}
                      onChange={(value) => changeDisplay("pages", value)}
                    />
                  )}
                </QuerySection>
                <QuerySection
                  title={__("QueryPanel.Filters")}
                  menu={filterMenu}
                  empty={!filters.some((filter) => shown(filter.name))}
                >
                  {!filters.some((filter) => shown(filter.name)) && (
                    <p class="npe-sb-visually-hidden">
                      {__("QueryPanel.AllOptionsAreCurrentlyHidden")}
                    </p>
                  )}
                  {shown("termFilters") &&
                    taxonomies.flatMap((taxonomy) =>
                      [false, true].flatMap((exclude) => {
                        const label =
                          taxonomy.name === "category"
                            ? __("QueryPanel.Categories")
                            : taxonomy.name === "tag"
                              ? __("QueryPanel.Tag")
                              : taxonomy.label;
                        const matching = termFilters.flatMap((filter, index) =>
                          filter.taxonomy === taxonomy.name && (filter.exclude === true) === exclude
                            ? [{ filter, index }]
                            : [],
                        );
                        const fields: { filter: QueryTermFilter; index: number }[] =
                          matching.length > 0
                            ? matching
                            : [{ filter: { taxonomy: taxonomy.name, exclude }, index: -1 }];
                        return fields.map(({ filter, index }, fieldIndex) => (
                          <QueryTermPicker
                            key={`${taxonomy.name}-${exclude}-${fieldIndex}`}
                            id={`${prefix}-${taxonomy.name}-${exclude ? "exclude" : "include"}-${fieldIndex}`}
                            context={store.context ?? undefined}
                            taxonomy={taxonomy.name}
                            label={exclude ? sprintf(__("Query.ExcludedFilter"), label) : label}
                            value={{ ids: filter.ids ?? [], slugs: filter.slugs ?? [] }}
                            unavailable={{
                              ids: termFilters
                                .filter(
                                  (item) =>
                                    item.taxonomy === taxonomy.name &&
                                    (item.exclude === true) !== exclude,
                                )
                                .flatMap((item) => item.ids ?? []),
                              slugs: termFilters
                                .filter(
                                  (item) =>
                                    item.taxonomy === taxonomy.name &&
                                    (item.exclude === true) !== exclude,
                                )
                                .flatMap((item) => item.slugs ?? []),
                            }}
                            onChange={(value) => changeTermFilter(index, filter, value)}
                          />
                        ));
                      }),
                    )}
                  {shown("author") && (
                    <QueryAuthorPicker
                      id={`${prefix}-author`}
                      label={__("Rows.Author")}
                      context={store.context ?? undefined}
                      value={authors}
                      onChange={(value) => {
                        setVisible((current) => current.includes("author") ? current : [...current, "author"]);
                        onChange({ author: value.length === 1 ? value[0] : null, authors: value.length > 1 ? value : [] });
                      }}
                    />
                  )}
                  {shown("search") && (
                    <TextControl
                      label={__("QueryPanel.Keyword")}
                      value={text("search")}
                      onChange={(value) => changeFilter("search", value)}
                    />
                  )}
                  {hierarchical && shown("parents") && (
                    <QueryParentPicker
                      key={postType}
                      id={`${prefix}-parents`}
                      label={__("QueryPanel.Parents")}
                      context={store.context ?? undefined}
                      postType={postType}
                      value={parents}
                      onChange={(value) => changeFilter("parents", value)}
                    />
                  )}
                  {hasFormats && shown("formats") && (
                    <QueryFormatPicker
                      id={`${prefix}-formats`}
                      label={__("QueryPanel.Formats")}
                      options={postFormats().filter(({ value }) => value === "standard" || siteFormats.includes(value))}
                      value={formats}
                      onChange={(value) => changeFilter("formats", value)}
                    />
                  )}
                  {canExclude(postType) && shown("excludeCurrent") && (
                    <ToggleControl
                      label={__("QueryPanel.ExcludeCurrent")}
                      checked={node.attrs.excludeCurrent === true}
                      help={sprintf(__("QueryPanel.ExcludeTheCurrentFromTheQuery"), typeDefinition?.itemLabel ?? typeLabel)}
                      onChange={(value) => changeFilter("excludeCurrent", value)}
                    />
                  )}
                </QuerySection>
              </>
            )}
            <PanelBody
              title={__("QueryPanel.Advanced")}
              initialOpen={false}
              class="npe-query__advanced"
            >
              <div class="npe-query__fields">
                <ToggleControl
                  label={__("QueryPanel.ReloadFullPage")}
                  checked={node.attrs.enhancedPagination !== true}
                  disabled={!clientNavigationCompatible || !store.canvas.view.editable || Object.hasOwn(bindingsOf(node), "enhancedPagination")}
                  help={(clientNavigationCompatible ? __("QueryPanel.ReloadFullPageHelp") : __("QueryPanel.ClientNavigationUnsupported"))}
                  onChange={(value) => {
                    if (clientNavigationCompatible && store.canvas.view.editable && !Object.hasOwn(bindingsOf(node), "enhancedPagination"))
                      onChange({ enhancedPagination: !value });
                  }}
                />
                <SelectControl
                  label={__("QueryPanel.HTMLElement")}
                  value={tag}
                  options={tags.map((value) => ({ value, label: value }))}
                  onChange={(value) => onChange({ tagName: value })}
                />
                {definition.supports?.anchor && (
                  <TextControl
                    label={__("QueryPanel.HTMLAnchor")}
                    value={text("anchor")}
                    onChange={(value) =>
                      onChange({ anchor: value === "" || isAnchor(value) ? value || null : null })
                    }
                  />
                )}
                {supportsClassName(definition) && (
                  <TextControl
                    label={__("QueryPanel.AdditionalCSSClassEs")}
                    value={text("className")}
                    help={__("QueryPanel.SeparateMultipleClassesWithSpaces")}
                    onChange={(value) => onChange({ className: value || null })}
                  />
                )}
              </div>
            </PanelBody>
          </>
        ) : (
          <SupportsPanels
            store={store}
            announce={announce}
            sidebar
            definition={{
              ...definition,
              supports: { ...definition.supports, anchor: false, className: false },
            }}
            node={node}
            palette={store.palette}
            prefix={prefix}
            onChange={(name, value) => onChange({ [name]: value })}
            onChangeMany={onChange}
          />
        )}
      </TabPanel>
    </div>
  );
}
