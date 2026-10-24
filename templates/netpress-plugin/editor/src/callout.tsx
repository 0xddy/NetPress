/**
 * 「提示框」区块的编辑模块。构建产物是 ../wwwroot/admin/callout.js，区块定义里用
 * `.Editor("admin/callout.js", "admin/callout.css")` 指过去；编辑器在画布里第一次遇到这个区块时
 * 动态 import 它，默认导出必须是 defineBlockEditor({...}) 的结果。
 *
 * 三个插槽：edit 是画布里这块的样子（必填），inspector 是右侧检查器里追加的一组，
 * toolbar 是区块工具栏中间追加的按钮。preact、@netpress/editor-sdk 这些由后台的 import map 提供，不打包。
 */
import {
  defineBlockEditor,
  Icon,
  InspectorPanel,
  SelectControl,
} from "@netpress/editor-sdk";

/** 样式的三档，与 SamplePlugin 里 tone 属性声明的取值一致。 */
type Tone = "info" | "success" | "warning";

/** 属性：名字与类型跟区块定义里的属性 schema 对齐。 */
type CalloutAttrs = {
  text: string;
  tone: Tone;
};

/** 三档样式的界面名字与图标。 */
const TONES: readonly { readonly value: Tone; readonly label: string; readonly icon: string }[] = [
  { value: "info", label: "提示", icon: "info" },
  { value: "success", label: "成功", icon: "success" },
  { value: "warning", label: "警告", icon: "warning" },
];

/** 当前样式（属性缺失时算 info）。 */
function toneOf(attrs: CalloutAttrs): Tone {
  return attrs.tone ?? "info";
}

export default defineBlockEditor<CalloutAttrs>({
  // 画布里：画一个提示框，文字就地改。每次输入都 setAttrs，所以每次输入都是一步撤销；
  // 想合并成一步的话自己攒一下再提交。
  edit: ({ attrs, setAttrs }) => (
    <div class={`acme-callout-ed acme-callout-ed--${toneOf(attrs)}`}>
      <textarea
        class="acme-callout-ed__text"
        rows={1}
        value={attrs.text ?? ""}
        placeholder="这里写提示"
        aria-label="提示文字"
        onInput={(event) => setAttrs({ text: event.currentTarget.value })}
      />
    </div>
  ),

  // 检查器：排在按属性 schema 自动生成的那组控件后面（autoInspector 缺省就是开着的，
  // 所以自动生成的「文字」「样式」也在；自己把界面全画了就写 autoInspector: false 关掉）。
  inspector: ({ id, attrs, setAttrs }) => (
    <InspectorPanel title="提示框">
      <SelectControl
        id={`${id}-tone`}
        label="样式"
        value={toneOf(attrs)}
        options={TONES.map((tone) => ({ value: tone.value, label: tone.label }))}
        segmented
        onChange={(value) => setAttrs({ tone: value as Tone })}
      />
    </InspectorPanel>
  ),

  // 区块工具栏：三个按钮切样式，用后台的图标按钮类，按下状态交给 aria-pressed。
  toolbar: ({ attrs, setAttrs }) => (
    <>
      {TONES.map((tone) => (
        <button
          key={tone.value}
          type="button"
          class="np-icon-btn np-icon-btn--sm"
          title={tone.label}
          aria-label={tone.label}
          aria-pressed={toneOf(attrs) === tone.value}
          // 不让按钮抢走画布的选区
          onMouseDown={(event) => event.preventDefault()}
          onClick={() => setAttrs({ tone: tone.value })}
        >
          <Icon name={tone.icon} />
        </button>
      ))}
    </>
  ),
});
