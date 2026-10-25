// 进度条宽度。挂载：.np-progress__bar[data-np-progress="<0–100>"]（NpProgress，诊断页的各步耗时）。
// 服务端不写行内样式（CSP 不允许 style 属性），这里经 CSSOM 把百分比设成宽度。每次 init 都重跑：增强导航换了 DOM 也对。

/** 把页面上所有带 data-np-progress 的进度条设成对应宽度。 */
export function init(): void {
  for (const bar of document.querySelectorAll<HTMLElement>("[data-np-progress]")) {
    const value = Number(bar.dataset["npProgress"]);
    const percent = Number.isFinite(value) ? Math.min(100, Math.max(0, value)) : 0;
    bar.style.setProperty("width", `${String(percent)}%`);
  }
}
