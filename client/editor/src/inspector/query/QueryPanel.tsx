/** 循环查询的 WordPress 设置侧栏，所有编辑只回传扁平属性补丁。 */
import type { ComponentChildren } from "preact";
import { useEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { __, sprintf } from "@netpress/editor-sdk";
import { Button } from "../../app/components/Button";
import { DropdownMenu, type MenuGroup } from "../../app/components/DropdownMenu";
import { PanelBody } from "../../app/components/PanelBody";
import { TabPanel } from "../../app/components/Tabs";
import {
  ToggleControl,
  SelectControl,
  TextControl,
  ToggleGroupControl,
} from "../../app/sidebar/controls/controls";
import type { BlockDefinition } from "../../schema/definitions";
import { isAnchor, supportsClassName } from "../../schema/supports";
import type { EditorStore } from "../../ui/store";
import { RefControl } from "../controls";
import { SupportsPanels } from "../supports";
import { QueryTermPicker, type QueryTermSelection } from "./QueryTermPicker";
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
  readonly isPublic: boolean;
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

type Filter = "termFilters" | "author" | "search" | "excludeCurrent";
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
          label={sprintf(__("{0} 选项"), props.title)}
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
  const postType = text("postType", "post");
  const orderBy = text("orderBy", "date");
  const order = text("order", "desc");
  const sort = `${orderBy}/${order}`;
  const sticky = text("sticky");
  const perPage = Number(node.attrs.perPage ?? 10);
  const offset = Number(node.attrs.offset ?? 0);
  const pages = Number(node.attrs.pages ?? 0);
  const author = typeof node.attrs.author === "number" ? node.attrs.author : null;
  const termFilters = [...((node.attrs.termFilters ?? []) as readonly QueryTermFilter[])];
  const legacyTaxonomy = text("taxonomy");
  const legacySlugs = text("terms")
    .split(/[,，]/u)
    .map((slug) => slug.trim())
    .filter(Boolean);
  if (legacyTaxonomy && legacySlugs.length > 0)
    termFilters.push({ taxonomy: legacyTaxonomy, slugs: legacySlugs });
  const taxonomies = [...(types.find((type) => type.name === postType)?.taxonomies ?? [])];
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
    { value: "post", label: __("文章") },
    { value: "page", label: __("页面") },
  ];
  const typeOptions =
    apiBase === undefined
      ? fallbackTypes
      : types.map((type) => ({ value: type.name, label: __(type.label) }));
  const typeLabel =
    typeOptions.find((type) => type.value === postType)?.label ??
    fallbackTypes.find((type) => type.value === postType)?.label ??
    postType;
  // 未安装的类型及旧排序仍明确显示，只有用户选了新值才替换。
  if (!typeOptions.some((type) => type.value === postType))
    typeOptions.push({ value: postType, label: typeLabel });
  const sortOptions = [
    { value: "date/desc", label: __("从最新至最旧排序") },
    { value: "date/asc", label: __("从最旧至最新排序") },
    { value: "title/asc", label: __("标题升序排列") },
    { value: "title/desc", label: __("标题降序排列") },
  ];
  if (!sortOptions.some((option) => option.value === sort))
    sortOptions.push({
      value: sort,
      label: sprintf(__("已保存的排序（{0} / {1}）"), orderBy, order),
    });
  const stickyOptions = [
    { value: "", label: __("包括") },
    { value: "ignore", label: __("忽略") },
    { value: "exclude", label: __("排除") },
    { value: "only", label: __("仅") },
  ];
  if (!stickyOptions.some((option) => option.value === sticky))
    stickyOptions.push({ value: sticky, label: sprintf(__("已保存的值（{0}）"), sticky) });
  const filters: { name: Filter; label: string; active: boolean; reset: unknown }[] = [
    ...(taxonomies.length > 0
      ? [
          {
            name: "termFilters" as const,
            label: __("分类法"),
            active: termFilters.some((filter) =>
              taxonomies.some((taxonomy) => taxonomy.name === filter.taxonomy),
            ),
            reset: [],
          },
        ]
      : []),
    { name: "author", label: __("作者"), active: author !== null, reset: null },
    { name: "search", label: __("关键字"), active: text("search") !== "", reset: "" },
    {
      name: "excludeCurrent",
      label: __("排除"),
      active: node.attrs.excludeCurrent === true,
      reset: false,
    },
  ];
  const shown = (name: Filter) =>
    visible.includes(name) || filters.some((filter) => filter.name === name && filter.active);
  // 编辑已保存的筛选项时保留入口，清空值后仍可继续输入。
  const changeFilter = (name: Filter, value: unknown) => {
    setVisible((current) => (current.includes(name) ? current : [...current, name]));
    onChange({ [name]: value });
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
      label: __("筛选条件"),
      items: filters.map((filter) => ({
        id: filter.name,
        label: filter.label,
        ariaLabel: shown(filter.name)
          ? sprintf(__("隐藏并重置 {0}"), filter.label)
          : sprintf(__("显示 {0}"), filter.label),
        checked: shown(filter.name),
        onSelect: () => {
          if (shown(filter.name)) {
            setVisible(visible.filter((name) => name !== filter.name));
            onChange({
              [filter.name]: filter.reset,
              ...(filter.name === "termFilters" ? { taxonomy: "", terms: "" } : {}),
            });
          } else setVisible([...visible, filter.name]);
        },
      })),
    },
    {
      items: [
        {
          id: "reset",
          label: __("重置全部"),
          disabled: !filters.some((filter) => shown(filter.name)),
          onSelect: () => {
            setVisible([]);
            onChange({
              author: null,
              search: "",
              excludeCurrent: false,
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
    { name: "perPage", label: __("每页项目"), value: perPage, reset: 10 },
    { name: "offset", label: __("偏移"), value: offset, reset: 0 },
    { name: "pages", label: __("要显示的最大页面数"), value: pages, reset: 0 },
  ];
  const displayShown = (name: DisplayField) =>
    displayVisible.includes(name) ||
    displayFields.some((field) => field.name === name && field.value !== field.reset);
  const changeDisplay = (name: DisplayField, value: number) => {
    setDisplayVisible((current) => (current.includes(name) ? current : [...current, name]));
    onChange({ [name]: value });
  };
  const displayMenu: MenuGroup[] = [
    {
      label: __("显示"),
      items: displayFields.map((field) => ({
        id: field.name,
        closeOnSelect: false,
        label: field.label,
        ariaLabel: displayShown(field.name)
          ? sprintf(__("隐藏并重置 {0}"), field.label)
          : sprintf(__("显示 {0}"), field.label),
        checked: displayShown(field.name),
        onSelect: () => {
          if (displayShown(field.name)) {
            setDisplayVisible(displayVisible.filter((name) => name !== field.name));
            onChange({ [field.name]: field.reset });
          } else setDisplayVisible([...displayVisible, field.name]);
        },
      })),
    },
    {
      items: [
        {
          id: "reset",
          label: __("重置全部"),
          disabled: displayFields.every(
            (field) =>
              field.value === field.reset &&
              displayShown(field.name) === (field.name === "perPage"),
          ),
          onSelect: () => {
            setDisplayVisible(["perPage"]);
            onChange({ perPage: 10, offset: 0, pages: 0 });
          },
        },
      ],
    },
  ];
  const tabs = [
    { id: "settings", label: __("设置"), icon: "cog" },
    { id: "styles", label: __("样式"), icon: "styles" },
  ];
  const tabPrefix = `${prefix}-query`;
  const tag = text("tagName", "div");
  const tags = [...(definition.attributes.tagName?.values ?? ["div", "section", "main", "aside"])];
  if (!tags.includes(tag)) tags.push(tag);
  return (
    <div class="npe-query">
      <div
        class="npe-query__tabs"
        role="tablist"
        aria-label={__("循环查询")}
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
              title={__("设置")}
              menu={[
                {
                  items: [
                    {
                      id: "reset",
                      label: __("重置全部"),
                      onSelect: () =>
                        onChange({
                          inherit: definition.attributes.inherit?.default === true,
                          postType: definition.attributes.postType?.default ?? "post",
                          orderBy: definition.attributes.orderBy?.default ?? "date",
                          order: definition.attributes.order?.default ?? "desc",
                          sticky: definition.attributes.sticky?.default ?? "",
                        }),
                    },
                  ],
                },
              ]}
            >
              <div>
                <ToggleGroupControl
                  label={__("查询类型")}
                  hideLabel={false}
                  isBlock
                  value={inherit ? "default" : "custom"}
                  options={[
                    { value: "default", label: __("默认") },
                    { value: "custom", label: __("自定义") },
                  ]}
                  onChange={(value) => onChange({ inherit: value === "default" })}
                />
                <p class="npe-sb-help">
                  {inherit
                    ? __("根据当前模板显示文章或自定义文章类型的列表。")
                    : __("根据特定标准显示文章或自定义文章类型的列表。")}
                </p>
              </div>
              {!inherit && (
                <>
                  <div>
                    <ToggleGroupControl
                      label={__("文章类型")}
                      hideLabel={false}
                      isBlock
                      value={postType}
                      options={typeOptions}
                      onChange={(value) => onChange({ postType: value })}
                    />
                    <p class="npe-sb-help">
                      {__("选择要显示的内容类型：文章、页面或自定义文章类型。")}
                    </p>
                    {apiBase !== undefined && typeState !== "ready" && (
                      <p class="npe-sb-help" role="status">
                        {typeState === "failed"
                          ? __("无法加载文章类型。")
                          : __("正在加载文章类型…")}
                      </p>
                    )}
                  </div>
                  <SelectControl
                    label={__("排序")}
                    value={sort}
                    options={sortOptions}
                    onChange={(value) => {
                      if (value === sort) return;
                      const [nextOrderBy, nextOrder] = value.split("/");
                      onChange({ orderBy: nextOrderBy, order: nextOrder });
                    }}
                  />
                  <SelectControl
                    label={__("置顶文章")}
                    value={sticky}
                    options={stickyOptions}
                    help={
                      sticky === "" ? __("置顶文章始终优先显示，无论其发布日期如何。") : undefined
                    }
                    onChange={(value) => onChange({ sticky: value })}
                  />
                </>
              )}
            </QuerySection>
            {!inherit && (
              <>
                <QuerySection
                  title={__("显示")}
                  menu={displayMenu}
                  empty={!displayFields.some((field) => displayShown(field.name))}
                >
                  {!displayFields.some((field) => displayShown(field.name)) && (
                    <p class="npe-sb-visually-hidden">{__("当前全部选项已隐藏")}</p>
                  )}
                  {displayShown("perPage") && (
                    <QueryNumber
                      id={`${prefix}-perPage`}
                      label={__("每页项目")}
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
                      label={__("偏移")}
                      value={offset}
                      min={0}
                      onChange={(value) => changeDisplay("offset", value)}
                    />
                  )}
                  {displayShown("pages") && (
                    <QueryNumber
                      id={`${prefix}-pages`}
                      label={__("要显示的最大页面数")}
                      value={pages}
                      min={0}
                      help={__(
                        "限制要显示的页面数目，即使有更多查询结果。要显示所有页面，请使用 0（零）。",
                      )}
                      onChange={(value) => changeDisplay("pages", value)}
                    />
                  )}
                </QuerySection>
                <QuerySection
                  title={__("筛选条件")}
                  menu={filterMenu}
                  empty={!filters.some((filter) => shown(filter.name))}
                >
                  {!filters.some((filter) => shown(filter.name)) && (
                    <p class="npe-sb-visually-hidden">{__("当前全部选项已隐藏")}</p>
                  )}
                  {shown("termFilters") &&
                    taxonomies.flatMap((taxonomy) =>
                      [false, true].flatMap((exclude) => {
                        const label =
                          taxonomy.name === "category"
                            ? __("分类目录")
                            : taxonomy.name === "tag"
                              ? __("标签")
                              : __(taxonomy.label);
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
                            label={exclude ? sprintf(__("排除：{0}"), label) : label}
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
                    <RefControl
                      id={`${prefix}-author`}
                      label={__("作者")}
                      to="user"
                      apiBase={apiBase}
                      value={author}
                      onChange={(value) => changeFilter("author", value)}
                    />
                  )}
                  {shown("search") && (
                    <TextControl
                      label={__("关键字")}
                      value={text("search")}
                      onChange={(value) => changeFilter("search", value)}
                    />
                  )}
                  {shown("excludeCurrent") && (
                    <ToggleControl
                      label={__("排除当前")}
                      checked={node.attrs.excludeCurrent === true}
                      help={sprintf(__("从查询中排除当前的 {0}。"), typeLabel)}
                      onChange={(value) => changeFilter("excludeCurrent", value)}
                    />
                  )}
                </QuerySection>
              </>
            )}
            <PanelBody title={__("高级")} initialOpen={false} class="npe-query__advanced">
              <div class="npe-query__fields">
                <SelectControl
                  label={__("HTML 元素")}
                  value={tag}
                  options={tags.map((value) => ({ value, label: value }))}
                  onChange={(value) => onChange({ tagName: value })}
                />
                {definition.supports?.anchor && (
                  <TextControl
                    label={__("HTML 锚点")}
                    value={text("anchor")}
                    onChange={(value) =>
                      onChange({ anchor: value === "" || isAnchor(value) ? value || null : null })
                    }
                  />
                )}
                {supportsClassName(definition) && (
                  <TextControl
                    label={__("额外的 CSS 类")}
                    value={text("className")}
                    help={__("多个类请用空格分开")}
                    onChange={(value) => onChange({ className: value || null })}
                  />
                )}
              </div>
            </PanelBody>
          </>
        ) : (
          <SupportsPanels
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
