/**
 * 浏览器端翻译。后台页面把当前语言与译文写进 `<script type="application/json" id="np-i18n">`
 * （`{"locale":"en-US","messages":{"原文":"译文","上下文\u0004原文":"译文"}}`），这里按原文查；没有页面、没有译文或是源语言时原样返回。
 * 相当于 `@wordpress/i18n` 的 `__` / `_x` / `_n` / `_nx` / `sprintf`；原文写简体中文字面量，`netpress i18n extract` 从源码提取。
 */

/** 页面给的翻译表。 */
export interface Translations {
  /** 语言代码（BCP 47）。 */
  locale: string;
  /** 原文（带上下文时是 `上下文\u0004原文`）→ 译文。 */
  messages: Record<string, string>;
}

const SOURCE_LOCALE = "zh-CN";
const CONTEXT_SEPARATOR = "\u0004";

let catalog: Translations | null | undefined;

function load(): Translations | null {
  if (catalog !== undefined) {
    return catalog;
  }
  catalog = null;
  if (typeof document === "undefined") {
    return catalog;
  }
  const node = document.getElementById("np-i18n");
  const text = node?.textContent;
  if (!text) {
    return catalog;
  }
  try {
    const parsed: unknown = JSON.parse(text);
    if (parsed && typeof parsed === "object" && "messages" in parsed) {
      const { locale, messages } = parsed as { locale?: unknown; messages?: unknown };
      if (messages && typeof messages === "object") {
        catalog = { locale: typeof locale === "string" ? locale : SOURCE_LOCALE, messages: messages as Record<string, string> };
      }
    }
  } catch {
    catalog = null;
  }
  return catalog;
}

/** 换掉翻译表（宿主注入或测试用）；传 `null` 回到「没有翻译」。 */
export function setTranslations(next: Translations | null): void {
  catalog = next;
}

/** 当前语言；没有翻译表时是源语言。 */
export function currentLocale(): string {
  return load()?.locale ?? SOURCE_LOCALE;
}

function lookup(key: string): string | undefined {
  const value = load()?.messages[key];
  return typeof value === "string" && value.length > 0 ? value : undefined;
}

/** 译文；没有译文时原文。 */
export function __(text: string): string {
  return lookup(text) ?? text;
}

/** 带上下文的译文（同一原文在不同位置译法不同时用）。 */
export function _x(context: string, text: string): string {
  return lookup(context + CONTEXT_SEPARATOR + text) ?? text;
}

/** 按数量选单复数原文再翻译（页面给的表只有单形译文：两个原文各自作为一条翻译；多形复数等编辑器重做时补）。 */
export function _n(singular: string, plural: string, count: number): string {
  return __(count === 1 ? singular : plural);
}

/** 带上下文的单复数。 */
export function _nx(context: string, singular: string, plural: string, count: number): string {
  return _x(context, count === 1 ? singular : plural);
}

/** 填 `{0}`、`{1}` 占位（与服务端 string.Format 同一种写法）。 */
export function sprintf(text: string, ...args: unknown[]): string {
  return text.replace(/\{(\d+)\}/g, (match, index: string) => {
    const value = args[Number(index)];
    return value === undefined || value === null ? match : String(value);
  });
}
