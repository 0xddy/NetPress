/** 父列表的局部树、编号设置与外观页签；行菜单沿用文档列表视图。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useContext, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { AppContext } from "../app/services";
import { toggleBlockHtml } from "../canvas/inline-html";
import { bindingsOf } from "../bindings/service";
import { ListView } from "../list-view/ListView";
import { CreatePatternDialog } from "../patterns/CreatePatternDialog";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";
import { NumberControl, SelectControl, ToggleControl } from "./controls";
import { SupportsPanels } from "./supports";
import "./ListInspector.css";

export function ListInspector({
  store,
  definition,
  node,
  prefix,
  onChange,
  announce,
  beforeAdvanced,
}: {
  readonly store: EditorStore;
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly prefix: string;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
  readonly announce: (text: string) => void;
  readonly beforeAdvanced?: ComponentChildren;
}) {
  const app = useContext(AppContext);
  const [tab, setTab] = useState("list");
  const [creating, setCreating] = useState<{ from: number; to: number } | null>(null);
  const tabs = [
    { id: "list", label: __("ListInspector.ListView"), icon: "list-view" },
    { id: "settings", label: __("ListInspector.Settings"), icon: "cog" },
    { id: "styles", label: __("ListInspector.Styles"), icon: "styles" },
  ];
  const bindings = bindingsOf(node);
  const supports = (section: "advanced" | "styles") => (
    <SupportsPanels
      store={store}
      definition={definition}
      node={node}
      palette={store.palette}
      prefix={prefix}
      sidebar
      section={section}
      onChange={(name, value) => onChange({ [name]: value })}
      onChangeMany={onChange}
      announce={announce}
      beforeAdvanced={beforeAdvanced}
    />
  );
  return (
    <div class="npe-list-inspector">
      <div
        class="npe-list-inspector__tabs"
        role="tablist"
        aria-label={__("ListInspector.Tabs")}
        onKeyDown={(event) => {
          const index = tabs.findIndex((item) => item.id === tab);
          const next =
            event.key === "Home"
              ? 0
              : event.key === "End"
                ? tabs.length - 1
                : event.key === "ArrowRight"
                  ? (index + 1) % tabs.length
                  : event.key === "ArrowLeft"
                    ? (index + tabs.length - 1) % tabs.length
                    : -1;
          if (next < 0) return;
          event.preventDefault();
          setTab(tabs[next]!.id);
          event.currentTarget.querySelectorAll<HTMLButtonElement>('[role="tab"]')[next]?.focus();
        }}
      >
        {tabs.map((item) => (
          <button
            type="button"
            role="tab"
            id={`${prefix}-tab-${item.id}`}
            aria-label={item.label}
            aria-selected={tab === item.id}
            aria-controls={`${prefix}-panel-${item.id}`}
            tabIndex={tab === item.id ? 0 : -1}
            onClick={() => setTab(item.id)}
          >
            <WpIcon name={item.icon} size={24} />
          </button>
        ))}
      </div>
      {tabs.map((item) => (
        <div
          role="tabpanel"
          id={`${prefix}-panel-${item.id}`}
          aria-labelledby={`${prefix}-tab-${item.id}`}
          hidden={tab !== item.id}
        >
          {item.id === "list" && (
            <ListView
              store={store}
              rootId={String(node.attrs.id)}
              announce={announce}
              onCreatePattern={setCreating}
              onLockBlock={app ? (lockBlockId) => app.ui.set({ lockBlockId }) : undefined}
              onRenameBlock={app ? (renameBlockId) => app.ui.set({ renameBlockId }) : undefined}
              onEditBlockHtml={(id) => toggleBlockHtml(store.canvas.view, store.canvas.codec, id)}
              onVisibilityBlock={
                app ? (visibilityBlockIds) => app.ui.set({ visibilityBlockIds }) : undefined
              }
              onBrowseAll={app ? (at) => app.ui.toggleSecondary("inserter", at) : undefined}
            />
          )}
          {item.id === "settings" && (
            <>
              {node.attrs.ordered === true && (
                <section
                  class="npe-list-inspector__settings"
                  aria-label={__("ListInspector.Settings")}
                >
                  <h2>{__("ListInspector.Settings")}</h2>
                  <SelectControl
                    id={`${prefix}-list-type`}
                    label={__("ListInspector.ListStyle")}
                    value={node.attrs.type ?? "decimal"}
                    segmented={false}
                    disabled={!!bindings.type}
                    options={[
                      { value: "decimal", label: __("ListInspector.Decimal") },
                      { value: "upper-alpha", label: __("ListInspector.UpperAlpha") },
                      { value: "lower-alpha", label: __("ListInspector.LowerAlpha") },
                      { value: "upper-roman", label: __("ListInspector.UpperRoman") },
                      { value: "lower-roman", label: __("ListInspector.LowerRoman") },
                    ]}
                    onChange={(value) => onChange({ type: value })}
                  />
                  <NumberControl
                    id={`${prefix}-list-start`}
                    label={__("ListInspector.Start")}
                    value={node.attrs.start ?? null}
                    step={1}
                    disabled={!!bindings.start}
                    onChange={(value) => {
                      if (
                        value === null ||
                        (Number.isInteger(value) && value >= -2147483648 && value <= 2147483647)
                      )
                        onChange({ start: value });
                    }}
                  />
                  <ToggleControl
                    id={`${prefix}-list-reversed`}
                    label={__("ListInspector.Reversed")}
                    value={node.attrs.reversed === true}
                    disabled={!!bindings.reversed}
                    onChange={(value) => onChange({ reversed: value })}
                  />
                </section>
              )}
              {supports("advanced")}
            </>
          )}
          {item.id === "styles" && supports("styles")}
        </div>
      ))}
      {creating && (
        <CreatePatternDialog
          store={store}
          from={creating.from}
          to={creating.to}
          announce={announce}
          onClose={() => setCreating(null)}
        />
      )}
    </div>
  );
}
