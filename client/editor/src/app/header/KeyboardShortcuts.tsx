/**
 * 「键盘快捷键」对话框（照 WordPress 的 KeyboardShortcutHelpModal）：分节列出快捷键，每行说明在左、按键在右（kbd 灰底）。
 */
import { __ } from "@netpress/editor-sdk";
import { Fragment } from "preact";
import { Modal } from "../components/Modal";
import { usesAppleKeyboard } from "../shortcut-platform";
import "./shortcuts.css";

interface Shortcut {
  readonly description: string;
  readonly keys: readonly string[];
  readonly alternatives?: readonly (readonly string[])[];
}

interface Section {
  readonly title: string;
  readonly shortcuts: readonly Shortcut[];
}

const KEY_NAMES: Readonly<Record<string, string>> = {
  "⌃": "Control",
  "⌥": "Option",
  "⇧": "Shift",
  "⌘": "Command",
  Ctrl: "Control",
  "`": "Backquote",
  "~": "Tilde",
  "\\": "Backslash",
  ",": "Comma",
};

/** 快捷键对话框。 */
export function KeyboardShortcuts({ onClose }: { readonly onClose: () => void }) {
  const apple = usesAppleKeyboard();
  const control = apple ? "⌃" : "Ctrl";
  const alt = apple ? "⌥" : "Alt";
  const shift = apple ? "⇧" : "Shift";
  const primary = apple ? "⌘" : control;
  const primaryShift = apple ? [shift, primary] : [primary, shift];
  const primaryAlt = apple ? [alt, primary] : [primary, alt];
  const primaryShiftAlt = apple ? [shift, alt, primary] : [primary, shift, alt];
  const access = [apple ? control : shift, alt];
  const SECTIONS: readonly Section[] = [
    {
      title: "",
      shortcuts: [
        {
          description: __("KeyboardShortcuts.DisplayTheseKeyboardShortcuts"),
          keys: [...access, "H"],
        },
      ],
    },
    {
      title: __("KeyboardShortcuts.GlobalShortcuts"),
      shortcuts: [
        { description: __("KeyboardShortcuts.OpenCommandPalette"), keys: [primary, "K"] },
        {
          description: __("KeyboardShortcuts.NextRegion"),
          keys: [control, "`"],
          alternatives: [[...access, "N"]],
        },
        {
          description: __("KeyboardShortcuts.PreviousRegion"),
          keys: [control, shift, "`"],
          alternatives: [[...access, "P"], [control, shift, "~"]],
        },
        { description: __("KeyboardShortcuts.NavigateToTheNearestToolbar"), keys: [alt, "F10"] },
        {
          description: __("KeyboardShortcuts.EnableOrDisableFullscreenMode"),
          keys: [...primaryShiftAlt, "F"],
        },
        {
          description: __("KeyboardShortcuts.SwitchBetweenVisualEditorAndCodeEditor"),
          keys: [...primaryShiftAlt, "M"],
        },
        { description: __("KeyboardShortcuts.SaveYourChanges"), keys: [primary, "S"] },
        { description: __("KeyboardShortcuts.UndoYourLastChanges"), keys: [primary, "Z"] },
        {
          description: __("KeyboardShortcuts.RedoYourLastUndo"),
          keys: [...primaryShift, "Z"],
          alternatives: [[primary, "Y"]],
        },
        { description: __("KeyboardShortcuts.ShowOrHideListView"), keys: [...access, "O"] },
        {
          description: __("KeyboardShortcuts.EnterOrExitDistractionFreeMode"),
          keys: [...primaryShift, "\\"],
        },
        {
          description: __("KeyboardShortcuts.ShowOrHideTheSettingsSidebar"),
          keys: [...primaryShift, ","],
        },
      ],
    },
    {
      title: __("KeyboardShortcuts.SelectionShortcuts"),
      shortcuts: [
        {
          description: __("KeyboardShortcuts.SelectAllTextWhenTypingPressAgainToSelectAll"),
          keys: [primary, "A"],
        },
        { description: __("KeyboardShortcuts.ClearSelection"), keys: ["escape"] },
        { description: __("DesignSection.ExitPatternInCanvas"), keys: ["escape"] },
        {
          description: __("KeyboardShortcuts.SelectTextAcrossMultipleBlocks"),
          keys: [shift, "Arrow"],
        },
      ],
    },
    {
      title: __("KeyboardShortcuts.BlockShortcuts"),
      shortcuts: [
        { description: __("KeyboardShortcuts.GroupMultipleBlocks"), keys: [primary, "G"] },
        { description: __("KeyboardShortcuts.CopyTheSelectedBlocks"), keys: [primary, "C"] },
        { description: __("KeyboardShortcuts.CutTheSelectedBlocks"), keys: [primary, "X"] },
        { description: __("KeyboardShortcuts.PasteTheSelectedBlocks"), keys: [primary, "V"] },
        {
          description: __("KeyboardShortcuts.PasteTheCopiedStyleToTheSelectedBlockS"),
          keys: [...primaryAlt, "V"],
        },
        {
          description: __("KeyboardShortcuts.DuplicateTheSelectedBlocks"),
          keys: [...primaryShift, "D"],
        },
        {
          description: __("KeyboardShortcuts.RemoveTheSelectedBlocks"),
          keys: [shift, alt, "Z"],
        },
        {
          description: __("KeyboardShortcuts.InsertANewBlockBeforeTheSelectedBlocks"),
          keys: [control, alt, "T"],
        },
        {
          description: __("KeyboardShortcuts.InsertANewBlockAfterTheSelectedBlocks"),
          keys: [control, alt, "Y"],
        },
        {
          description: __("KeyboardShortcuts.DeleteSelection"),
          keys: ["del"],
          alternatives: [["backspace"]],
        },
        {
          description: __("KeyboardShortcuts.MoveTheSelectedBlocksUp"),
          keys: [control, shift, alt, "T"],
        },
        {
          description: __("KeyboardShortcuts.MoveTheSelectedBlocksDown"),
          keys: [control, shift, alt, "Y"],
        },
        { description: __("Notes.Add"), keys: [...primaryAlt, "M"] },
        { description: __("KeyboardShortcuts.RenameTheSelectedBlock"), keys: [...primaryAlt, "R"] },
        {
          description: __("KeyboardShortcuts.ShowOrHideTheSelectedBlocks"),
          keys: [...primaryShift, "H"],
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
        { description: __("KeyboardShortcuts.NonBreakingSpace"), keys: [...primaryShift, "Space"] },
        { description: __("KeyboardShortcuts.MakeTheSelectedTextBold"), keys: [primary, "B"] },
        { description: __("KeyboardShortcuts.MakeTheSelectedTextItalic"), keys: [primary, "I"] },
        {
          description: __("KeyboardShortcuts.ConvertTheSelectedTextIntoALink"),
          keys: [primary, "K"],
        },
        { description: __("KeyboardShortcuts.RemoveALink"), keys: [...primaryShift, "K"] },
        { description: __("KeyboardShortcuts.UnderlineTheSelectedText"), keys: [primary, "U"] },
        {
          description: __("KeyboardShortcuts.StrikethroughTheSelectedText"),
          keys: [shift, alt, "D"],
        },
        {
          description: __("KeyboardShortcuts.ConvertTheSelectedTextToInlineCode"),
          keys: [shift, alt, "X"],
        },
        {
          description: __("KeyboardShortcuts.TransformTheCurrentHeadingToAParagraph"),
          keys: [shift, alt, "0"],
          alternatives: [[shift, alt, "7"]],
        },
        {
          description: __("KeyboardShortcuts.ConvertTheCurrentParagraphOrHeadingToAHeadingOf"),
          keys: [shift, alt, "1-6"],
        },
      ],
    },
    {
      title: __("KeyboardShortcuts.ListViewShortcuts"),
      shortcuts: [
        { description: __("KeyboardShortcuts.CollapseOtherListItems"), keys: [alt, "L"] },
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
                  {[shortcut.keys, ...(shortcut.alternatives ?? [])].map((keys) => (
                    <kbd
                      class="npe-shortcuts__combination"
                      key={keys.join("+")}
                      aria-label={keys.map((key) => KEY_NAMES[key] ?? key).join(apple ? " " : " + ")}
                    >
                      {keys.map((key, index) => (
                        <Fragment key={key}>
                          {!apple && index > 0 && "+"}
                          <kbd class="npe-shortcuts__key">{key}</kbd>
                        </Fragment>
                      ))}
                    </kbd>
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
