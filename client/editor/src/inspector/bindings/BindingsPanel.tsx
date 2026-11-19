/** 属性绑定面板：保留原值和未知绑定，仅用户操作时派发绑定命令。 */
import { __, sprintf, WpIcon, type BlockBinding } from "@netpress/editor-sdk";
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { DropdownMenu, MenuContent } from "../../app/components/DropdownMenu";
import { place, Popover, type Placement } from "../../app/components/Popover";
import {
  bindingAttributeLabel as attributeLabel,
  bindingMatches,
  panelBindingsOf,
  loadBindingSources,
  setBinding,
  type BindingField,
  type BindingSource,
} from "../../bindings/service";
import type { BlockTarget } from "../../canvas/blocks";
import type { BlockDefinition } from "../../schema/definitions";
import type { EditorStore } from "../../ui/store";
import "./bindings.css";

interface BindingsPanelProps {
  readonly store: EditorStore;
  readonly target: BlockTarget;
  readonly definition: BlockDefinition;
}

/** 参数是通用 JSON 对象，比较时忽略对象键的插入顺序，保留数组顺序。 */
function bindingKey(binding: BlockBinding): string {
  return JSON.stringify([binding.source, binding.args], (_key, value: unknown) => {
    if (value === null || typeof value !== "object" || Array.isArray(value)) return value;
    const record = value as Record<string, unknown>;
    return Object.fromEntries(
      Object.keys(record)
        .sort()
        .map((key) => [key, record[key]]),
    );
  });
}

function fieldBinding(source: BindingSource, field: BindingField): BlockBinding {
  return { source: source.name, ...(field.args === undefined ? {} : { args: field.args }) };
}

/** 富文本只取离线 DOM 的文本，不将字段内容插进界面 DOM。 */
function previewText(field: BindingField): string {
  if (field.value === null || field.value === undefined) return "";
  if (field.type === "richtext")
    return new DOMParser().parseFromString(String(field.value), "text/html").body.textContent ?? "";
  return typeof field.value === "object" ? JSON.stringify(field.value) : String(field.value);
}

/** 一级菜单沿用现有菜单的方向键规则；二级菜单使用 MenuContent。 */
function navigateMenu(event: KeyboardEvent) {
  const menu = event.currentTarget as HTMLElement;
  const items = [...menu.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')];
  const index = items.indexOf(document.activeElement as HTMLButtonElement);
  let next = -1;
  if (event.key === "ArrowDown") next = (index + 1) % items.length;
  else if (event.key === "ArrowUp") next = (index - 1 + items.length) % items.length;
  else if (event.key === "Home") next = 0;
  else if (event.key === "End") next = items.length - 1;
  if (next < 0) return;
  event.preventDefault();
  items[next]?.focus();
}

/** 二级菜单留在父弹层 DOM 内，使点击字段不会被父层当作外部点击。 */
function FieldsMenu({
  source,
  anchor,
  binding,
  onChange,
  onClose,
  onDismiss,
  placement,
}: {
  readonly placement: Placement;
  readonly source: BindingSource;
  readonly anchor: HTMLButtonElement;
  readonly binding: BlockBinding | undefined;
  readonly onChange: (binding: BlockBinding | null) => void;
  readonly onClose: () => void;
  readonly onDismiss: () => void;
}) {
  const box = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const element = box.current!;
    const update = () => {
      const bounds = element.getBoundingClientRect();
      const parent = element.offsetParent as HTMLElement | null;
      const origin = parent?.getBoundingClientRect();
      const position = place(anchor.getBoundingClientRect(), bounds, placement, 8);
      element.style.left = `${position.left - (origin?.left ?? 0)}px`;
      element.style.top = `${position.top - (origin?.top ?? 0)}px`;
    };
    update();
    element.querySelector<HTMLButtonElement>("button")?.focus();
    const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(update);
    observer?.observe(element);
    window.addEventListener("resize", update);
    window.addEventListener("scroll", update, true);
    return () => {
      observer?.disconnect();
      window.removeEventListener("resize", update);
      window.removeEventListener("scroll", update, true);
    };
  }, [anchor, placement]);
  return (
    <div
      class="npe-bindings__submenu"
      ref={box}
      onKeyDown={(event) => {
        // Esc 关闭整层并回到属性行；左方向键仍保留返回来源的可访问路径。
        if (event.key === "Escape") {
          event.preventDefault();
          onDismiss();
        } else if (event.key === "ArrowLeft") {
          event.preventDefault();
          onClose();
          anchor.focus();
        }
        if (event.key !== "Tab") event.stopPropagation();
      }}
    >
      <MenuContent
        groups={[
          {
            items: source.fields.map((field) => {
              const next = fieldBinding(source, field);
              const checked = !!binding && bindingKey(binding) === bindingKey(next);
              return {
                id: bindingKey(next),
                label: field.label,
                info: previewText(field),
                checked,
                closeOnSelect: false,
                onSelect: () => onChange(checked ? null : next),
              };
            }),
          },
        ]}
        onClose={onClose}
      />
    </div>
  );
}

function AttributeRow({
  attribute,
  binding,
  sources,
  compatible,
  onChange,
}: {
  readonly attribute: string;
  readonly binding: BlockBinding | undefined;
  readonly sources: readonly BindingSource[];
  readonly compatible: readonly BindingSource[];
  readonly onChange: (binding: BlockBinding | null) => void;
}) {
  const [mobile, setMobile] = useState(window.innerWidth < 782);
  useLayoutEffect(() => {
    const resize = () => setMobile(window.innerWidth < 782);
    window.addEventListener("resize", resize);
    return () => window.removeEventListener("resize", resize);
  }, []);
  const placement = mobile ? "bottom-start" : "left-start";
  const trigger = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  const [submenu, setSubmenu] = useState<{ name: string; anchor: HTMLButtonElement } | null>(null);
  const source = sources.find((item) => item.name === binding?.source);
  const field = source?.fields.find(
    (item) => binding && bindingKey(fieldBinding(source, item)) === bindingKey(binding),
  );
  const activeSource = compatible.find((item) => item.name === submenu?.name);
  let label =
    compatible.length > 0
      ? __("BindingsPanel.NotConnected")
      : __("BindingsPanel.NoSourcesAvailable");
  if (binding)
    label = source ? field?.label || source.label : __("BindingsPanel.SourceNotRegistered");
  const close = () => {
    setOpen(false);
    setSubmenu(null);
  };
  return (
    <>
      <button
        type="button"
        class="npe-bindings__row"
        ref={trigger}
        aria-haspopup="menu"
        aria-expanded={open}
        disabled={compatible.length === 0}
        onClick={() => (open ? close() : setOpen(true))}
      >
        <span>{attribute}</span>
        <span class={`npe-bindings__value${binding && !source ? " is-invalid" : ""}`}>{label}</span>
      </button>
      {open && compatible.length > 0 && (
        <Popover
          anchor={trigger.current}
          placement={placement}
          offset={mobile ? 8 : 36}
          width={160}
          class="npe-bindings__popover"
          onClose={close}
          label={attribute}
        >
          <div
            onKeyDown={(event) => {
              if (event.key === "Tab") {
                close();
                trigger.current?.focus();
              }
            }}
          >
            <div
              class="npe-bindings__sources"
              role="menu"
              aria-label={attribute}
              onKeyDown={navigateMenu}
            >
              {compatible.map((item) => (
                <button
                  key={item.name}
                  type="button"
                  class="npe-bindings__source"
                  role="menuitem"
                  tabIndex={-1}
                  aria-haspopup="menu"
                  aria-expanded={submenu?.name === item.name}
                  onMouseEnter={(event) => {
                    if (submenu?.name !== item.name) setSubmenu(null);
                    event.currentTarget.focus();
                  }}
                  onKeyDown={(event) => {
                    if (event.key !== "ArrowRight") return;
                    event.preventDefault();
                    setSubmenu({ name: item.name, anchor: event.currentTarget });
                  }}
                  onClick={(event) => setSubmenu({ name: item.name, anchor: event.currentTarget })}
                >
                  <span>{item.label}</span>
                  <WpIcon name="chevron-right" size={24} />
                </button>
              ))}
            </div>
            {activeSource && submenu && (
              <FieldsMenu
                key={submenu.name}
                placement={placement}
                source={activeSource}
                anchor={submenu.anchor}
                binding={binding}
                onChange={onChange}
                onClose={() => setSubmenu(null)}
                onDismiss={() => {
                  close();
                  trigger.current?.focus();
                }}
              />
            )}
          </div>
        </Popover>
      )}
    </>
  );
}

/** 切换稳定 ID 时重建本次面板的可见项、菜单和请求。 */
export function BindingsPanel(props: BindingsPanelProps) {
  return <BindingsSession key={String(props.target.node.attrs.id)} {...props} />;
}

function BindingsSession({ store, target, definition }: BindingsPanelProps) {
  const id = String(target.node.attrs.id);
  const heading = useId();
  const [sources, setSources] = useState<readonly BindingSource[]>([]);
  const [shown, setShown] = useState<readonly string[]>([]);
  const latestTarget = useRef(target);
  latestTarget.current = target;
  const preview = store.canvas.plugins?.preview;
  const bindings = panelBindingsOf(target.node, definition);
  const bindable = Object.keys(definition.attributes).filter(
    (name) => definition.attributes[name]?.bindable,
  );
  const attributes = [...new Set([...bindable, ...Object.keys(bindings)])];
  const eligible = attributes.length > 0;

  useLayoutEffect(() => {
    if (!eligible) return;
    let controller: AbortController | undefined;
    const refresh = () => {
      controller?.abort();
      const request = new AbortController();
      controller = request;
      void loadBindingSources(store, latestTarget.current, request.signal).then(
        (items) => {
          if (!request.signal.aborted) setSources(items);
        },
        () => {
          if (!request.signal.aborted) setSources([]);
        },
      );
    };
    refresh();
    const unsubscribe = preview?.subscribe?.(refresh);
    return () => {
      controller?.abort();
      unsubscribe?.();
    };
  }, [store, store.context, preview, definition, eligible]);

  const compatible = (attribute: string) => {
    const schema = definition.attributes[attribute];
    if (!schema?.bindable) return [];
    return sources
      .map((source) => ({
        ...source,
        fields: source.fields.filter((field) => bindingMatches(schema, field)),
      }))
      .filter((source) => source.fields.length > 0);
  };
  if (!Object.keys(bindings).length && !bindable.some((name) => compatible(name).length > 0))
    return null;
  const visible = (attribute: string) => !!bindings[attribute] || shown.includes(attribute);
  const change = (attribute: string | null, binding: BlockBinding | null) => {
    const { view } = store.canvas;
    if (
      setBinding(
        id,
        attribute,
        binding,
        attribute === null ? undefined : attributeLabel(definition.name, attribute),
      )(view.state, view.dispatch)
    )
      view.dispatch(closeHistory(view.state.tr));
  };
  return (
    <section class="npe-bindings" aria-labelledby={heading}>
      <div class="npe-bindings__heading">
        <h2 id={heading}>{__("BindingsPanel.Attributes")}</h2>
        <DropdownMenu
          icon="more-vertical"
          label={__("BindingsPanel.AttributesOptions")}
          toggleProps={{ size: "small" }}
          groups={[
            {
              label: __("BindingsPanel.Attributes"),
              items: attributes.map((attribute) => ({
                id: attribute,
                label: attributeLabel(definition.name, attribute),
                ariaLabel: visible(attribute)
                  ? sprintf(
                      __("BindingsPanel.HideAndReset"),
                      attributeLabel(definition.name, attribute),
                    )
                  : sprintf(__("BindingsPanel.Show"), attributeLabel(definition.name, attribute)),
                checked: visible(attribute),
                closeOnSelect: false,
                onSelect: () => {
                  if (visible(attribute)) {
                    setShown((items) => items.filter((name) => name !== attribute));
                    if (bindings[attribute]) change(attribute, null);
                  } else setShown((items) => [...items, attribute]);
                },
              })),
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("BindingsPanel.ResetAll"),
                  onSelect: () => {
                    setShown([]);
                    if (Object.keys(bindings).length > 0) change(null, null);
                  },
                },
              ],
            },
          ]}
        />
      </div>
      {attributes.some(visible) && (
        <div class="npe-bindings__list">
          {attributes.filter(visible).map((attribute) => (
            <AttributeRow
              key={attribute}
              attribute={attributeLabel(definition.name, attribute)}
              binding={bindings[attribute]}
              sources={sources}
              compatible={compatible(attribute)}
              onChange={(binding) => {
                // 字段菜单内反选后仍可立即改选；只有选项菜单的隐藏/重置操作会收起属性行。
                setShown((items) => (items.includes(attribute) ? items : [...items, attribute]));
                change(attribute, binding);
              }}
            />
          ))}
        </div>
      )}
      {attributes.some(visible) ? (
        <p class="npe-bindings__help">
          {__("BindingsPanel.AttributesConnectedToCustomFieldsOrOtherDynamicData")}
        </p>
      ) : (
        <div class="npe-bindings__empty">{__("QueryPanel.AllOptionsAreCurrentlyHidden")}</div>
      )}
    </section>
  );
}
