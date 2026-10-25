// 读屏播报（照 WordPress 的 wp.a11y.speak）：body 末尾两个只给读屏的实时区域（polite / assertive），
// 每次先清空再写，同一句话连说两遍也会读；文字去掉 HTML 标签与多余空白。行为层里 Ajax 动作的结果都从这里播报。

import { make } from "./util";

const IDS = { polite: "np-a11y-speak-polite", assertive: "np-a11y-speak-assertive" } as const;

/** 读屏的礼貌程度。 */
export type Politeness = keyof typeof IDS;

let previous = "";

function region(politeness: Politeness): HTMLElement {
  const existing = document.getElementById(IDS[politeness]);
  if (existing !== null) {
    return existing;
  }

  const element = make("div", "np-sr");
  element.id = IDS[politeness];
  element.setAttribute("aria-live", politeness);
  element.setAttribute("aria-relevant", "additions text");
  element.setAttribute("aria-atomic", "true");
  document.body.append(element);
  return element;
}

/** 让读屏读一句话（缺省 polite；出错用 assertive）。 */
export function speak(message: string, politeness: Politeness = "polite"): void {
  let text = message.replace(/<[^<>]+>/g, " ").replace(/\s+/g, " ").trim();
  if (text.length === 0) {
    return;
  }

  // 同一句话连着说：补一个不换行空格，读屏才当成新内容
  if (text === previous) {
    text += " ";
  }

  previous = text;
  for (const key of Object.keys(IDS) as Politeness[]) {
    region(key).textContent = "";
  }

  region(politeness).textContent = text;
}
