// 后台的 JS 应用页「日历」（19「JS 应用页」）：后台只渲染外壳、标题与一个挂载点，这个模块是页面本体。
// 共享依赖由后台的 import map 提供（react 实际是 preact/compat），所以这里只写说明符，不打包副本；
// 示例插件没有构建步骤，所以不用 JSX，直接 createElement。

import { createElement as h, useCallback, useEffect, useState } from "react";
import { createRoot } from "react-dom/client";

/** 一次取多少条。 */
const LIMIT = 20;

/** 「即将开始」接口的地址：从 ctx.apiBase（/api/v1）与登记本页的插件 ID 拼出 /api/{插件}/v1/upcoming。 */
function upcomingUrl(ctx) {
  const root = ctx.apiBase.replace("/v1", "");
  return `${root}/${ctx.page.pluginId}/v1/upcoming?limit=${LIMIT}`;
}

/** 按月分组：接口已按开始时间正序，所以相邻同月的归一组。 */
function byMonth(items, locale) {
  const groups = [];
  for (const item of items) {
    const at = new Date(item.startsAt);
    const key = at.toLocaleDateString(locale, { year: "numeric", month: "long" });
    let group = groups.length > 0 ? groups[groups.length - 1] : undefined;
    if (group === undefined || group.key !== key) {
      group = { key, items: [] };
      groups.push(group);
    }

    group.items.push({ item, at });
  }

  return groups;
}

/** 一条活动：标题（链到前台）、日期、地点（接口没给地点时这一行不出）。 */
function row({ item, at }, locale) {
  const when = at.toLocaleString(locale, { month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit" });
  const cells = [
    h("a", { key: "title", className: "ev-cal__title", href: item.url }, item.title),
    h("span", { key: "when", className: "ev-cal__when" }, when),
  ];
  if (typeof item.venue === "string" && item.venue.length > 0) {
    cells.push(h("span", { key: "venue", className: "ev-cal__venue" }, item.venue));
  }

  return h("li", { key: item.id, className: "ev-cal__item" }, cells);
}

/** 日历：读「即将开始」，按月列出来。 */
function Calendar({ ctx }) {
  const [state, setState] = useState({ phase: "loading", items: [] });
  const [attempt, setAttempt] = useState(0);
  const retry = useCallback(() => setAttempt((n) => n + 1), []);

  useEffect(() => {
    const abort = new AbortController();
    setState({ phase: "loading", items: [] });
    fetch(upcomingUrl(ctx), { credentials: "same-origin", headers: { Accept: "application/json" }, signal: abort.signal })
      .then((response) => (response.ok ? response.json() : Promise.reject(new Error(`HTTP ${response.status}`))))
      .then((items) => setState({ phase: "ready", items: Array.isArray(items) ? items : [] }))
      .catch((error) => {
        if (error.name !== "AbortError") {
          setState({ phase: "error", items: [] });
        }
      });

    return () => abort.abort();
  }, [ctx, attempt]);

  if (state.phase === "loading") {
    return h("p", { className: "ev-cal__note" }, "正在读取…");
  }

  if (state.phase === "error") {
    return h(
      "div",
      { className: "ev-cal__note", role: "alert" },
      h("span", { key: "text" }, "读不到活动"),
      h("button", { key: "retry", type: "button", className: "ev-cal__retry", onClick: retry }, "重试"),
    );
  }

  if (state.items.length === 0) {
    return h("p", { className: "ev-cal__note" }, "最近没有活动");
  }

  return h(
    "div",
    { className: "ev-cal" },
    byMonth(state.items, ctx.locale).map((group) =>
      h(
        "section",
        { key: group.key, className: "ev-cal__month" },
        h("h2", { className: "ev-cal__heading" }, group.key),
        h("ul", { className: "ev-cal__list" }, group.items.map((entry) => row(entry, ctx.locale))),
      )),
  );
}

/** 挂载：后台在挂载点上调它，返回的函数用于卸载。 */
export default function mount(el, ctx) {
  const root = createRoot(el);
  root.render(h(Calendar, { ctx }));
  return () => root.unmount();
}
