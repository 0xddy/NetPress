/** 专用字段按原生条件展示，绑定和只读由同一命令实时复核。 */
import { __ } from "@netpress/editor-sdk";
import { useRef } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { bindingsOf } from "../bindings/service";
import { finiteAttrs, finiteDefaultTab, finiteTabParent } from "../canvas/finite";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { CheckboxControl } from "../app/sidebar/controls/controls";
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

/** 默认标签页属于当前面板的设置；取消勾选及两种重置都恢复第一个面板。 */
function DefaultTabSettings({ store, node }: Props) {
  const view = store.canvas.view;
  const heading = useRef<HTMLDivElement>(null);
  const parent = finiteTabParent(view.state, node.attrs.id);
  if (!parent) return null;
  const selected = (parent.root.attrs.activeTabIndex ?? 0) === parent.index;
  const changed = selected && parent.index !== 0;
  const can = (checked: boolean) => finiteDefaultTab(node.attrs.id, checked)(view.state, undefined, view);
  const change = (checked: boolean) => finiteDefaultTab(node.attrs.id, checked)(view.state, view.dispatch, view);
  const reset = () => { change(false); heading.current?.querySelector<HTMLButtonElement>("button")?.focus(); };
  return <section class="npe-finite-settings" aria-label={__("Finite.Settings")}>
    <div class="npe-finite-settings__heading" ref={heading}>
      <h2>{__("Finite.Settings")}</h2>
      <DropdownMenu icon="more-vertical" label={__("GallerySettings.Options")} toggleProps={{ size: "small" }} groups={[
        { label: __("Finite.Settings"), items: [{ id: "default-tab", label: __("Finite.DefaultTab"), checked: changed ? undefined : true,
          shortcut: changed ? __("Common.Reset") : undefined, disabled: !changed || !can(false), accessibleWhenDisabled: true, onSelect: reset }] },
        { items: [{ id: "reset-all", label: __("GallerySettings.ResetAll"), disabled: (parent.root.attrs.activeTabIndex ?? 0) === 0 || !can(false), onSelect: reset }] },
      ]} />
    </div>
    <CheckboxControl label={__("Finite.DefaultTab")} checked={selected} disabled={!can(!selected)} onChange={change} />
  </section>;
}

export function FiniteSettingsPanel({ store, node, prefix }: Props) {
  const view = store.canvas.view;
  const name = node.type.name;
  const binding = bindingsOf(node);
  const change = (key: string, value: unknown) => finiteAttrs(node.attrs.id, { [key]: value })(view.state, view.dispatch, view);
  const disabled = (key: string) => !finiteAttrs(node.attrs.id, { [key]: node.attrs[key] })(view.state, undefined, view);
  const toggle = (key: string, label: string) => <ToggleControl id={`${prefix}-${key}`} label={label} value={node.attrs[key] === true} disabled={disabled(key)} onChange={value => change(key, value)} />;
  const text = (key: string, label: string) => <TextControl id={`${prefix}-${key}`} label={label} value={String(node.attrs[key] ?? "")} disabled={disabled(key)} onChange={value => change(key, value)} />;
  if (name === "core_tab_panel") return <DefaultTabSettings store={store} node={node} prefix={prefix} />;
  if (!["core_details", "core_accordion", "core_accordion_item", "core_tab_list"].includes(name)) return null;
  return <Box title={__("Finite.Settings")} sidebar>
    {name === "core_details" && toggle("showContent", __("Finite.OpenByDefault"))}
    {name === "core_accordion_item" && toggle("openByDefault", __("Finite.OpenByDefault"))}
    {name === "core_tab_list" && text("ariaLabel", __("Finite.Label"))}
    {name === "core_accordion" && <>
      {toggle("autoclose", __("Finite.Autoclose"))}
      {toggle("showIcon", __("Finite.ShowIcon"))}
      {node.attrs.showIcon !== false && <SelectControl id={`${prefix}-icon`} label={__("Finite.IconPosition")} value={node.attrs.iconPosition ?? "right"} disabled={disabled("iconPosition")} options={[{ value: "left", label: __("Finite.Left") }, { value: "right", label: __("Finite.Right") }]} onChange={value => change("iconPosition", value)} />}
      {!binding.headingLevel && <SelectControl id={`${prefix}-level`} label={__("Finite.HeadingLevel")} value={String(node.attrs.headingLevel ?? 3)} disabled={disabled("headingLevel")} options={(Array.isArray(node.attrs.levelOptions) && node.attrs.levelOptions.length ? node.attrs.levelOptions : [1, 2, 3, 4, 5, 6]).map((value: number) => ({ value: String(value), label: `H${value}` }))} onChange={value => change("headingLevel", Number(value))} />}
    </>}
  </Box>;
}
