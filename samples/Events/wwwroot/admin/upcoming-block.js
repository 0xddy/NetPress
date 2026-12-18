// 「近期活动」区块的编辑模块（38 决定 7 的第二个示例：带 JS 编辑模块的区块，用来验证 @netpress/editor-sdk 够用）。
// 同一个插件里的「活动卡片」是零 JS 那条路——自动生成的检查器 + 服务端预览；这一块三个插槽都自己画：
// edit（画布里的编辑态）、inspector（整组控件，关掉自动生成）、toolbar（一个开关按钮）。
// 共享依赖由后台的 import map 提供（@netpress/editor-sdk 与 react，后者实为 preact/compat），插件里不打包副本；
// 示例插件没有构建步骤，所以不用 JSX，直接 createElement。

import { createElement as h, useEffect, useState } from "react";
import {
  Icon,
  InspectorPanel,
  NumberControl,
  TextControl,
  ToggleControl,
  apiFetch,
  defineBlockEditor,
  pluginApi,
} from "@netpress/editor-sdk";

/** @typedef {import("@netpress/editor-sdk").BlockEditProps} BlockEditProps */

/** count 属性的缺省值与上限，与服务端的属性 schema 一致。 */
const DEFAULT_COUNT = 3;
const MAX_COUNT = 10;

/** 统计一次取多少条（够说明「还有多少」了）。 */
const STAT_LIMIT = MAX_COUNT;

/**
 * 插件端点的地址：SDK 的 pluginApi 从 context.apiBase 与定义的 pluginId 拼出 /api/{插件}/v1；不是插件区块给 null。
 * @param {BlockEditProps} props
 */
function upcomingUrl(props) {
  const base = pluginApi(props.context, props.definition);
  return base === null ? null : `${base}/upcoming?limit=${STAT_LIMIT}`;
}

/**
 * 「共 N 条即将开始」：从插件自己的端点取；取不到就给 null，界面上这一行不出。
 * @param {BlockEditProps} props
 */
function useUpcomingCount(props) {
  // 依赖是字符串而不是新对象，免得 effect 每次都重跑
  const url = upcomingUrl(props);
  const [count, setCount] = useState(/** @type {number | null} */ (null));

  useEffect(() => {
    if (url === null) return undefined;
    const abort = new AbortController();
    apiFetch(props.context, url, { signal: abort.signal })
      .then((items) => {
        if (!abort.signal.aborted)
          setCount(Array.isArray(items) ? items.length : null);
      })
      .catch(() => {
        // 编辑态不该为一个统计报错：取不到就不显示
        if (!abort.signal.aborted) setCount(null);
      });

    return () => abort.abort();
  }, [url]);

  return count;
}

/**
 * 控件 id：区块 id + 属性名（检查器里也是这个规矩）。
 * @param {BlockEditProps} props
 * @param {string} name
 */
function fieldId(props, name) {
  return `ev-up-${props.id}-${name}`;
}

export default defineBlockEditor({
  canvasInteractive: false,
  /** 画布：一行小字标题 + 自己取的统计，下面是服务端预览。 */
  edit: (props) => {
    const count = useUpcomingCount(props);
    // 标题留空时前台也不出标题，这里照实说一声
    const heading =
      typeof props.attrs.heading === "string" && props.attrs.heading.length > 0
        ? props.attrs.heading
        : "无标题";
    return h(
      "div",
      { class: props.selected ? "ev-up is-selected" : "ev-up" },
      h(
        "div",
        { class: "ev-up__head" },
        h("span", { key: "title", class: "ev-up__title" }, heading),
        count === null
          ? null
          : h(
              "span",
              { key: "stat", class: "ev-up__stat" },
              `共 ${count} 条即将开始`,
            ),
      ),
      h("div", { class: "ev-up__preview" }, props.preview()),
    );
  },

  /** 检查器：整组自己画（autoInspector 关掉），三个属性三个控件。 */
  inspector: (props) => {
    const { attrs, setAttrs } = props;
    return h(InspectorPanel, {
      title: "近期活动",
      children: [
        h(TextControl, {
          key: "heading",
          id: fieldId(props, "heading"),
          label: "标题",
          value: typeof attrs.heading === "string" ? attrs.heading : "",
          maxLength: 60,
          onChange: (value) => setAttrs({ heading: value }),
        }),
        h(NumberControl, {
          key: "count",
          id: fieldId(props, "count"),
          label: "条数",
          value: typeof attrs.count === "number" ? attrs.count : DEFAULT_COUNT,
          min: 1,
          max: MAX_COUNT,
          // 清空给 null，这里换回缺省：属性 schema 里 count 是 1–10 的整数
          onChange: (value) =>
            setAttrs({ count: value === null ? DEFAULT_COUNT : value }),
        }),
        h(ToggleControl, {
          key: "showVenue",
          id: fieldId(props, "showVenue"),
          label: "显示地点",
          value: attrs.showVenue !== false,
          onChange: (value) => setAttrs({ showVenue: value }),
        }),
      ],
    });
  },

  /** 工具栏：地点的开关，按下状态跟着属性。 */
  toolbar: ({ attrs, setAttrs }) => {
    const on = attrs.showVenue !== false;
    return h(
      "button",
      {
        type: "button",
        class: "np-icon-btn np-icon-btn--sm",
        "aria-label": "显示地点",
        "aria-pressed": on,
        title: "显示地点",
        // 按下前不抢画布的焦点，不然选中的区块会丢
        onMouseDown: (/** @type {MouseEvent} */ event) =>
          event.preventDefault(),
        onClick: () => setAttrs({ showVenue: !on }),
      },
      h(Icon, { name: "globe" }),
    );
  },

  autoInspector: false,
});
