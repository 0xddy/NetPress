/**
 * 插入器里的搜索框（照 WordPress 的 SearchControl）：40 高、1px 灰描边、圆角 2，左边一个放大镜（WP 把它水平翻过来画），
 * 输入了字右边出「重置搜索」×；聚焦时描边换主题色、外加半像素主题色环。
 * 有字时按 Esc 先清空（不往外冒，次栏 / 弹出层不跟着关）；空的再按 Esc 才交给外面关。
 * 值不当受控属性写回 DOM：快速连打非 ASCII 字符时，上一次渲染写回的旧值会把光标拨到开头、字序颠倒；
 * 只在外面改了值（清空、重置）而 DOM 不一致时才写回。
 */
import type { Ref } from "preact";
import { useId, useLayoutEffect, useRef } from "preact/hooks";
import { WpIcon } from "@netpress/editor-sdk";
import { Button } from "../app/components/Button";

export interface SearchControlProps {
  readonly value: string;
  readonly onChange: (value: string) => void;
  /** 读屏用的名字（WP 是「搜索」，媒体面板是「搜索图片」）。 */
  readonly label: string;
  readonly placeholder?: string | undefined;
  readonly inputRef?: Ref<HTMLInputElement> | undefined;
  /** 方向键之类（↓ 进结果）。 */
  readonly onKeyDown?: ((event: KeyboardEvent) => void) | undefined;
  readonly class?: string | undefined;
}

/** 搜索框。 */
export function SearchControl({
  value,
  onChange,
  label,
  placeholder,
  inputRef,
  onKeyDown,
  class: className,
}: SearchControlProps) {
  const id = useId();
  const own = useRef<HTMLInputElement | null>(null);
  const setRef = (element: HTMLInputElement | null) => {
    own.current = element;
    if (typeof inputRef === "function") inputRef(element);
    else if (inputRef) inputRef.current = element;
  };
  useLayoutEffect(() => {
    const element = own.current;
    if (element && element.value !== value) element.value = value;
  }, [value]);
  const clear = (event: Event) => {
    onChange("");
    const box = (event.currentTarget as HTMLElement).closest(".npe-ins-search");
    box?.querySelector<HTMLInputElement>("input")?.focus();
  };
  return (
    <div class={`npe-ins-search ${value !== "" ? "has-value" : ""} ${className ?? ""}`}>
      <label class="npe-ins-search__label" for={id}>
        {label}
      </label>
      <div class="npe-ins-search__box">
        <span class="npe-ins-search__icon" aria-hidden="true">
          <WpIcon name="search" />
        </span>
        <input
          ref={setRef}
          id={id}
          type="search"
          class="npe-ins-search__input"
          placeholder={placeholder ?? label}
          autoComplete="off"
          onInput={(event) => onChange((event.target as HTMLInputElement).value)}
          onKeyDown={(event) => {
            if (event.key === "Escape" && value !== "") {
              event.preventDefault();
              event.stopPropagation();
              onChange("");
              return;
            }
            onKeyDown?.(event);
          }}
        />
        {value !== "" && (
          <span class="npe-ins-search__suffix">
            <Button
              size="small"
              icon="close-small"
              label="重置搜索"
              showTooltip={false}
              class="npe-ins-search__reset"
              onClick={clear}
            />
          </span>
        )}
      </div>
    </div>
  );
}
