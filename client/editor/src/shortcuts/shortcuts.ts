/**
 * 快捷键表（E7）：只列编辑器里的键，分六组。
 * keys 的每个元素是一个键帽；rule 为真的那组是「在行首输入」——第一个元素是要敲的字符（等宽小标签），
 * 后面的元素是跟着的说明（「空格」）。Mac 上 Ctrl / Alt 的显示由 Kbd 自己换。
 */

/** 一条快捷键。 */
export interface ShortcutItem {
  readonly label: string;
  readonly keys: readonly string[];
  /** 这条是输入规则，不是按键组合。 */
  readonly rule?: boolean;
}

/** 一组快捷键。 */
export interface ShortcutGroup {
  readonly title: string;
  readonly items: readonly ShortcutItem[];
}

/** 六组快捷键，顺序与 E7 一致。 */
export const SHORTCUT_GROUPS: readonly ShortcutGroup[] = [
  {
    title: "整篇",
    items: [
      { label: "保存草稿", keys: ["Ctrl", "S"] },
      { label: "撤销", keys: ["Ctrl", "Z"] },
      { label: "重做", keys: ["Ctrl", "Y"] },
      { label: "插入区块", keys: ["/"] },
      { label: "列表视图", keys: ["Shift", "Alt", "O"] },
      { label: "检查器", keys: ["Shift", "Alt", ","] },
      { label: "这个面板", keys: ["Shift", "Alt", "H"] },
    ],
  },
  {
    title: "选择",
    items: [
      { label: "选中整个区块", keys: ["Esc"] },
      { label: "向上 / 向下多选", keys: ["Shift", "↑", "↓"] },
      { label: "全选区块", keys: ["Ctrl", "A", "×2"] },
      { label: "回到文字", keys: ["↵"] },
    ],
  },
  {
    title: "区块",
    items: [
      { label: "上移", keys: ["Ctrl", "Alt", "↑"] },
      { label: "下移", keys: ["Ctrl", "Alt", "↓"] },
      { label: "重复一份", keys: ["Ctrl", "Shift", "D"] },
      { label: "删除选中的区块", keys: ["Del"] },
      { label: "在前面插入", keys: ["Ctrl", "Alt", "T"] },
      { label: "在后面插入", keys: ["Ctrl", "Alt", "Y"] },
      { label: "列表项缩进 / 取消缩进", keys: ["Tab", "Shift Tab"] },
    ],
  },
  {
    title: "文字",
    items: [
      { label: "加粗", keys: ["Ctrl", "B"] },
      { label: "斜体", keys: ["Ctrl", "I"] },
      { label: "下划线", keys: ["Ctrl", "U"] },
      { label: "链接", keys: ["Ctrl", "K"] },
      { label: "行内代码", keys: ["Ctrl", "E"] },
      { label: "清除格式", keys: ["Ctrl", "\\"] },
      { label: "换行不换段", keys: ["Shift", "↵"] },
      { label: "变成段落 / 标题 1–6", keys: ["Ctrl", "Shift", "0–6"] },
    ],
  },
  {
    title: "在行首输入",
    items: [
      { label: "标题 1–6", keys: ["# 到 ######", "空格"], rule: true },
      { label: "无序列表", keys: ["-", "空格"], rule: true },
      { label: "有序列表", keys: ["1.", "空格"], rule: true },
      { label: "引用", keys: [">", "空格"], rule: true },
      { label: "代码", keys: ["```"], rule: true },
      { label: "分隔线", keys: ["---"], rule: true },
    ],
  },
  {
    title: "列表视图里",
    items: [
      { label: "上下走", keys: ["↑", "↓"] },
      { label: "折叠 / 展开", keys: ["←", "→"] },
      { label: "拿起、放下", keys: ["Space"] },
    ],
  },
];
