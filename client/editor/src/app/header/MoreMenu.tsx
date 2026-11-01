/**
 * 右上角 ⋮（照 WordPress 的 MoreMenu）：
 * 视图——全屏模式（Ctrl+Shift+Alt+F，打勾）；编辑器——可视化编辑器 / 代码编辑器（Ctrl+Shift+Alt+M，单选）；
 * 面板——切换到经典编辑器（只用区块编辑器的类型没有）；工具——键盘快捷键（Shift+Alt+H）、复制全部区块、管理区块样板。
 */
import { __ } from "@netpress/editor-sdk";
import { copyBlocks } from "../../toolbar/clipboard";
import { DropdownMenu, type MenuGroup } from "../components/DropdownMenu";
import { useApp } from "../services";
import { useUi } from "../ui";

/** ⋮ 菜单。 */
export function MoreMenu() {
  const app = useApp();
  const ui = useUi(app.ui);
  const groups = (): MenuGroup[] => [
    {
      label: __("视图"),
      items: [
        {
          id: "fixed-toolbar",
          label: __("顶部工具栏"),
          info: __("在一个位置访问所有的区块和文档工具"),
          checked: ui.fixedToolbar,
          onSelect: () => app.ui.set({ fixedToolbar: !ui.fixedToolbar }),
        },
        {
          id: "distraction-free",
          label: __("专注模式"),
          info: __("冷静书写"),
          shortcut: "Ctrl+Shift+\\",
          checked: ui.distractionFree,
          onSelect: () => app.ui.set({ distractionFree: !ui.distractionFree }),
        },
        {
          id: "spotlight",
          label: __("焦点模式"),
          info: __("集中注意力在一个区块上"),
          checked: ui.spotlight,
          onSelect: () => app.ui.set({ spotlight: !ui.spotlight }),
        },
        {
          id: "fullscreen",
          label: __("全屏模式"),
          info: __("显示和隐藏管理用户界面"),
          shortcut: "Ctrl+Shift+Alt+F",
          checked: ui.fullscreen,
          onSelect: () => {
            app.ui.set({ fullscreen: !ui.fullscreen });
            app.announce(ui.fullscreen ? __("全屏模式已停用") : __("全屏模式已启用"));
          },
        },
      ],
    },
    {
      label: __("编辑器"),
      items: [
        {
          id: "visual",
          label: __("可视化编辑器"),
          radio: true,
          checked: ui.mode === "visual",
          onSelect: () => app.ui.set({ mode: "visual" }),
        },
        {
          id: "code",
          label: __("代码编辑器"),
          radio: true,
          shortcut: "Ctrl+Shift+Alt+M",
          checked: ui.mode === "code",
          onSelect: () => app.ui.set({ mode: "code", secondary: null }),
        },
      ],
    },
    {
      label: __("面板"),
      items: app.data.urls.classic
        ? [
            {
              id: "classic",
              label: __("切换到经典编辑器"),
              icon: "classic",
              href: app.data.urls.classic,
            },
          ]
        : [],
    },
    {
      label: __("工具"),
      items: [
        {
          id: "shortcuts",
          label: __("键盘快捷键"),
          shortcut: "Shift+Alt+H",
          onSelect: () => app.ui.set({ modal: "keyboard-shortcuts" }),
        },
        {
          id: "copy-all",
          label: __("复制全部区块"),
          onSelect: () => {
            const { view } = app.store.canvas;
            const doc = view.state.doc;
            void copyBlocks(view, {
              from: 0,
              to: doc.content.size,
              parent: doc,
              index: 0,
              count: doc.childCount,
            }).then((ok) =>
              app.notices.notify(
                ok ? __("已复制全部内容。") : __("复制失败，请按 Ctrl+A 再按 Ctrl+C。"),
              ),
            );
          },
        },
        ...(app.data.urls.patterns
          ? [{ id: "patterns", label: __("管理区块样板"), href: app.data.urls.patterns }]
          : []),
      ],
    },
  ];
  return (
    <DropdownMenu class="npe-more-menu" icon="more-vertical" label={__("选项")} groups={groups} />
  );
}
