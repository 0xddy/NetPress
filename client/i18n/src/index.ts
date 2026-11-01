/** 浏览器按模块域读取稳定语义键；增强导航替换页面表后自动重新读取。 */
import { pluralIndex } from "./plural.js";
import { sourceMessages, sourcePlurals } from "./source.js";

/** gettext 复数形式和选形规则。 */
export interface PluralTranslation {
  forms: string[];
  rule: string;
}

/** 一个模块独立的翻译资源。 */
export interface TranslationDomain {
  messages: Record<string, string>;
  plurals?: Record<string, PluralTranslation>;
}

/** 页面翻译表。 */
export interface Translations {
  locale: string;
  domains: Record<string, TranslationDomain>;
}

/** 固定在一个模块域内查询的翻译接口。 */
export interface Localizer {
  __(key: string): string;
  _x(context: string, key: string): string;
  _n(singular: string, plural: string, count: number): string;
  _nx(context: string, singular: string, plural: string, count: number): string;
  currentLocale(): string;
  sprintf(text: string, ...args: unknown[]): string;
}

const SOURCE_LOCALE = "zh-CN";
const CORE_DOMAIN = "netpress";
const CONTEXT_SEPARATOR = "\u0004";
let override: Translations | null | undefined;
let catalog: Translations | null = null;
let sourceText: string | null = null;

function isRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}

function load(): Translations | null {
  if (override !== undefined) return override;
  if (typeof document === "undefined") return null;
  const text = document.getElementById("np-i18n")?.textContent ?? null;
  if (text === sourceText) return catalog;
  sourceText = text;
  catalog = null;
  if (!text) return null;
  try {
    const parsed: unknown = JSON.parse(text);
    if (isRecord(parsed) && typeof parsed.locale === "string" && isRecord(parsed.domains)) {
      const domains: Record<string, TranslationDomain> = Object.create(null);
      for (const [domain, entry] of Object.entries(parsed.domains)) {
        if (!isRecord(entry) || !isRecord(entry.messages)) continue;
        const messages: Record<string, string> = Object.create(null);
        for (const [key, value] of Object.entries(entry.messages)) {
          if (typeof value === "string") messages[key] = value;
        }
        const plurals: Record<string, PluralTranslation> = Object.create(null);
        if (isRecord(entry.plurals)) {
          for (const [key, value] of Object.entries(entry.plurals)) {
            if (
              isRecord(value) &&
              Array.isArray(value.forms) &&
              value.forms.every((form: unknown) => typeof form === "string") &&
              typeof value.rule === "string"
            ) {
              plurals[key] = { forms: value.forms, rule: value.rule };
            }
          }
        }
        domains[domain] = { messages, plurals };
      }
      catalog = { locale: parsed.locale, domains };
    }
  } catch {
    catalog = null;
  }
  return catalog;
}

/** 注入翻译表；null 使用源语言，undefined 恢复读取页面。 */
export function setTranslations(next: Translations | null | undefined): void {
  override = next;
}

/** 当前页面语言，无页面时为默认源语言。 */
export function currentLocale(): string {
  return load()?.locale ?? SOURCE_LOCALE;
}

function own<T>(record: Record<string, T> | undefined, key: string): T | undefined {
  return record && Object.hasOwn(record, key) ? record[key] : undefined;
}

function pluralForm(entry: PluralTranslation | undefined, count: number): string | undefined {
  if (!entry?.forms.length) return undefined;
  try {
    return entry.forms[pluralIndex(entry.rule, count, entry.forms.length)] || undefined;
  } catch {
    // 无效外部规则视作缺译，继续使用当前域的默认值。
    return undefined;
  }
}

/** 创建模块隔离的翻译器；只有核心域使用编译生成的中文默认值。 */
export function createLocalizer(domain: string): Localizer {
  const data = (): TranslationDomain | undefined => own(load()?.domains, domain);
  const fallback = (key: string, bareKey: string): string =>
    (domain === CORE_DOMAIN
      ? own(sourceMessages, key) || own(sourcePlurals, key)?.forms[0]
      : undefined) || bareKey;
  const lookup = (key: string, bareKey: string): string => {
    const table = data();
    return (
      own(table?.messages, key) || own(table?.plurals, key)?.forms[0] || fallback(key, bareKey)
    );
  };
  const plural = (context: string, singular: string, multiple: string, count: number): string => {
    const key = context + singular;
    const table = data();
    const translated = pluralForm(own(table?.plurals, key), count);
    if (translated) return translated;
    const selected = count === 1 ? singular : multiple;
    return (
      own(table?.messages, context + selected) ||
      (domain === CORE_DOMAIN ? pluralForm(own(sourcePlurals, key), count) : undefined) ||
      fallback(context + selected, selected)
    );
  };
  return {
    __: (key) => lookup(key, key),
    _x: (context, key) => lookup(context + CONTEXT_SEPARATOR + key, key),
    _n: (singular, multiple, count) => plural("", singular, multiple, count),
    _nx: (context, singular, multiple, count) =>
      plural(context + CONTEXT_SEPARATOR, singular, multiple, count),
    currentLocale,
    sprintf,
  };
}

/** 核心域便捷接口，保持现有调用签名。 */
export const { __, _x, _n, _nx } = createLocalizer(CORE_DOMAIN);

/** 填充与服务端 string.Format 相同的编号占位符。 */
export function sprintf(text: string, ...args: unknown[]): string {
  return text.replace(/\{(\d+)\}/g, (match, index: string) => {
    const value = args[Number(index)];
    return value === undefined || value === null ? match : String(value);
  });
}
