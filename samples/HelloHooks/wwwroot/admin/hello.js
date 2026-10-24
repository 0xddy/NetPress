// 后台的 JS 应用页「问候」（19「JS 应用页」）：最小的一页，用来证明 import map 与脚本随机数都通了。
// react 由后台的 import map 提供（实际是 preact/compat）；示例插件没有构建步骤，所以不用 JSX。

import { createElement as h } from "react";
import { createRoot } from "react-dom/client";

/** 一句问候、一行当前页与能力条数。 */
function Hello({ ctx }) {
  return h(
    "div",
    { className: "hello", "data-testid": "hello-mounted" },
    h("h2", { key: "greet" }, `你好，${ctx.user.name}`),
    h("p", { key: "meta" }, `${ctx.page.title}　能力 ${ctx.user.capabilities.length} 项`),
  );
}

/** 挂载：后台在挂载点上调它，返回的函数用于卸载。 */
export default function mount(el, ctx) {
  const root = createRoot(el);
  root.render(h(Hello, { ctx }));
  return () => root.unmount();
}
