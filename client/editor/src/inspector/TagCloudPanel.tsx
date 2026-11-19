/** 标签云原生设置；控件显隐仅属于当前节点的作者界面。 */
import { __ } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { SelectControl } from "../app/sidebar/controls/controls";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { useTagCloudTaxonomies } from "../terms-list";
import type { EditorStore } from "../ui/store";
import { NumberControl, ToggleControl } from "./controls";
import { SupportsPanels } from "./supports";
import { TagCloudFontSize, tagCloudQuantity, TAG_CLOUD_UNITS } from "./TagCloudFontSize";
import "./TagCloudPanel.css";

type Patch = Readonly<Record<string, unknown>>;
const defaults = {
  taxonomy: "tag",
  smallestFontSize: "8pt",
  largestFontSize: "22pt",
  numberOfTags: 45,
  showTagCounts: false,
};

export function TagCloudPanel({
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
  const taxonomies = useTagCloudTaxonomies(store.canvas.view, store.context?.apiBase);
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
  const fontPatch = (name: string, value: string) => {
    const other = name === "smallestFontSize" ? "largestFontSize" : "smallestFontSize";
    const unit = tagCloudQuantity(value).unit;
    return {
      [name]: value,
      ...(tagCloudQuantity(node.attrs[other]).unit !== unit
        ? { [other]: `${tagCloudQuantity(node.attrs[other]).number}${unit}` }
        : {}),
    };
  };
  const fontDefaults = { smallestFontSize: "8pt", largestFontSize: "22pt" };
  const allowedUnits = [...(store.palette.spacingUnits ?? ["%", "px", "em", "rem"]), "pt"];
  const units = TAG_CLOUD_UNITS.filter((unit) => allowedUnits.includes(unit));
  const items: { id: string; label: string; reset: Patch; content: ComponentChildren }[] = [
    {
      id: "taxonomy",
      label: __("TagCloud.Taxonomy"),
      reset: { taxonomy: "tag" },
      content: (
        <SelectControl
          id={`${prefix}-taxonomy`}
          label={__("TagCloud.Taxonomy")}
          value={node.attrs.taxonomy}
          options={[
            { value: "", label: __("TagCloud.SelectTaxonomy"), disabled: true },
            ...(!taxonomies.items.some((item) => item.name === node.attrs.taxonomy)
              ? [{ value: node.attrs.taxonomy, label: node.attrs.taxonomy, disabled: true }]
              : []),
            ...taxonomies.items.map((item) => ({ value: item.name, label: item.label })),
          ]}
          disabled={
            !can({ taxonomy: "tag" }) || taxonomies.status !== "ready" || !taxonomies.items.length
          }
          onChange={(value) => {
            if (taxonomies.items.some((item) => item.name === value)) change({ taxonomy: value });
          }}
        />
      ),
    },
    {
      id: "font",
      label: __("TagCloud.FontSize"),
      reset: fontDefaults,
      content: (
        <div class="npe-tag-cloud-settings__fonts">
          {(["smallestFontSize", "largestFontSize"] as const).map((name) => (
            <TagCloudFontSize
              key={name}
              id={`${prefix}-${name}`}
              label={(name === "smallestFontSize" ? __("TagCloud.SmallestSize") : __("TagCloud.LargestSize"))}
              value={node.attrs[name]}
              units={units}
              disabled={!can(fontDefaults)}
              onChange={(value) => change(fontPatch(name, value))}
            />
          ))}
        </div>
      ),
    },
    {
      id: "number",
      label: __("TagCloud.NumberOfTags"),
      reset: { numberOfTags: 45 },
      content: (
        <div class="npe-tag-cloud-settings__number">
          <label class="np-label" for={`${prefix}-range`}>
            {__("TagCloud.NumberOfTags")}
          </label>
          <input
            id={`${prefix}-range`}
            type="range"
            min="1"
            max="100"
            step="1"
            value={node.attrs.numberOfTags}
            disabled={!can({ numberOfTags: 45 })}
            onInput={(event) => {
              const value = Number(event.currentTarget.value);
              if (Number.isInteger(value) && value >= 1 && value <= 100)
                change({ numberOfTags: value });
            }}
          />
          <NumberControl
            id={`${prefix}-number`}
            label={__("TagCloud.NumberOfTags")}
            value={node.attrs.numberOfTags}
            min={1}
            max={100}
            step={1}
            disabled={!can({ numberOfTags: 45 })}
            onChange={(value) => {
              if (value !== null && Number.isInteger(value) && value >= 1 && value <= 100)
                change({ numberOfTags: value });
            }}
          />
        </div>
      ),
    },
    {
      id: "counts",
      label: __("TagCloud.ShowTagCounts"),
      reset: { showTagCounts: false },
      content: (
        <ToggleControl
          id={`${prefix}-counts`}
          label={__("TagCloud.ShowTagCounts")}
          value={node.attrs.showTagCounts}
          disabled={!can({ showTagCounts: false })}
          onChange={(value) => change({ showTagCounts: value })}
        />
      ),
    },
  ];
  return (
    <>
      {section !== "styles" && <section class="npe-tag-cloud-settings" aria-label={__("TagCloud.Settings")}>
        <div class="npe-tag-cloud-settings__heading">
          <h2>{__("TagCloud.Settings")}</h2>
          <DropdownMenu
            icon="more-vertical"
            label={__("TagCloud.Options")}
            toggleProps={{ size: "small" }}
            groups={[
              {
                items: items.map((item) => ({
                  id: item.id,
                  label: item.label,
                  checked: !hidden.includes(item.id),
                  disabled: !can(item.reset),
                  accessibleWhenDisabled: true,
                  onSelect: () => {
                    if (!can(item.reset)) return;
                    if (hidden.includes(item.id)) setHidden(hidden.filter((id) => id !== item.id));
                    else {
                      change(item.reset);
                      setHidden([...hidden, item.id]);
                    }
                  },
                })),
              },
              {
                items: [
                  {
                    id: "reset-all",
                    label: __("TagCloud.ResetAll"),
                    disabled:
                      !can(defaults) ||
                      (!hidden.length &&
                        Object.entries(defaults).every(
                          ([key, value]) => node.attrs[key] === value,
                        )),
                    onSelect: () => {
                      if (!can(defaults)) return;
                      change(defaults);
                      setHidden([]);
                    },
                  },
                ],
              },
            ]}
          />
        </div>
        <div class="npe-tag-cloud-settings__fields">
          {items
            .filter((item) => !hidden.includes(item.id))
            .map((item) => (
              <div key={item.id}>{item.content}</div>
            ))}
        </div>
      </section>}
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
      />
    </>
  );
}
