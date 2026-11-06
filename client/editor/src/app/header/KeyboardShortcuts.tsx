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
      shortcuts: [
        {
          description: __("KeyboardShortcuts.DisplayTheseKeyboardShortcuts"),
          keys: ["Shift", "Alt", "H"],
        },
      ],
    },
    {
      title: __("KeyboardShortcuts.GlobalShortcuts"),
      shortcuts: [
        { description: __("KeyboardShortcuts.OpenCommandPalette"), keys: ["Ctrl", "K"] },
        { description: __("KeyboardShortcuts.NextRegion"), keys: ["Ctrl", "`"], alternative: ["Shift", "Alt", "N"] },
        { description: __("KeyboardShortcuts.PreviousRegion"), keys: ["Ctrl", "Shift", "`"], alternative: ["Shift", "Alt", "P"] },
        { description: __("KeyboardShortcuts.NavigateToTheNearestToolbar"), keys: ["Alt", "F10"] },
        {
          description: __("KeyboardShortcuts.EnableOrDisableFullscreenMode"),
          keys: ["Ctrl", "Shift", "Alt", "F"],
        },
        {
          description: __("KeyboardShortcuts.SwitchBetweenVisualEditorAndCodeEditor"),
          keys: ["Ctrl", "Shift", "Alt", "M"],
        },
        { description: __("KeyboardShortcuts.SaveYourChanges"), keys: ["Ctrl", "S"] },
        { description: __("KeyboardShortcuts.UndoYourLastChanges"), keys: ["Ctrl", "Z"] },
        {
          description: __("KeyboardShortcuts.RedoYourLastUndo"),
          keys: ["Ctrl", "Shift", "Z"],
          alternative: ["Ctrl", "Y"],
        },
        { description: __("KeyboardShortcuts.ShowOrHideListView"), keys: ["Shift", "Alt", "O"] },
        {
          description: __("KeyboardShortcuts.EnterOrExitDistractionFreeMode"),
          keys: ["Ctrl", "Shift", "\\"],
        },
        {
          description: __("KeyboardShortcuts.ShowOrHideTheSettingsSidebar"),
          keys: ["Ctrl", "Shift", ","],
        },
      ],
    },
    {
      title: __("KeyboardShortcuts.SelectionShortcuts"),
      shortcuts: [
        {
          description: __("KeyboardShortcuts.SelectAllTextWhenTypingPressAgainToSelectAll"),
          keys: ["Ctrl", "A"],
        },
        { description: __("KeyboardShortcuts.ClearSelection"), keys: ["escape"] },
        { description: __("DesignSection.ExitPatternInCanvas"), keys: ["escape"] },
        {
          description: __("KeyboardShortcuts.SelectTextAcrossMultipleBlocks"),
          keys: ["Shift", "Arrow"],
        },
      ],
    },
    {
      title: __("KeyboardShortcuts.BlockShortcuts"),
      shortcuts: [
        { description: __("KeyboardShortcuts.GroupMultipleBlocks"), keys: ["Ctrl", "G"] },
        { description: __("KeyboardShortcuts.CollapseOtherListItems"), keys: ["Alt", "L"] },
        { description: __("KeyboardShortcuts.CopyTheSelectedBlocks"), keys: ["Ctrl", "C"] },
        { description: __("KeyboardShortcuts.CutTheSelectedBlocks"), keys: ["Ctrl", "X"] },
        { description: __("KeyboardShortcuts.PasteTheSelectedBlocks"), keys: ["Ctrl", "V"] },
        {
          description: __("KeyboardShortcuts.PasteTheCopiedStyleToTheSelectedBlockS"),
          keys: ["Ctrl", "Alt", "V"],
        },
        {
          description: __("KeyboardShortcuts.DuplicateTheSelectedBlocks"),
          keys: ["Ctrl", "Shift", "D"],
        },
        {
          description: __("KeyboardShortcuts.RemoveTheSelectedBlocks"),
          keys: ["Shift", "Alt", "Z"],
        },
        {
          description: __("KeyboardShortcuts.InsertANewBlockBeforeTheSelectedBlocks"),
          keys: ["Ctrl", "Alt", "T"],
        },
        {
          description: __("KeyboardShortcuts.InsertANewBlockAfterTheSelectedBlocks"),
          keys: ["Ctrl", "Alt", "Y"],
        },
        {
          description: __("KeyboardShortcuts.DeleteSelection"),
          keys: ["del"],
          alternative: ["backspace"],
        },
        {
          description: __("KeyboardShortcuts.MoveTheSelectedBlocksUp"),
          keys: ["Ctrl", "Shift", "Alt", "T"],
        },
        {
          description: __("KeyboardShortcuts.MoveTheSelectedBlocksDown"),
          keys: ["Ctrl", "Shift", "Alt", "Y"],
        },
        { description: __("Notes.Add"), keys: ["Ctrl", "Alt", "M"] },
        { description: __("KeyboardShortcuts.RenameTheSelectedBlock"), keys: ["Ctrl", "Alt", "R"] },
        {
          description: __("KeyboardShortcuts.ShowOrHideTheSelectedBlocks"),
          keys: ["Ctrl", "Shift", "H"],
        },
        {
          description: __("KeyboardShortcuts.ChangeTheBlockTypeAfterAddingANewParagraph"),
          keys: ["/"],
        },
      ],
    },
    {
      title: __("KeyboardShortcuts.TextFormatting"),
      shortcuts: [
        { description: __("KeyboardShortcuts.PostLinkAutocomplete"), keys: ["[["] },
        { description: __("KeyboardShortcuts.NonBreakingSpace"), keys: ["Ctrl", "Shift", "Space"] },
        { description: __("KeyboardShortcuts.MakeTheSelectedTextBold"), keys: ["Ctrl", "B"] },
        { description: __("KeyboardShortcuts.MakeTheSelectedTextItalic"), keys: ["Ctrl", "I"] },
        {
          description: __("KeyboardShortcuts.ConvertTheSelectedTextIntoALink"),
          keys: ["Ctrl", "K"],
        },
        { description: __("KeyboardShortcuts.RemoveALink"), keys: ["Ctrl", "Shift", "K"] },
        { description: __("KeyboardShortcuts.UnderlineTheSelectedText"), keys: ["Ctrl", "U"] },
        {
          description: __("KeyboardShortcuts.StrikethroughTheSelectedText"),
          keys: ["Shift", "Alt", "D"],
        },
        {
          description: __("KeyboardShortcuts.ConvertTheSelectedTextToInlineCode"),
          keys: ["Shift", "Alt", "X"],
        },
        {
          description: __("KeyboardShortcuts.TransformTheCurrentHeadingToAParagraph"),
          keys: ["Shift", "Alt", "0"],
          alternative: ["Shift", "Alt", "7"],
        },
        {
          description: __("KeyboardShortcuts.ConvertTheCurrentParagraphOrHeadingToAHeadingOf"),
          keys: ["Shift", "Alt", "1-6"],
        },
      ],
    },
  ];
  return (
    <Modal title={__("CommandPalette.KeyboardShortcuts")} onClose={onClose} class="npe-shortcuts">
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
