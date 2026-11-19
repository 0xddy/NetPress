/** 日期变体共用同一节点；转换只替换日期来源，不动其他属性绑定。 */
import type { Node } from "prosemirror-model";
import type { BlockDefinition } from "../schema/definitions";
import { currentLocale } from "@netpress/editor-sdk";
import { safeZone, zonedParts } from "../app/sidebar/post/format";
import { bindingsOf, panelBindingsOf } from "../bindings/service";
import { BINDINGS_ATTR, EXTRA_ATTRS } from "../schema/schema";
import type { Command } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { blockTarget, setBlockMarkup } from "../canvas/blocks";

export type PostDateVariation = "custom" | "date" | "modified";

export function postDateVariation(node: Node): PostDateVariation {
  const binding = bindingsOf(node).datetime;
  if (binding?.source === "core/content" && binding.args?.key === "modified") return "modified";
  if (binding?.source === "core/content" && binding.args?.key === "date") return "date";
  if (binding || node.attrs.datetime) return "custom";
  return node.attrs.displayType === "modified" ? "modified" : "date";
}

export function postDateVariationPatch(
  node: Node,
  variation: PostDateVariation,
  now = new Date(),
): Readonly<Record<string, unknown>> {
  const bindings = { ...bindingsOf(node) };
  if (variation === "custom") delete bindings.datetime;
  else bindings.datetime = { source: "core/content", args: { key: variation } };
  const extra = { ...node.attrs[EXTRA_ATTRS] };
  if (extra.wpBindingDeclarations) {
    const declarations = { ...extra.wpBindingDeclarations };
    delete declarations.datetime;
    if (Object.keys(declarations).length) extra.wpBindingDeclarations = declarations;
    else delete extra.wpBindingDeclarations;
  }
  const classes = String(node.attrs.className ?? "")
    .split(/\s+/)
    .filter((name) => name && name !== "wp-block-post-date__modified-date");
  if (variation === "modified") classes.push("wp-block-post-date__modified-date");
  return {
    [BINDINGS_ATTR]: Object.keys(bindings).length ? bindings : null,
    [EXTRA_ATTRS]: Object.keys(extra).length ? extra : null,
    datetime: variation === "custom" ? now.toISOString() : null,
    displayType: "date",
    className: classes.join(" ") || null,
  };
}

/** 显式转换需要同时解除绑定并赋值，不能经过会屏蔽原绑定属性的通用属性命令。 */
export function transformPostDate(id: string, variation: PostDateVariation): Command {
  return (state, dispatch) => {
    const target = blockTarget(state);
    if (!target || target.node.attrs.id !== id || target.node.type.name !== "core_post_date")
      return false;
    if (dispatch) {
      const patch = postDateVariationPatch(target.node, variation);
      dispatch(
        setBlockMarkup(closeHistory(state.tr), target.pos, { ...target.node.attrs, ...patch }),
      );
    }
    return true;
  };
}

/** 格式与链接也可能由插件绑定；专用控件与通用绑定面板保持同一禁用规则。 */
export function postDateBindings(node: Node, definition: BlockDefinition) {
  return panelBindingsOf(node, definition);
}

export interface PostDateSite {
  readonly dateFormat: string;
  readonly timeZone: string;
}

/** WP DateFormatPicker 的样例是本月往前三个月的 20 日，避开英文缩写相同的五月。 */
export function postDateExample(now = new Date()): Date {
  const result = new Date(now);
  result.setDate(20);
  result.setMonth(result.getMonth() - 3);
  if (result.getMonth() === 4) result.setMonth(3);
  return result;
}

export function postDateFormats(locale = currentLocale()): readonly string[] {
  return locale.startsWith("zh")
    ? [
        "Y-m-d",
        "Y-n-j",
        "Y-n-j H:i",
        "Y 年 n 月 j 日", // i18n: ignore — WordPress 简体中文预设的存储格式
        "Y 年 n 月 j 日 H:i", // i18n: ignore — WordPress 简体中文预设的存储格式
        "n 月 j 日", // i18n: ignore — WordPress 简体中文预设的存储格式
        "human-diff",
      ]
    : ["Y-m-d", "n/j/Y", "n/j/Y g:i A", "M j, Y", "M j, Y g:i A", "F j, Y", "M j", "human-diff"];
}

/** 只为上面的已知预设生成标签；自定义格式交给现有服务端解释器。 */
export function postDatePresetLabel(
  format: string,
  date: Date,
  site?: PostDateSite,
  locale = currentLocale(),
): string {
  const timeZone = safeZone(site?.timeZone);
  if (format === "human-diff") {
    const months = Math.round((date.getTime() - Date.now()) / (30 * 86400000));
    return new Intl.RelativeTimeFormat(locale, { numeric: "always" }).format(months, "month");
  }
  const p = zonedParts(date, timeZone);
  const pad = (value: number) => String(value).padStart(2, "0");
  const namedMonth = (month: "short" | "long") =>
    new Intl.DateTimeFormat(locale, { month, timeZone }).format(date);
  const values: Record<string, string> = {
    Y: String(p.year),
    m: pad(p.month),
    n: String(p.month),
    j: String(p.day),
    d: pad(p.day),
    H: pad(p.hours),
    i: pad(p.minutes),
    g: String(p.hours % 12 || 12),
    A: p.hours < 12 ? "AM" : "PM",
    M: namedMonth("short"),
    F: namedMonth("long"),
  };
  return format.replace(/[Ymn jdHigAMF]/g, (token) => values[token] ?? token);
}

/** 常规设置使用 .NET 格式；关闭默认开关后仍展示同样的格式，并使用 WP 方言编辑。 */
export function postDateWpFormat(format: string): string {
  const tokens: Record<string, string> = {
    yyyy: "Y",
    yy: "y",
    MMMM: "F",
    MMM: "M",
    MM: "m",
    M: "n",
    dddd: "l",
    ddd: "D",
    dd: "d",
    d: "j",
    HH: "H",
    H: "G",
    hh: "h",
    h: "g",
    mm: "i",
    ss: "s",
    tt: "A",
  };
  return format.replace(
    /'[^']*'|"[^"]*"|\\.|yyyy|yy|MMMM|MMM|MM|M|dddd|ddd|dd|d|HH|H|hh|h|mm|ss|tt|[A-Za-z]/g,
    (token) => {
      if (tokens[token]) return tokens[token];
      const literal =
        token.startsWith("'") || token.startsWith('"')
          ? token.slice(1, -1)
          : token.startsWith("\\")
            ? token.slice(1)
            : token;
      return literal.replace(/[A-Za-z]/g, (character) => `\\${character}`);
    },
  );
}
