/**
 * 「键盘快捷键」对话框（照 WordPress 的 KeyboardShortcutHelpModal）：分节列出快捷键，每行说明在左、按键在右（kbd 灰底）。
 */
import { Fragment } from "preact";
import { Modal } from "../components/Modal";

interface Shortcut {
  readonly description: string;
  readonly keys: readonly string[];
}

interface Section {
  readonly title: string;
  readonly shortcuts: readonly Shortcut[];
}

const SECTIONS: readonly Section[] = [
  {
    title: "全局快捷键",
    shortcuts: [
      { description: "导航到最近的工具栏。", keys: ["Alt", "F10"] },
      { description: "保存您的更改。", keys: ["Ctrl", "S"] },
      { description: "撤销您的上一个更改。", keys: ["Ctrl", "Z"] },
      { description: "重做您撤销的上一个操作。", keys: ["Ctrl", "Shift", "Z"] },
      { description: "显示或隐藏设置面板。", keys: ["Ctrl", "Shift", ","] },
      { description: "打开列表视图。", keys: ["Shift", "Alt", "O"] },
      { description: "在可视化编辑器和代码编辑器之间切换。", keys: ["Ctrl", "Shift", "Alt", "M"] },
      { description: "打开或关闭全屏模式。", keys: ["Ctrl", "Shift", "Alt", "F"] },
      { description: "打开或关闭专注模式。", keys: ["Ctrl", "Shift", "\\"] },
      { description: "显示这些键盘快捷键。", keys: ["Shift", "Alt", "H"] },
    ],
  },
  {
    title: "选择快捷键",
    shortcuts: [
      { description: "选择所有文本，若再次按下则选择所有区块。", keys: ["Ctrl", "A"] },
      { description: "清除所选内容。", keys: ["Esc"] },
    ],
  },
  {
    title: "区块快捷键",
    shortcuts: [
      { description: "复制所选区块。", keys: ["Ctrl", "Shift", "D"] },
      { description: "删除所选区块。", keys: ["Shift", "Alt", "Z"] },
      { description: "在所选区块之前插入新区块。", keys: ["Ctrl", "Alt", "T"] },
      { description: "在所选区块之后插入新区块。", keys: ["Ctrl", "Alt", "Y"] },
      { description: "将所选区块上移。", keys: ["Ctrl", "Shift", "Alt", "T"] },
      { description: "将所选区块下移。", keys: ["Ctrl", "Shift", "Alt", "Y"] },
      { description: "在新段落的开头输入 / 来选择区块类型。", keys: ["/"] },
    ],
  },
  {
    title: "文字格式",
    shortcuts: [
      { description: "将所选文本加粗。", keys: ["Ctrl", "B"] },
      { description: "将所选文本设为斜体。", keys: ["Ctrl", "I"] },
      { description: "将所选文本转换为链接。", keys: ["Ctrl", "K"] },
      { description: "移除链接。", keys: ["Ctrl", "Shift", "K"] },
      { description: "为所选文本添加删除线。", keys: ["Ctrl", "Shift", "X"] },
      { description: "将所选文本设为行内代码。", keys: ["Ctrl", "E"] },
    ],
  },
];

/** 快捷键对话框。 */
export function KeyboardShortcuts({ onClose }: { readonly onClose: () => void }) {
  return (
    <Modal title="键盘快捷键" onClose={onClose} class="npe-shortcuts" size="medium">
      {SECTIONS.map((section) => (
        <section class="npe-shortcuts__section" key={section.title}>
          <h2 class="npe-shortcuts__title">{section.title}</h2>
          <ul class="npe-shortcuts__list" role="list">
            {section.shortcuts.map((shortcut) => (
              <li class="npe-shortcuts__item" key={shortcut.description}>
                <span class="npe-shortcuts__description">{shortcut.description}</span>
                <span class="npe-shortcuts__keys">
                  {shortcut.keys.map((key, index) => (
                    <Fragment key={index}>
                      {index > 0 && "+"}
                      <kbd class="npe-shortcuts__key">{key}</kbd>
                    </Fragment>
                  ))}
                </span>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </Modal>
  );
}
