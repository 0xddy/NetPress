/**
 * 「键盘快捷键」对话框（照 WordPress 的 KeyboardShortcutHelpModal）：分节列出快捷键，每行说明在左、按键在右（kbd 灰底）。
 */
import { __ } from "@netpress/editor-sdk";
import { Fragment } from "preact";
import { Modal } from "../components/Modal";
import "./shortcuts.css";

interface Shortcut {
  readonly description: string;
  readonly keys: readonly string[];
  readonly alternative?: readonly string[];
}

interface Section {
  readonly title: string;
  readonly shortcuts: readonly Shortcut[];
}

/** 快捷键对话框。 */
export function KeyboardShortcuts({ onClose }: { readonly onClose: () => void }) {
  const SECTIONS: readonly Section[] = [
    {
      title: "",
      shortcuts: [{ description: __("显示这些键盘快捷键。"), keys: ["Shift", "Alt", "H"] }],
    },
    {
      title: __("全局快捷键"),
      shortcuts: [
        { description: __("打开命令面板"), keys: ["Ctrl", "K"] },
        { description: __("导航至最近的工具栏。"), keys: ["Alt", "F10"] },
        { description: __("启用或禁用全屏模式。"), keys: ["Ctrl", "Shift", "Alt", "F"] },
        {
          description: __("在可视化编辑器和代码编辑器间切换。"),
          keys: ["Ctrl", "Shift", "Alt", "M"],
        },
        { description: __("保存您的更改。"), keys: ["Ctrl", "S"] },
        { description: __("撤销您的上一个更改。"), keys: ["Ctrl", "Z"] },
        {
          description: __("重做您撤销的操作。"),
          keys: ["Ctrl", "Shift", "Z"],
          alternative: ["Ctrl", "Y"],
        },
        { description: __("显示或隐藏列表视图。"), keys: ["Shift", "Alt", "O"] },
        { description: __("进入或退出专注模式"), keys: ["Ctrl", "Shift", "\\"] },
        { description: __("显示或隐藏设置面板。"), keys: ["Ctrl", "Shift", ","] },
      ],
    },
    {
      title: __("选定快捷键"),
      shortcuts: [
        { description: __("在打字时全选文字，再按一次来选择所有的区块。"), keys: ["Ctrl", "A"] },
        { description: __("清除选择。"), keys: ["escape"] },
        { description: __("跨多个区块选择文本。"), keys: ["Shift", "Arrow"] },
      ],
    },
    {
      title: __("区块快捷键"),
      shortcuts: [
        { description: __("复制选定的区块。"), keys: ["Ctrl", "C"] },
        { description: __("剪切选定的区块。"), keys: ["Ctrl", "X"] },
        { description: __("粘贴选定的区块。"), keys: ["Ctrl", "V"] },
        { description: __("将复制的样式粘贴到选定的区块。"), keys: ["Ctrl", "Alt", "V"] },
        { description: __("复制选中的区块。"), keys: ["Ctrl", "Shift", "D"] },
        { description: __("移除选中的区块。"), keys: ["Shift", "Alt", "Z"] },
        { description: __("在选中的区块前插入一个新区块。"), keys: ["Ctrl", "Alt", "T"] },
        { description: __("在选中的区块后插入一个新区块。"), keys: ["Ctrl", "Alt", "Y"] },
        { description: __("删除所选。"), keys: ["del"], alternative: ["backspace"] },
        { description: __("向上移动所选区块。"), keys: ["Ctrl", "Shift", "Alt", "T"] },
        { description: __("向下移动所选区块。"), keys: ["Ctrl", "Shift", "Alt", "Y"] },
        { description: __("重命名所选区块。"), keys: ["Ctrl", "Alt", "R"] },
        { description: __("显示或隐藏所选区块。"), keys: ["Ctrl", "Shift", "H"] },
        { description: __("在新增段落后修改区块类型。"), keys: ["/"] },
      ],
    },
    {
      title: __("文字内容格式化"),
      shortcuts: [
        { description: __("将选中的文字加粗。"), keys: ["Ctrl", "B"] },
        { description: __("将选中的文字设为斜体。"), keys: ["Ctrl", "I"] },
        { description: __("将选中的文字转换为链接。"), keys: ["Ctrl", "K"] },
        { description: __("移除链接。"), keys: ["Ctrl", "Shift", "K"] },
        { description: __("给选中的文字加下划线。"), keys: ["Ctrl", "U"] },
        { description: __("为所选文本添加删除线。"), keys: ["Shift", "Alt", "D"] },
        { description: __("将选定的文本设为内联代码。"), keys: ["Shift", "Alt", "X"] },
        {
          description: __("将当前标题转换为段落。"),
          keys: ["Shift", "Alt", "0"],
          alternative: ["Shift", "Alt", "7"],
        },
        {
          description: __("将当前段落或标题转换为 1 至 6 级标题。"),
          keys: ["Shift", "Alt", "1-6"],
        },
      ],
    },
  ];
  return (
    <Modal title={__("键盘快捷键")} onClose={onClose} class="npe-shortcuts">
      {SECTIONS.map((section) => (
        <section class="npe-shortcuts__section" key={section.title}>
          {section.title && <h2 class="npe-shortcuts__title">{section.title}</h2>}
          <ul class="npe-shortcuts__list" role="list">
            {section.shortcuts.map((shortcut) => (
              <li class="npe-shortcuts__item" key={shortcut.description}>
                <span class="npe-shortcuts__description">{shortcut.description}</span>
                <span class="npe-shortcuts__keys">
                  {[shortcut.keys, ...(shortcut.alternative ? [shortcut.alternative] : [])].map(
                    (keys, group) => (
                      <kbd class="npe-shortcuts__combination" key={group}>
                        {keys.map((key, index) => (
                          <Fragment key={index}>
                            {index > 0 && "+"}
                            <kbd class="npe-shortcuts__key">{key}</kbd>
                          </Fragment>
                        ))}
                      </kbd>
                    ),
                  )}
                </span>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </Modal>
  );
}
