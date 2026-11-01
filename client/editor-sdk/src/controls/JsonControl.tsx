/**
 * JSON 控件：array / object 属性按文本编辑。等宽字体，失焦或停 400ms 后解析；
 * 解析不了只显示错误，不提交（区块里留着上一个能解析的值）。
 */
import { useEffect, useRef, useState } from "preact/hooks";
import { __ } from "../i18n.js";
import { describedBy, FieldFrame } from "./FieldFrame.js";
import type { JsonControlProps } from "./types.js";

/** 停多久解析一次。 */
const DELAY = 400;

/** 值变文本。 */
function write(value: unknown): string {
  if (value === undefined) return "";
  try {
    return JSON.stringify(value, null, 2) ?? "";
  } catch {
    return "";
  }
}

/** JSON 控件。 */
export function JsonControl(props: JsonControlProps) {
  const [draft, setDraft] = useState(() => write(props.value));
  const [bad, setBad] = useState(false);
  const timer = useRef(0);
  const mine = useRef<string | null>(null);

  // 外面换了值就跟上；自己刚提交的那次文本不覆盖（不然缩进会被重排）
  useEffect(() => {
    const text = write(props.value);
    if (mine.current !== null && mine.current === text) return;
    mine.current = null;
    setDraft(text);
    setBad(false);
  }, [props.value]);

  useEffect(() => () => window.clearTimeout(timer.current), []);

  const commit = (text: string) => {
    window.clearTimeout(timer.current);
    if (text.trim().length === 0) {
      setBad(true);
      return;
    }
    try {
      const value = JSON.parse(text) as unknown;
      setBad(false);
      mine.current = write(value);
      props.onChange(value);
    } catch {
      setBad(true);
    }
  };

  const error = bad ? __("JsonControl.InvalidJSON") : null;

  return (
    <FieldFrame id={props.id} label={props.label} help={props.help} error={error}>
      <textarea
        class="np-textarea npe-json"
        id={props.id}
        value={draft}
        rows={6}
        spellcheck={false}
        disabled={props.disabled === true}
        aria-invalid={bad ? "true" : undefined}
        aria-describedby={describedBy(props.id, props.help, error)}
        onInput={(event) => {
          const text = event.currentTarget.value;
          setDraft(text);
          setBad(false);
          window.clearTimeout(timer.current);
          timer.current = window.setTimeout(() => commit(text), DELAY);
        }}
        onBlur={(event) => commit(event.currentTarget.value)}
      />
    </FieldFrame>
  );
}
