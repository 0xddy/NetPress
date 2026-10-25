// 给读屏播报一句话（WordPress 的 wp.a11y.speak）：页面上放两个视觉隐藏的实时区域（polite / assertive），
// 播报前先把两个都清空；和上一句一字不差时末尾补一个不换行空格，读屏才会再读一遍（同 wp-a11y 的 filterMessage）。
// 没有要挂的属性；别的行为 import { speak } 来用。

import { make } from "./util";

const IDS = { polite: "np-a11y-speak-polite", assertive: "np-a11y-speak-assertive" } as const;

let previous = "";

function region(live: "polite" | "assertive"): HTMLElement {
  const existing = document.getElementById(IDS[live]);
  if (existing !== null) {
    return existing;
  }

  const element = make("div", "np-sr");
  element.id = IDS[live];
  element.setAttribute("aria-live", live);
  element.setAttribute("aria-relevant", "additions text");
  element.setAttribute("aria-atomic", "true");
  document.body.append(element);
  return element;
}

/** 播报一句话；assertive 用于出错与需要立刻知道的事。 */
export function speak(message: string, live: "polite" | "assertive" = "polite"): void {
  const polite = region("polite");
  const assertive = region("assertive");
  polite.textContent = "";
  assertive.textContent = "";
  let text = message.replace(/<[^<>]+>/g, " ").replace(/\s+/g, " ").trim();
  if (text === previous) {
    text += " ";
  }

  previous = text;
  (live === "assertive" ? assertive : polite).textContent = text;
}
