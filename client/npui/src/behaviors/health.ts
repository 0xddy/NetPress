// 站点健康的进度圆环（WordPress site-health.js 的 recalculateProgression）。挂载：[data-np-health="is-green|is-orange"]，
// 服务端输出加载中的样子（is-loading：「结果载入中…」、满圈灰色脉动），带 data-np-health-label（总评）与 data-np-health-offset（进度条的 dashoffset）。
// 下一帧去掉 is-loading、换上色调与总评，圆环靠 CSS 的 1 秒线性过渡从满圈退到实际分数；有 data-np-health-speak 就播报那句话（只在站点健康页）。
// 系统开了「减少动态效果」时 CSS 不做过渡，直接到终态。
// 「信息」标签的折叠项（details[data-np-hash]）：地址带 #某节 时打开那一节（site-health.js 的 hash 处理），点开 / 收起时把地址的 # 换成这一节。

import { speak } from "./speak";
import { closestFrom } from "./util";

let installed = false;

/** 装上（幂等；每次 DOM 换了都把还在加载的圆环算完）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("toggle", onToggle, true);
  }

  const pending = [...document.querySelectorAll<HTMLElement>("[data-np-health].is-loading")];
  if (pending.length > 0) {
    // 先让加载样子落一帧（灰色满圈），过渡才有起点
    for (const element of pending) {
      element.querySelector(".pg-health-ring__bar")?.getBoundingClientRect();
    }

    requestAnimationFrame(() => {
      for (const element of pending) {
        finish(element);
      }
    });
  }

  openFromHash();
}

/** 把一个圆环算完。 */
export function finish(element: HTMLElement): void {
  if (!element.classList.contains("is-loading")) {
    return;
  }

  const bar = element.querySelector<SVGElement>(".pg-health-ring__bar");
  if (bar !== null) {
    // 读一次当前值，确保过渡从满圈（加载时的 0）开始
    void getComputedStyle(bar).strokeDashoffset;
  }

  element.classList.remove("is-loading");
  const tone = element.dataset["npHealth"];
  if (tone !== undefined && tone.length > 0) {
    element.classList.add(tone);
  }

  const label = element.querySelector(".pg-health-label");
  if (label !== null) {
    label.textContent = element.dataset["npHealthLabel"] ?? "";
  }

  bar?.style.setProperty("stroke-dashoffset", `${element.dataset["npHealthOffset"] ?? "0"}px`);
  const message = element.dataset["npHealthSpeak"];
  if (message !== undefined && message.length > 0) {
    speak(message);
  }
}

function openFromHash(): void {
  const hash = window.location.hash.slice(1);
  if (hash.length === 0) {
    return;
  }

  let target: Element | null = null;
  try {
    target = document.getElementById(decodeURIComponent(hash));
  } catch {
    return;
  }

  if (target instanceof HTMLDetailsElement && target.hasAttribute("data-np-hash")) {
    target.open = true;
  }
}

function onToggle(event: Event): void {
  const details = event.target;
  if (!(details instanceof HTMLDetailsElement) || !details.hasAttribute("data-np-hash") || details.id.length === 0) {
    return;
  }

  // 只管用户点的（openFromHash 打开的那次地址已经对了）。同 WordPress 直接赋 location.hash：多一条历史，页面滚到这一节
  if (closestFrom(document.activeElement, ".pg-health-acc__trigger")?.parentElement === details && window.location.hash !== `#${details.id}`) {
    window.location.hash = details.id;
  }
}
