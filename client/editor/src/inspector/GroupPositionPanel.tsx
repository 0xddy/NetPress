/** 分组的位置支持由主题开启；可选控件的显隐只保留在当前检查器会话。 */
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Popover } from "../app/components/Popover";
import { bindingsOf } from "../bindings/service";
import { blockTarget, definitionOf } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";
import type { ThemePalette } from "./controls/types";
import "./GroupPositionPanel.css";

export function GroupPositionPanel(props: {
  readonly store: EditorStore | undefined;
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly palette: ThemePalette;
  readonly prefix: string;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  if (
    !props.palette.supportsStickyPosition ||
    !props.definition.attributes.position?.values?.includes("sticky")
  )
    return null;
  return <PositionSession {...props} />;
}

/** 菜单、键盘选择和撤销共用当前属性值，不缓存已保存的位置值。 */
function PositionSession({
  store,
  node,
  prefix,
  onChange,
}: Parameters<typeof GroupPositionPanel>[0]) {
  const [visible, setVisible] = useState(false);
  const [open, setOpen] = useState(false);
  const anchor = useRef<HTMLButtonElement>(null);
  const list = useRef<HTMLDivElement>(null);
  const panel = useRef<HTMLElement>(null);
  const focusHeading = useRef(false);
  const value = node.attrs.position === "sticky" ? "sticky" : "default";
  const changed = value === "sticky";
  const shown = visible || changed;
  const disabled = !!bindingsOf(node).position || (store ? !store.canvas.view.editable : false);
  const id = `${prefix}-position`;
  const label = __("Group.Position");
  const target = store ? blockTarget(store.canvas.view.state) : null;
  const parent =
    store && target && target.node.attrs.id === node.attrs.id
      ? definitionOf(store.canvas.codec, target.parent.type)
      : undefined;
  const help =
    changed && parent ? sprintf(__("Group.PositionParentHelp"), parent.title) : undefined;
  const options = [
    { value: "default", label: __("Common.Default") },
    { value: "sticky", label: __("Group.PositionSticky"), hint: __("Group.PositionStickyHint") },
  ];
  const change = (next: string) => {
    if (!disabled && next !== value) {
      // 手动显示只作用于尚未设置的控件；设置后由属性决定显隐。
      setVisible(false);
      onChange({ position: next }, true);
    }
  };
  const reset = () => {
    if (disabled) return;
    setVisible(false);
    setOpen(false);
    change("default");
  };
  useLayoutEffect(() => {
    if (disabled) setOpen(false);
    else if (open) list.current?.querySelector<HTMLElement>('[aria-selected="true"]')?.focus();
    if (!shown && focusHeading.current) {
      panel.current?.querySelector<HTMLButtonElement>(".npe-position__heading button")?.focus();
      focusHeading.current = false;
    }
  }, [open, shown, disabled]);
  return (
    <section ref={panel} class="npe-position" aria-labelledby={`${id}-heading`}>
      <div class={`npe-position__heading${shown ? " has-control" : ""}`}>
        <h2 id={`${id}-heading`}>{label}</h2>
        <DropdownMenu
          icon={shown ? "more-vertical" : "plus"}
          label={__("Group.PositionOptions")}
          toggleProps={{ size: "small" }}
          groups={[
            {
              label,
              items: [
                {
                  id: "position",
                  label,
                  checked: shown,
                  disabled,
                  closeOnSelect: false,
                  ariaLabel: sprintf(
                    shown ? __("BindingsPanel.HideAndReset") : __("BindingsPanel.Show"),
                    label,
                  ),
                  onSelect: () => {
                    if (!disabled) {
                      if (shown) reset();
                      else setVisible(true);
                    }
                  },
                },
              ],
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("BindingsPanel.ResetAll"),
                  disabled: disabled || !shown,
                  closeOnSelect: false,
                  onSelect: reset,
                },
              ],
            },
          ]}
        />
      </div>
      {shown && (
        <>
          <button
            ref={anchor}
            id={id}
            type="button"
            class="npe-position__select"
            role="combobox"
            aria-label={label}
            aria-haspopup="listbox"
            aria-expanded={open && !disabled}
            disabled={disabled}
            aria-controls={open ? `${id}-list` : undefined}
            aria-describedby={help ? `${id}-help` : undefined}
            onClick={() => setOpen(!open)}
            onKeyDown={(event) => {
              if (event.key === "ArrowDown" || event.key === "ArrowUp") {
                event.preventDefault();
                setOpen(true);
              }
            }}
          >
            <span class={changed ? undefined : "npe-position__placeholder"}>
              {changed ? __("Group.PositionSticky") : __("MediaControl.Select")}
            </span>
            <WpIcon name="chevron-down" size={18} />
          </button>
          {help && (
            <p id={`${id}-help`} class="npe-position__help">
              {help}
            </p>
          )}
          {open && !disabled && (
            <Popover
              anchor={anchor.current}
              placement="bottom-start"
              focusOnMount={false}
              class="npe-position__popover"
              width={anchor.current?.offsetWidth}
              onClose={() => setOpen(false)}
            >
              <div
                ref={list}
                id={`${id}-list`}
                role="listbox"
                aria-label={label}
                onKeyDown={(event) => {
                  const buttons = [
                    ...event.currentTarget.querySelectorAll<HTMLButtonElement>("button"),
                  ];
                  const index = buttons.indexOf(document.activeElement as HTMLButtonElement);
                  let next = -1;
                  if (event.key === "ArrowDown") next = (index + 1) % buttons.length;
                  else if (event.key === "ArrowUp")
                    next = (index - 1 + buttons.length) % buttons.length;
                  else if (event.key === "Home") next = 0;
                  else if (event.key === "End") next = buttons.length - 1;
                  else if (event.key === "Tab") {
                    setOpen(false);
                    anchor.current?.focus();
                  }
                  if (next >= 0) {
                    event.preventDefault();
                    buttons[next]?.focus();
                  }
                }}
              >
                {options.map((option) => (
                  <button
                    key={option.value}
                    type="button"
                    role="option"
                    class="npe-position__option"
                    aria-selected={value === option.value}
                    aria-describedby={option.hint ? `${id}-${option.value}-hint` : undefined}
                    tabIndex={-1}
                    onClick={() => {
                      if (disabled) return;
                      const hidesControl = changed && option.value === "default";
                      focusHeading.current = hidesControl;
                      change(option.value);
                      setOpen(false);
                      if (!hidesControl) anchor.current?.focus();
                    }}
                  >
                    <span class="npe-position__check" aria-hidden="true">
                      {value === option.value && <WpIcon name="check" size={18} />}
                    </span>
                    <span class="npe-position__option-label">{option.label}</span>
                    {option.hint && (
                      <span
                        id={`${id}-${option.value}-hint`}
                        class="npe-position__hint"
                        aria-hidden="true"
                      >
                        {option.hint}
                      </span>
                    )}
                  </button>
                ))}
              </div>
            </Popover>
          )}
        </>
      )}
    </section>
  );
}
