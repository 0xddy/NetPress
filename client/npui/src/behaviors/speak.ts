// 读屏播报（WordPress 的 wp.a11y.speak）：body 末尾两个看不见的播报区（polite / assertive，aria-atomic），
// speak() 先清空两个区，再把这句写进对应的区；同一句连着说两遍时末尾补一个不换行空格，读屏才会再读一次。

import { make } from "./util";

/** 播报的急迫程度。 */
export type Politeness = "polite" | "assertive";

let last = "";

function region(politeness: Politeness): HTMLElement {
  const id = `np-a11y-speak-${politeness}`;
  const existing = document.getElementById(id);
  if (existing !== null) {
    return existing;
  }

  const created = make("div", "np-sr");
  created.id = id;
  created.setAttribute("aria-live", politeness);
  created.setAttribute("aria-relevant", "additions text");
  created.setAttribute("aria-atomic", "true");
  document.body.append(created);
  return created;
}

/** 播报一句（缺省 polite）。 */
export function speak(message: string, politeness: Politeness = "polite"): void {
  const polite = region("polite");
  const assertive = region("assertive");
  polite.textContent = "";
  assertive.textContent = "";
  let text = message.replace(/<[^<>]+>/g, " ");
  if (text === last) {
    text += " ";
  }

  last = text;
  (politeness === "assertive" ? assertive : polite).textContent = text;
}
