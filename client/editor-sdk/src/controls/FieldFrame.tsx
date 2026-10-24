/**
 * 控件外壳（E5 的 np-field）：标签 + 控件 + 帮助 + 错误行。各控件共用，自己不管值。
 * 帮助与错误的元素 id 由 helpId / errorId 推出来，控件用 describedBy 挂到 aria-describedby 上。
 */
import type { ComponentChildren } from "preact";

/** 帮助文字的元素 id。 */
export function helpId(id: string): string {
  return `${id}-help`;
}

/** 错误行的元素 id。 */
export function errorId(id: string): string {
  return `${id}-error`;
}

/** 控件的 aria-describedby：有帮助指帮助，有错误再加错误；都没有给 undefined。 */
export function describedBy(
  id: string,
  help: string | undefined,
  error?: string | null | undefined,
): string | undefined {
  const parts: string[] = [];
  if (help !== undefined && help.length > 0) parts.push(helpId(id));
  if (error !== null && error !== undefined && error.length > 0) parts.push(errorId(id));
  return parts.length > 0 ? parts.join(" ") : undefined;
}

export interface FieldFrameProps {
  readonly id: string;
  /** 标签文字；不给（开关自己带文字）就不画 np-label。 */
  readonly label?: string | undefined;
  /** 标签是否指向 id 这个表单元素；false 画成 span（一组单选、选择器这类没有单个元素可指）。 */
  readonly htmlFor?: boolean | undefined;
  readonly help?: string | undefined;
  /** 校验没过时的一句话；给了就画 np-field-error。 */
  readonly error?: string | null | undefined;
  readonly children?: ComponentChildren;
}

/** 一个字段的外壳。 */
export function FieldFrame(props: FieldFrameProps) {
  const hasLabel = props.label !== undefined && props.label.length > 0;
  const hasHelp = props.help !== undefined && props.help.length > 0;
  const hasError = props.error !== null && props.error !== undefined && props.error.length > 0;

  return (
    <div class="np-field">
      {hasLabel &&
        (props.htmlFor === false ? (
          <span class="np-label">{props.label}</span>
        ) : (
          <label class="np-label" for={props.id}>
            {props.label}
          </label>
        ))}
      {props.children}
      {hasHelp && (
        <span class="np-help" id={helpId(props.id)}>
          {props.help}
        </span>
      )}
      {hasError && (
        <div class="np-field-error" id={errorId(props.id)} role="alert">
          {props.error}
        </div>
      )}
    </div>
  );
}
