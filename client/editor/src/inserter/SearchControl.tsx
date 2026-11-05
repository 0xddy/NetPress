/**
 * 插入器里的搜索框（照 WordPress 的 SearchControl）：40 高、1px 灰描边、圆角 2，左边一个放大镜（WP 把它水平翻过来画），
 * 输入了字右边出「重置搜索」×；聚焦时描边换主题色、外加半像素主题色环。
 * 默认有字时按 Esc 先清空；全局插入器可把 Esc 直接交给外层关闭。
 */
import type { Ref } from "preact";
import { useId } from "preact/hooks";
import { __, WpIcon } from "@netpress/editor-sdk";
import { Button } from "../app/components/Button";

export interface SearchControlProps {
  readonly value: string;
  readonly onChange: (value: string) => void;
  /** 读屏用的名字（WP 是「搜索」，媒体面板是「搜索图片」）。 */
  readonly label: string;
  readonly placeholder?: string | undefined;
  readonly inputRef?: Ref<HTMLInputElement> | undefined;
  /** 非空搜索按 Escape 时先清空；全局插入器交由次栏关闭。 */
  readonly clearOnEscape?: boolean | undefined;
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
  clearOnEscape = true,
  onKeyDown,
  class: className,
}: SearchControlProps) {
  const id = useId();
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
          {...(inputRef ? { ref: inputRef } : {})}
          id={id}
          type="search"
          class="npe-ins-search__input"
          placeholder={placeholder ?? label}
          autoComplete="off"
          value={value}
          onInput={(event) => onChange((event.target as HTMLInputElement).value)}
          onKeyDown={(event) => {
            if (clearOnEscape && event.key === "Escape" && value !== "") {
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
              label={__("SearchControl.ResetSearch")}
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
