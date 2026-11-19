/**
 * 下拉菜单（E3 的「变换为」「对齐」「更多」）：按钮 + np-dropdown。
 * 鼠标：点按钮开合，点外面关；键盘：↑↓ 走、Home / End、回车 / 空格选、Esc 关并回到按钮。
 * 按钮 mousedown 不抢画布焦点；菜单打开后焦点进第一项，选完或关掉后交回画布（onClose 里 view.focus()）。
 */
import { sprintf, __ } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Icon } from "./icon";
import { Kbd } from "./kbd";

/** 菜单项。 */
export interface MenuItem {
  readonly kind?: "item" | "sep" | "label";
  readonly id?: string;
  readonly label?: string;
  readonly icon?: string;
  readonly kbd?: string;
  /** 单选项（menuitemradio）：true / false 显示勾选态；undefined 是普通项。 */
  readonly checked?: boolean;
  readonly danger?: boolean;
  readonly disabled?: boolean;
  /** 右侧的小字说明。 */
  readonly hint?: string;
  readonly onSelect?: ((trigger?: HTMLElement, close?: () => void) => void) | undefined;
  readonly closeOnSelect?: boolean | undefined;
  readonly hasPopup?: "dialog" | undefined;
}

/** 分隔线。 */
export const SEPARATOR: MenuItem = { kind: "sep" };

/** 分组标题。 */
export function menuLabel(label: string): MenuItem {
  return { kind: "label", label };
}

/**
 * 按钮上写着当前值（「两栏均分」）时的无障碍名：要含看得见的那几个字，
 * 否则读屏念的名字和屏幕上的字对不上（axe 的 label-content-name-mismatch）。
 */
export function valueLabel(name: string, value: string | null | undefined): string {
  return value && value !== name ? sprintf(__("Announce.Label"), name, value) : name;
}

export interface DropMenuProps {
  /** 按钮的无障碍名（也是菜单的名）。 */
  readonly label: string;
  readonly items: readonly MenuItem[];
  /** 按钮内容；没有就画 icon。 */
  readonly children?: ComponentChildren;
  readonly icon?: string;
  readonly buttonClass?: string;
  readonly menuClass?: string;
  /** 菜单对齐到按钮的哪一边。 */
  readonly align?: "start" | "end";
  readonly disabled?: boolean;
  /** 关掉之后（把焦点交回画布）。 */
  readonly onClose?: () => void;
}

/** 下拉菜单。 */
export function DropMenu(props: DropMenuProps) {
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const menu = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);

  const close = (back: "button" | "canvas") => {
    setOpen(false);
    if (back === "button") button.current?.focus();
    else props.onClose?.();
  };

  useLayoutEffect(() => {
    if (!open) return;
    const first = menu.current?.querySelector<HTMLElement>(
      "[role^=menuitem]:not([aria-disabled=true])",
    );
    first?.focus();
    const onDown = (event: MouseEvent) => {
      if (event.target instanceof Element && event.target.closest(".npe-c-modal")) return;
      if (!root.current?.contains(event.target as Node)) close("canvas");
    };
    document.addEventListener("mousedown", onDown, true);
    return () => document.removeEventListener("mousedown", onDown, true);
    // close 每次渲染都是新函数，但只在 open 变化时需要重绑
  }, [open]);

  const onMenuKey = (event: KeyboardEvent) => {
    const items = Array.from(
      menu.current?.querySelectorAll<HTMLElement>("[role^=menuitem]:not([aria-disabled=true])") ??
        [],
    );
    const index = items.indexOf(document.activeElement as HTMLElement);
    const go = (i: number) => items[(i + items.length) % items.length]?.focus();
    switch (event.key) {
      case "ArrowDown":
        go(index + 1);
        break;
      case "ArrowUp":
        go(index - 1);
        break;
      case "Home":
        go(0);
        break;
      case "End":
        go(items.length - 1);
        break;
      case "Escape":
        close("button");
        break;
      case "Tab":
        close("canvas");
        return;
      default:
        return;
    }
    event.preventDefault();
    event.stopPropagation();
  };

  const select = (item: MenuItem, trigger: HTMLElement) => {
    if (item.disabled) return;
    if (item.closeOnSelect !== false) close("canvas");
    item.onSelect?.(trigger, () => close("canvas"));
  };

  return (
    <div class="npe-menu-host" ref={root}>
      <button
        ref={button}
        type="button"
        class={props.buttonClass ?? "np-icon-btn np-icon-btn--sm"}
        aria-label={props.label}
        title={props.children ? undefined : props.label}
        aria-haspopup="menu"
        aria-expanded={open}
        disabled={props.disabled}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => (open ? close("canvas") : setOpen(true))}
      >
        {props.children ?? <Icon name={props.icon ?? "more-v"} />}
      </button>
      {open && (
        <div
          ref={menu}
          class={`np-dropdown npe-menu ${props.align === "end" ? "npe-menu--end" : ""} ${props.menuClass ?? ""}`}
          role="menu"
          aria-label={props.label}
          onKeyDown={onMenuKey}
        >
          {props.items.map((item, i) => {
            if (item.kind === "sep") return <div class="np-dropdown__sep" key={`sep-${i}`} />;
            if (item.kind === "label")
              return (
                <div class="np-dropdown__label" key={`label-${i}`}>
                  {item.label}
                </div>
              );
            const radio = item.checked !== undefined;
            return (
              <button
                type="button"
                key={item.id ?? item.label ?? i}
                class={`np-dropdown__item ${item.danger ? "np-dropdown__item--danger" : ""}`}
                role={radio ? "menuitemradio" : "menuitem"}
                aria-checked={radio ? item.checked : undefined}
                aria-disabled={item.disabled ? true : undefined}
                aria-haspopup={item.hasPopup}
                tabIndex={-1}
                onMouseDown={(event) => event.preventDefault()}
                onClick={event => select(item, event.currentTarget)}
                onKeyDown={(event) => {
                  if (event.key === "Enter" || event.key === " ") {
                    event.preventDefault();
                    select(item, event.currentTarget);
                  }
                }}
              >
                {item.icon && <Icon name={item.icon} size={18} />}
                <span class="npe-menu__text">{item.label}</span>
                {item.kbd && <Kbd keys={item.kbd} />}
                {item.hint && <span class="np-dropdown__hint">{item.hint}</span>}
                {radio && item.checked && <Icon name="check" />}
              </button>
            );
          })}
        </div>
      )}
    </div>
  );
}
