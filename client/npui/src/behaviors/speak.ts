// 读屏播报，照 WordPress 的 wp.a11y.speak：body 末尾两块视觉隐藏的 live region（polite / assertive），
// 每次先清空两块，再把这句话写进对应那块；和上一句一样时末尾补一个不换行空格，免得读屏以为没变不念。
// 不挂任何 data-np-*；给别的行为调用。

let last = "";

function region(politeness: "polite" | "assertive"): HTMLElement {
  const id = `np-speak-${politeness}`;
  let element = document.getElementById(id);
  if (element === null) {
    element = document.createElement("div");
    element.id = id;
    element.className = "np-sr";
    element.setAttribute("aria-live", politeness);
    element.setAttribute("aria-relevant", "additions text");
    element.setAttribute("aria-atomic", "true");
    document.body.append(element);
  }

  return element;
}

/** 念一句话（缺省 polite）。 */
export function speak(message: string, politeness: "polite" | "assertive" = "polite"): void {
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
