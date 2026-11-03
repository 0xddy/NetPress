/** 分页与页码复用侧栏控件，设置与样式分开显示。 */
import { __ } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import { Button } from "../../app/components/Button";
import { TabPanel } from "../../app/components/Tabs";
import { CheckboxControl, RadioControl } from "../../app/sidebar/controls/controls";
import { SupportsPanels } from "../supports";
import { QuerySection, type QueryPanelProps } from "./QueryPanel";
import "./query.css";

export function QueryPaginationPanel({
  store,
  node,
  definition,
  prefix,
  onChange,
  announce,
}: QueryPanelProps) {
  const [tab, setTab] = useState("settings");
  const midSize = Number(node.attrs.midSize ?? 2);
  const arrow = String(node.attrs.paginationArrow ?? "none");
  const pagination = definition.name === "core/query-pagination";
  const tabs = [
    { id: "settings", label: __("CommandPalette.Settings"), icon: "cog" },
    { id: "styles", label: __("Announce.Style"), icon: "styles" },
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
                  items: [
                    {
                      id: "reset",
                      label: __("BindingsPanel.ResetAll"),
                      onSelect: () =>
                        onChange(
                          pagination
                            ? { paginationArrow: "none", showLabel: true }
                            : { midSize: 2 },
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
                      ]}
                      selected={arrow}
                      onChange={(value) =>
                        onChange({
                          paginationArrow: value,
                          ...(value === "none" ? { showLabel: true } : {}),
                        })
                      }
                    />
                    <p class="npe-sb-help">
                      {__("QueryPaginationPanel.ADecorativeArrowAppendedToTheNextAndPreviousPage")}
                    </p>
                  </div>
                  {arrow !== "none" && (
                    <CheckboxControl
                      label={__("QueryPaginationPanel.ShowLabelText")}
                      checked={node.attrs.showLabel !== false}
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
