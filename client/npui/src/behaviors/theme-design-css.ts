const markup = /<\/?[A-Za-z]|\0/;

type CssIssue = "markup" | "structure" | "length";

/** 全局 CSS 由表单的原生事件更新草稿，样式同步后重新检查恢复的内容。 */
export function initThemeCss(form: HTMLFormElement): void {
  const editor = form.querySelector<HTMLTextAreaElement>('textarea[name="css"][data-np-css-editor]');
  if (!editor) return;
  editor.addEventListener("input", () => reportCss(editor, false));
  editor.addEventListener("blur", () => reportCss(editor));
  form.addEventListener("np:theme-style-sync", () => reportCss(editor));
  reportCss(editor);
}

export function reportCss(editor: HTMLTextAreaElement, checkStructure = true): void {
  const error = editor.closest("[data-np-css-field]")?.querySelector<HTMLElement>("[data-np-css-error]");
  if (!error) return;
  const issue = cssIssue(editor.value, Number(editor.dataset["npCssMax"] ?? Infinity), checkStructure);
  const message = issue ? error.dataset[issue] ?? "" : "";
  if (error.textContent !== message) error.textContent = message;
  error.hidden = !issue;
  if (issue) editor.setAttribute("aria-invalid", "true");
  else editor.removeAttribute("aria-invalid");
}

export function validCss(value: string, max: number): boolean {
  return !cssIssue(value, max, true);
}

function cssIssue(value: string, max: number, checkStructure: boolean): CssIssue | undefined {
  if (markup.test(value)) return "markup";
  if (value.length > max) return "length";
  if (checkStructure && !balancedCss(value)) return "structure";
  return undefined;
}

// 与 SDK BlockCss.IsValidStylesheetText 一致，具体的 CSS 语法由浏览器解析。
function balancedCss(value: string): boolean {
  const brackets: string[] = [];
  let quote = "";
  for (let index = 0; index < value.length; index++) {
    const char = value[index];
    const next = value[index + 1];
    if (char === "\\") {
      if (++index === value.length) return false;
      if (next === "\r" && value[index + 1] === "\n") index++;
    } else if (quote) {
      if (char === quote) quote = "";
      else if (char === "\r" || char === "\n" || char === "\f") return false;
    } else if (char === '"' || char === "'") {
      quote = char;
    } else if (char === "/" && next === "*") {
      const close = value.indexOf("*/", index + 2);
      if (close < 0) return false;
      index = close + 1;
    } else if (char === "{" || char === "(" || char === "[") {
      brackets.push(char);
    } else if (char === "}" || char === ")" || char === "]") {
      const opening = char === "}" ? "{" : char === ")" ? "(" : "[";
      if (brackets.pop() !== opening) return false;
    }
  }
  return brackets.length === 0 && !quote;
}
