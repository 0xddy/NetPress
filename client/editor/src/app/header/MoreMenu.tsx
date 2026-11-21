/**
 * 右上角 ⋮（照 WordPress 的 MoreMenu）：
 * 视图——全屏模式（Ctrl+Shift+Alt+F，打勾）；编辑器——可视化编辑器 / 代码编辑器（Ctrl+Shift+Alt+M，单选）；
 * 面板——切换到经典编辑器（只用区块编辑器的类型没有）；工具——键盘快捷键、复制全部区块、管理区块样板。
 */
import { __ } from "@netpress/editor-sdk";
import { copyBlocks } from "../../toolbar/clipboard";
import { switchEditorMode } from "../actions";
import { editorAccessLabel } from "../shortcut-platform";
import { DropdownMenu, type MenuGroup } from "../components/DropdownMenu";
import { useApp, usePost } from "../services";
import { editUrl } from "../data";
import { useUi } from "../ui";

/** ⋮ 菜单。 */
export function MoreMenu() {
  const app = useApp();
  const id = usePost(app.post).record.id;
  const classicUrl = app.data.urls.classic && app.data.contentId === null && id !== null
    ? editUrl(app.data, id).split("?")[0] + "?editor=classic"
    : app.data.urls.classic;
  const ui = useUi(app.ui);
  const groups = (): MenuGroup[] => [
    {
      label: __("MoreMenu.View"),
      items: [
        {
          id: "fixed-toolbar",
          label: __("CommandPalette.TopToolbar"),
          info: __("MoreMenu.AccessAllBlockAndDocumentToolsInASinglePlace"),
          checked: ui.fixedToolbar,
          onSelect: () => app.ui.set({ fixedToolbar: !ui.fixedToolbar }),
        },
        {
          id: "distraction-free",
          label: __("CommandPalette.DistractionFree"),
          info: __("MoreMenu.WriteWithCalmness"),
          shortcut: "Ctrl+Shift+\\",
          checked: ui.distractionFree,
          onSelect: () => app.ui.set({ distractionFree: !ui.distractionFree }),
        },
        {
          id: "spotlight",
          label: __("CommandPalette.SpotlightMode"),
          info: __("MoreMenu.FocusOnOneBlockAtATime"),
          checked: ui.spotlight,
          onSelect: () => app.ui.set({ spotlight: !ui.spotlight }),
        },
        {
          id: "fullscreen",
          label: __("CommandPalette.FullscreenMode"),
          info: __("MoreMenu.ShowAndHideTheAdminUserInterface"),
          shortcut: "Ctrl+Shift+Alt+F",
          checked: ui.fullscreen,
          onSelect: () => {
            app.ui.set({ fullscreen: !ui.fullscreen });
            app.announce(
              ui.fullscreen
                ? __("MoreMenu.FullscreenModeDisabled")
                : __("MoreMenu.FullscreenModeEnabled"),
            );
          },
        },
      ],
    },
    {
      label: __("MoreMenu.Editor"),
      items: [
        {
          id: "visual",
          label: __("CommandPalette.VisualEditor"),
          radio: true,
          checked: ui.mode === "visual",
          onSelect: () => switchEditorMode(app, "visual"),
        },
        {
          id: "code",
          label: __("CommandPalette.CodeEditor"),
          radio: true,
          shortcut: "Ctrl+Shift+Alt+M",
          checked: ui.mode === "code",
          onSelect: () => switchEditorMode(app, "code"),
        },
      ],
    },
    {
      label: __("MoreMenu.Panels"),
      items: classicUrl
        ? [
            {
              id: "classic",
              label: __("MoreMenu.SwitchToTheClassicEditor"),
              icon: "classic",
              href: classicUrl,
            },
          ]
        : [],
    },
    {
      label: __("MoreMenu.Tools"),
      items: [
        { id: "welcome-guide", label: __("Preferences.WelcomeGuide"), closeOnSelect: false, onSelect: () => app.ui.set({ modal: "welcome-guide" }) },
        {
          id: "shortcuts",
          label: __("CommandPalette.KeyboardShortcuts"),
            shortcut: editorAccessLabel("H"),
          closeOnSelect: false,
          onSelect: () => app.ui.set({ modal: "keyboard-shortcuts" }),
        },
        {
          id: "copy-all",
          label: __("MoreMenu.CopyAllBlocks"),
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
                ok
                  ? __("MoreMenu.AllContentCopied")
                  : __("MoreMenu.CopyFailedPleasePressCtrlAThenCtrlC"),
              ),
            );
          },
        },
        ...(app.data.urls.patterns
          ? [{ id: "patterns", label: __("MoreMenu.ManagePatterns"), href: app.data.urls.patterns }]
          : []),
      ],
    },
    ...(ui.notesAvailable ? [{ items: [{ id: "notes", label: __("Notes.AllNotes"), checked: ui.notesArea === "all", onSelect: () => app.ui.set({ notesArea: "all" as const }) }] }] : []),
    { items: [{ id: "preferences", label: __("Preferences.Title"), closeOnSelect: false, onSelect: () => app.ui.set({ modal: "preferences" }) }] },
  ];
  return (
    <DropdownMenu
      class="npe-more-menu"
      icon="more-vertical"
      label={__("MoreMenu.Options")}
      groups={groups}
    />
  );
}
