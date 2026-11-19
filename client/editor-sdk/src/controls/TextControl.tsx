/**
 * 文字控件：string / url 属性。单行是 np-input，multiline 是 np-textarea。
 * 边打边提交；有 pattern 且不匹配时只显示错误，不提交（上一个合法值留在区块里）。
 */
import { useEffect, useState } from "preact/hooks";
import { __ } from "../i18n.js";
import { describedBy, FieldFrame } from "./FieldFrame.js";
import type { TextControlProps } from "./types.js";

/** 文字控件。 */
export function TextControl(props: TextControlProps) {
  const [draft, setDraft] = useState(props.value);
  const [bad, setBad] = useState(false);

  // 外面换了值（撤销、换区块）就跟上；自己提交的那次值一样，这里是空跑
  useEffect(() => {
    setDraft(props.value);
    setBad(false);
  }, [props.value]);

  const error = bad ? __("TextControl.InvalidFormat") : null;
  const described = describedBy(props.id, props.help, error);

  const edit = (text: string) => {
    setDraft(text);
    if (props.pattern !== undefined && props.pattern.length > 0 && !match(props.pattern, text)) {
      setBad(true);
      return;
    }
    setBad(false);
    props.onChange(text);
  };

  const shared = {
    id: props.id,
    value: draft,
    placeholder: props.placeholder,
    maxLength: props.maxLength,
    disabled: props.disabled === true,
    "aria-invalid": bad ? ("true" as const) : undefined,
    "aria-describedby": described,
  };

  // type 分开写：Preact 11 的 input 属性按 type 分支，联合类型挑不出分支
  const field =
    props.multiline === true ? (
      <textarea
        class="np-textarea npe-ta"
        {...shared}
        onInput={(event) => edit(event.currentTarget.value)}
      />
    ) : props.type === "url" ? (
      <input
        class="np-input np-input--sm"
        type="url"
        {...shared}
        onInput={(event) => edit(event.currentTarget.value)}
      />
    ) : (
      <input
        class="np-input np-input--sm"
        type="text"
        {...shared}
        onInput={(event) => edit(event.currentTarget.value)}
      />
    );

  return (
    <FieldFrame id={props.id} label={props.label} help={props.help} error={error}>
      {field}
    </FieldFrame>
  );
}

/** 整串匹配 schema 的 pattern；空串放过（清空不算格式错）。 */
function match(pattern: string, text: string): boolean {
  if (text.length === 0) return true;
  try {
    return new RegExp(`^(?:${pattern})$`).test(text);
  } catch {
    // pattern 本身写坏了就不拦（区块定义的毛病不该堵住编辑）
    return true;
  }
}
