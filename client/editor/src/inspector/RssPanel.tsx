/** RSS 原生设置与独立链接关系；修改、重置各占一条历史。 */
import { __ } from "@netpress/editor-sdk";
import { useRef } from "preact/hooks";
import type { ComponentChildren } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { NumberControl, TextControl, ToggleControl } from "./controls";
import { SupportsPanels } from "./supports";
import "./RssPanel.css";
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
    <section class="npe-rss-settings" aria-label={title}>
      <div class="npe-rss-settings__heading" ref={heading}>
        <h2>{title}</h2>
        <DropdownMenu
          icon="more-vertical"
          label={__("GallerySettings.Options")}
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
      <div class="npe-rss-settings__fields">
        {items.map((item) => (
          <div key={item.label}>{item.content}</div>
        ))}
      </div>
    </section>
  );
}

export function RssPanel({
  store,
  node,
  definition,
  prefix,
  sidebar,
  editing,
  section,
  announce,
  beforeAdvanced,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly sidebar: boolean;
  readonly editing: boolean;
  readonly section?: "settings" | "styles" | undefined;
  readonly announce: (text: string) => void;
  readonly beforeAdvanced?: ComponentChildren;
}) {
  const attrs = node.attrs;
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
  const labels: Readonly<Record<string, string>> = {
    "Rss.Count": __("Rss.Count"),
    "Rss.DisplayAuthor": __("Rss.DisplayAuthor"),
    "Rss.DisplayDate": __("Rss.DisplayDate"),
    "Rss.DisplayExcerpt": __("Rss.DisplayExcerpt"),
    "Rss.ExcerptLength": __("Rss.ExcerptLength"),
    "Rss.Columns": __("Rss.Columns"),
    "Rss.OpenInNewTab": __("Rss.OpenInNewTab"),
  };
  const toggle = (key: string, label: string): Item => ({
    label: labels[label] ?? label,
    reset: { [key]: false },
    content: (
      <ToggleControl
        id={`${prefix}-${key}`}
        label={labels[label] ?? label}
        value={attrs[key] === true}
        disabled={!can({ [key]: false })}
        onChange={(value) => change({ [key]: value })}
      />
    ),
  });
  const defaults = {
    itemsToShow: 5,
    displayAuthor: false,
    displayDate: false,
    displayExcerpt: false,
    excerptLength: 55,
    columns: 2,
    openInNewTab: false,
  };
  const numeric = (
    key: string,
    label: string,
    min: number,
    max: number,
    fallback: number,
  ): Item => {
    const id = `${prefix}-${key}`;
    const title = labels[label] ?? label;
    const reset = { [key]: fallback };
    const value = typeof attrs[key] === "number" ? attrs[key] : fallback;
    const disabled = !can(reset);
    const update = (input: number | null) => {
      const next = input ?? fallback;
      if (Number.isInteger(next) && next >= min && next <= max) change({ [key]: next });
    };
    return {
      label: title,
      reset,
      content: (
        <div class="npe-rss-settings__number">
          <label class="np-label" for={`${id}-range`}>
            {title}
          </label>
          <input
            id={`${id}-range`}
            type="range"
            min={min}
            max={max}
            step={1}
            value={value}
            disabled={disabled}
            onInput={(event) => update(event.currentTarget.valueAsNumber)}
          />
          <NumberControl
            id={id}
            label={title}
            value={value}
            min={min}
            max={max}
            step={1}
            isShiftStepEnabled={false}
            disabled={disabled}
            onChange={update}
          />
        </div>
      ),
    };
  };
  const items = [
    numeric("itemsToShow", "Rss.Count", 1, 20, 5),
    toggle("displayAuthor", "Rss.DisplayAuthor"),
    toggle("displayDate", "Rss.DisplayDate"),
    toggle("displayExcerpt", "Rss.DisplayExcerpt"),
    ...(attrs.displayExcerpt ? [numeric("excerptLength", "Rss.ExcerptLength", 10, 100, 55)] : []),
    ...(attrs.blockLayout === "grid" ? [numeric("columns", "Rss.Columns", 2, 6, 2)] : []),
    toggle("openInNewTab", "Rss.OpenInNewTab"),
  ];
  return (
    <>
      {!editing && section !== "styles" && (
        <ToolsPanel
          title={__("Rss.Settings")}
          items={items}
          defaults={defaults}
          attrs={attrs}
          can={can}
          change={change}
        />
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
        beforeAdvanced={beforeAdvanced}
        advancedContent={
          !editing && section !== "styles" && (
            <TextControl
              id={`${prefix}-rel`}
              label={__("Rss.LinkRelation")}
              help={__("Rss.LinkRelationHelp")}
              value={String(attrs.rel ?? "")}
              disabled={!can({ rel: null })}
              onChange={(value) => {
                if (value.length <= 1024) change({ rel: value });
              }}
            />
          )
        }
        onChange={(name, value) => change({ [name]: value })}
        onChangeMany={change}
      />
    </>
  );
}
