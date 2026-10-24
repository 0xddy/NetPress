// 由 editor/src/callout.tsx 生成，别手改：cd editor && pnpm install && pnpm build。
// 产物提交进仓库，所以装这个插件的站点不需要 node。依赖由后台的 import map 提供，这里只写说明符。
import { jsx, Fragment } from "react/jsx-runtime";
import { defineBlockEditor, Icon, InspectorPanel, SelectControl } from "@netpress/editor-sdk";
const TONES = [
  { value: "info", label: "提示", icon: "info" },
  { value: "success", label: "成功", icon: "success" },
  { value: "warning", label: "警告", icon: "warning" }
];
function toneOf(attrs) {
  return attrs.tone ?? "info";
}
const callout = defineBlockEditor({
  // 画布里：画一个提示框，文字就地改。每次输入都 setAttrs，所以每次输入都是一步撤销；
  // 想合并成一步的话自己攒一下再提交。
  edit: ({ attrs, setAttrs }) => /* @__PURE__ */ jsx("div", { class: `acme-callout-ed acme-callout-ed--${toneOf(attrs)}`, children: /* @__PURE__ */ jsx(
    "textarea",
    {
      class: "acme-callout-ed__text",
      rows: 1,
      value: attrs.text ?? "",
      placeholder: "这里写提示",
      "aria-label": "提示文字",
      onInput: (event) => setAttrs({ text: event.currentTarget.value })
    }
  ) }),
  // 检查器：排在按属性 schema 自动生成的那组控件后面（autoInspector 缺省就是开着的，
  // 所以自动生成的「文字」「样式」也在；自己把界面全画了就写 autoInspector: false 关掉）。
  inspector: ({ id, attrs, setAttrs }) => /* @__PURE__ */ jsx(InspectorPanel, { title: "提示框", children: /* @__PURE__ */ jsx(
    SelectControl,
    {
      id: `${id}-tone`,
      label: "样式",
      value: toneOf(attrs),
      options: TONES.map((tone) => ({ value: tone.value, label: tone.label })),
      segmented: true,
      onChange: (value) => setAttrs({ tone: value })
    }
  ) }),
  // 区块工具栏：三个按钮切样式，用后台的图标按钮类，按下状态交给 aria-pressed。
  toolbar: ({ attrs, setAttrs }) => /* @__PURE__ */ jsx(Fragment, { children: TONES.map((tone) => /* @__PURE__ */ jsx(
    "button",
    {
      type: "button",
      class: "np-icon-btn np-icon-btn--sm",
      title: tone.label,
      "aria-label": tone.label,
      "aria-pressed": toneOf(attrs) === tone.value,
      onMouseDown: (event) => event.preventDefault(),
      onClick: () => setAttrs({ tone: tone.value }),
      children: /* @__PURE__ */ jsx(Icon, { name: tone.icon })
    },
    tone.value
  )) })
});
export {
  callout as default
};
