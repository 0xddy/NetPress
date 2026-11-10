/** 分页与页码复用侧栏控件，设置与样式分开显示。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import { Button } from "../../app/components/Button";
import { TabPanel } from "../../app/components/Tabs";
import { RadioControl, ToggleControl } from "../../app/sidebar/controls/controls";
import { bindingsOf } from "../../bindings/service";
import { nodeName } from "../../schema/schema";
import { SupportsPanels } from "../supports";
import { QuerySection, type QueryPanelProps } from "./QueryPanel";
import "./query.css";

const defaults = { paginationArrow: "none", showLabel: true, midSize: 2 };
const linkTypes = [
  nodeName("core/query-pagination-previous"),
  nodeName("core/query-pagination-next"),
];

export function QueryPaginationPanel(props: QueryPanelProps) {
  const { store, node, definition, prefix, onChange, announce } = props;
  if (
    definition.name !== "core/query-pagination" ||
    node.content.content.some((child) => linkTypes.includes(child.type.name))
  ) {
    return <PaginationTabs {...props} />;
  }
  return (
    <SupportsPanels
      store={store}
      announce={announce}
      sidebar
      definition={definition}
      node={node}
      palette={store.palette}
      prefix={prefix}
      onChange={(name, value) => onChange({ [name]: value })}
      onChangeMany={onChange}
    />
  );
}

function PaginationTabs({
  store,
  node,
  definition,
  prefix,
  onChange,
  announce,
}: QueryPanelProps) {
  const [tab, setTab] = useState("settings");
  const midSize = Number(node.attrs.midSize ?? defaults.midSize);
  const arrow = String(node.attrs.paginationArrow ?? defaults.paginationArrow);
  const showLabel = node.attrs.showLabel !== false;
  const pagination = definition.name === "core/query-pagination";
  const fields: { name: keyof typeof defaults; label: string; modified: boolean }[] = pagination
    ? [
        {
          name: "paginationArrow",
          label: __("QueryPaginationPanel.PaginationArrow"),
          modified: arrow !== defaults.paginationArrow,
        },
        {
          name: "showLabel",
          label: __("SocialLinks.ShowText"),
          modified: showLabel !== defaults.showLabel,
        },
      ]
    : [
        {
          name: "midSize",
          label: __("QueryPaginationPanel.NumberOfLinks"),
          modified: midSize !== defaults.midSize,
        },
      ];
  const bindings = bindingsOf(node);
  const editable = store.canvas.view.editable;
  const changeSettings = (patch: Readonly<Record<string, unknown>>) =>
    onChange(
      patch.paginationArrow === defaults.paginationArrow && !bindings.showLabel
        ? { ...patch, showLabel: defaults.showLabel }
        : patch,
    );
  const canReset = ({ name, modified }: (typeof fields)[number]) =>
    editable && modified && !bindings[name];
  const resettable = fields.filter(canReset);
  const tabs = [
    { id: "settings", label: __("CommandPalette.Settings"), icon: "cog" },
    { id: "styles", label: __("Cover.Styles"), icon: "styles" },
  ];
  const tabPrefix = `${prefix}-pagination`;
  return (
    <div class="npe-query">
      <div
        class="npe-query__tabs"
        role="tablist"
        aria-label={definition.title}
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
                  items: fields
                    .filter(
                      ({ name }) => name !== "showLabel" || arrow !== defaults.paginationArrow,
                    )
                    .map((field) => ({
                      id: field.name,
                      label: field.label,
                      ariaLabel: field.modified
                        ? sprintf(__("DimensionsPanel.Reset"), field.label)
                        : undefined,
                      checked: field.modified ? undefined : true,
                      shortcut: field.modified ? __("Common.Reset") : undefined,
                      disabled: !canReset(field),
                      accessibleWhenDisabled: true,
                      onSelect: () => changeSettings({ [field.name]: defaults[field.name] }),
                    })),
                },
                {
                  items: [
                    {
                      id: "reset",
                      label: __("BindingsPanel.ResetAll"),
                      disabled: resettable.length === 0,
                      accessibleWhenDisabled: true,
                      onSelect: () =>
                        changeSettings(
                          Object.fromEntries(resettable.map(({ name }) => [name, defaults[name]])),
                        ),
                    },
                  ],
                },
              ]}
            >
              {pagination ? (
                <>
                  <div>
                    <RadioControl
                      label={__("QueryPaginationPanel.Arrow")}
                      hideLabel={false}
                      options={[
                        { value: "none", label: __("ColorControl.None") },
                        { value: "arrow", label: __("QueryPaginationPanel.Arrow") },
                        { value: "chevron", label: __("QueryPaginationPanel.Chevron") },
                      ].map((option) => ({
                        ...option,
                        disabled: !editable || !!bindings.paginationArrow,
                      }))}
                      selected={arrow}
                      onChange={(value) => changeSettings({ paginationArrow: value })}
                    />
                    <p class="npe-sb-help">
                      {__("QueryPaginationPanel.ADecorativeArrowAppendedToTheNextAndPreviousPage")}
                    </p>
                  </div>
                  {arrow !== defaults.paginationArrow && (
                    <ToggleControl
                      label={__("QueryPaginationPanel.ShowLabelText")}
                      checked={showLabel}
                      disabled={!editable || !!bindings.showLabel}
                      help={__("QueryPaginationPanel.MakeTheLabelTextVisibleEGNextPage")}
                      onChange={(value) => onChange({ showLabel: value })}
                    />
                  )}
                </>
              ) : (
                <div class="npe-sb-field">
                  <label class="npe-sb-label" for={`${prefix}-mid-size`}>
                    {__("QueryPaginationPanel.NumberOfLinks")}
                  </label>
                  <input
                    id={`${prefix}-mid-size`}
                    class="npe-query__slider"
                    type="range"
                    min={0}
                    max={5}
                    step={1}
                    value={midSize}
                    disabled={!editable || !!bindings.midSize}
                    style={{ "--query-range-progress": `${midSize * 20}%` }}
                    aria-describedby={`${prefix}-mid-size-help`}
                    onInput={(event) => onChange({ midSize: event.currentTarget.valueAsNumber })}
                  />
                  <p id={`${prefix}-mid-size-help`} class="npe-sb-help">
                    {__("QueryPaginationPanel.SpecifyTheNumberOfLinksThatCanAppearBeforeAnd")}
                  </p>
                </div>
              )}
            </QuerySection>
            <SupportsPanels
              announce={announce}
              sidebar
              definition={{
                ...definition,
                styles: [],
                supports: {
                  anchor: definition.supports?.anchor ?? false,
                  className: definition.supports?.className ?? true,
                },
              }}
              node={node}
              palette={store.palette}
              prefix={prefix}
              onChange={(name, value) => onChange({ [name]: value })}
              onChangeMany={onChange}
            />
          </>
        ) : (
          <SupportsPanels
            store={store}
            announce={announce}
            sidebar
            section="styles"
            definition={definition}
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
