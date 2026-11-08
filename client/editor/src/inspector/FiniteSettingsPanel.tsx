/** 专用字段按原生条件展示，绑定和只读由同一命令实时复核。 */
import { __ } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useRef } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { finiteAttrs, finiteDefaultTab, finiteTabParent } from "../canvas/finite";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { CheckboxControl } from "../app/sidebar/controls/controls";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { SelectControl, TextControl, ToggleControl } from "./controls";
import { Box } from "./supports";
import "./FiniteSettingsPanel.css";

interface Props { readonly store: EditorStore; readonly node: Node; readonly prefix: string }

/** 原生名称属性位于高级面板，和正文摘要独立保存。 */
export function FiniteDetailsName({ store, node, prefix }: Props) {
  const view = store.canvas.view;
  const command = finiteAttrs(node.attrs.id, { name: node.attrs.name });
  return <TextControl id={`${prefix}-name`} label={__("Finite.Name")} value={String(node.attrs.name ?? "")}
    help={__("Finite.NameHelp")} disabled={!command(view.state, undefined, view)}
    onChange={value => finiteAttrs(node.attrs.id, { name: value })(view.state, view.dispatch, view)} />;
}

interface ResetOption {
  readonly id: string;
  readonly label: string;
  readonly changed: boolean;
  readonly canReset: boolean;
}

function SettingsWithReset({ options, canResetAll, reset, children }: {
  readonly options: readonly ResetOption[];
  readonly canResetAll: boolean;
  readonly reset: (id?: string) => void;
  readonly children: ComponentChildren;
}) {
  const heading = useRef<HTMLDivElement>(null);
  const resetAndFocus = (id?: string) => {
    reset(id);
    heading.current?.querySelector<HTMLButtonElement>("button")?.focus();
  };
  return <section class="npe-finite-settings" aria-label={__("Finite.Settings")}>
    <div class="npe-finite-settings__heading" ref={heading}>
      <h2>{__("Finite.Settings")}</h2>
      <DropdownMenu icon="more-vertical" label={__("GallerySettings.Options")} toggleProps={{ size: "small" }} groups={[
        { label: __("Finite.Settings"), items: options.map(option => ({
          id: option.id, label: option.label, checked: option.changed ? undefined : true,
          shortcut: option.changed ? __("Common.Reset") : undefined, disabled: !option.canReset,
          accessibleWhenDisabled: true, onSelect: () => resetAndFocus(option.id),
        })) },
        { items: [{ id: "reset-all", label: __("GallerySettings.ResetAll"), disabled: !canResetAll, onSelect: () => resetAndFocus() }] },
      ]} />
    </div>
    {children}
  </section>;
}

/** 默认标签页属于当前面板的设置；取消勾选及两种重置都恢复第一个面板。 */
function DefaultTabSettings({ store, node }: Props) {
  const view = store.canvas.view;
  const parent = finiteTabParent(view.state, node.attrs.id);
  if (!parent) return null;
  const selected = (parent.root.attrs.activeTabIndex ?? 0) === parent.index;
  const changed = selected && parent.index !== 0;
  const can = (checked: boolean) => finiteDefaultTab(node.attrs.id, checked)(view.state, undefined, view);
  const change = (checked: boolean) => finiteDefaultTab(node.attrs.id, checked)(view.state, view.dispatch, view);
  return <SettingsWithReset
    options={[{ id: "default-tab", label: __("Finite.DefaultTab"), changed, canReset: changed && can(false) }]}
    canResetAll={(parent.root.attrs.activeTabIndex ?? 0) !== 0 && can(false)} reset={() => change(false)}>
    <CheckboxControl label={__("Finite.DefaultTab")} checked={selected} disabled={!can(!selected)} onChange={change} />
  </SettingsWithReset>;
}

interface FiniteSetting {
  readonly key: string;
  readonly label: string;
  readonly fallback: boolean | string;
}

function ResettableFiniteSettings({ store, node, prefix }: Props) {
  const view = store.canvas.view;
  const id: string = node.attrs.id;
  const settings: readonly FiniteSetting[] = node.type.name === "core_details"
    ? [{ key: "showContent", label: __("Finite.OpenByDefault"), fallback: false }]
    : [
      { key: "autoclose", label: __("Finite.Autoclose"), fallback: false },
      { key: "showIcon", label: __("Finite.ShowIcon"), fallback: true },
      { key: "iconPosition", label: __("Finite.IconPosition"), fallback: "right" },
    ];
  const visible = settings.filter(field => field.key !== "iconPosition" || node.attrs.showIcon !== false);
  const changed = (current: Node, field: FiniteSetting) => (current.attrs[field.key] ?? field.fallback) !== field.fallback;
  const can = (field: FiniteSetting) => finiteAttrs(id, { [field.key]: field.fallback })(view.state, undefined, view);
  const change = (patch: Record<string, unknown>) => finiteAttrs(id, patch)(view.state, view.dispatch, view);
  const reset = (key?: string) => {
    const current = findById(view.state.doc, id)?.node;
    if (!current || current.type !== node.type) return;
    // 全部复位只收集此刻仍可编辑的变化，并在一次事务中写入。
    const patch = Object.fromEntries(settings
      .filter(field => (key === undefined || field.key === key) && changed(current, field) && can(field))
      .map(field => [field.key, field.fallback]));
    if (Object.keys(patch).length) change(patch);
  };
  return <SettingsWithReset
    options={visible.map(field => ({ id: field.key, label: field.label, changed: changed(node, field), canReset: changed(node, field) && can(field) }))}
    canResetAll={settings.some(field => changed(node, field) && can(field))} reset={reset}>
    {visible.map(field => typeof field.fallback === "boolean"
      ? <ToggleControl key={field.key} id={`${prefix}-${field.key}`} label={field.label}
        value={(node.attrs[field.key] ?? field.fallback) === true} disabled={!can(field)} onChange={value => change({ [field.key]: value })} />
      : <SelectControl key={field.key} id={`${prefix}-icon`} label={field.label}
        value={node.attrs[field.key] ?? field.fallback} disabled={!can(field)}
        options={[{ value: "left", label: __("Finite.Left") }, { value: "right", label: __("Finite.Right") }]}
        onChange={value => change({ [field.key]: value })} />)}
  </SettingsWithReset>;
}

export function FiniteSettingsPanel({ store, node, prefix }: Props) {
  const view = store.canvas.view;
  const name = node.type.name;
  const change = (key: string, value: unknown) => finiteAttrs(node.attrs.id, { [key]: value })(view.state, view.dispatch, view);
  const disabled = (key: string) => !finiteAttrs(node.attrs.id, { [key]: node.attrs[key] })(view.state, undefined, view);
  const toggle = (key: string, label: string) => <ToggleControl id={`${prefix}-${key}`} label={label} value={node.attrs[key] === true} disabled={disabled(key)} onChange={value => change(key, value)} />;
  const text = (key: string, label: string) => <TextControl id={`${prefix}-${key}`} label={label} value={String(node.attrs[key] ?? "")} disabled={disabled(key)} onChange={value => change(key, value)} />;
  if (name === "core_tab_panel") return <DefaultTabSettings store={store} node={node} prefix={prefix} />;
  if (name === "core_details" || name === "core_accordion") return <ResettableFiniteSettings store={store} node={node} prefix={prefix} />;
  if (name !== "core_accordion_item" && name !== "core_tab_list") return null;
  return <Box title={__("Finite.Settings")} sidebar>
    {name === "core_accordion_item" && toggle("openByDefault", __("Finite.OpenByDefault"))}
    {name === "core_tab_list" && text("ariaLabel", __("Finite.Label"))}
  </Box>;
}
