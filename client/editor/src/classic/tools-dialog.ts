import { __ } from "@netpress/editor-sdk";
import { formatShortcutModifiers } from "./format-menu";
import "./tools-dialog.css";

/** 工具弹窗随编辑器一起卸载；原生 dialog 负责限制焦点和响应 Esc。 */
function showDialog(
  trigger: HTMLElement,
  title: string,
  content: HTMLElement,
  onSelect?: (value: string) => void,
): void {
  const dialog = document.createElement("dialog");
  dialog.className = "npc-tools-dialog";
  dialog.setAttribute("aria-label", title);
  const header = document.createElement("header");
  const heading = document.createElement("h2");
  heading.textContent = title;
  const close = document.createElement("button");
  close.type = "button";
  close.textContent = onSelect ? "×" : __("Common.Close");
  close.setAttribute("aria-label", __("Common.Close"));
  close.addEventListener("click", () => dialog.close());
  header.append(heading, close);
  dialog.append(header, content);
  if (onSelect) {
    dialog.classList.add("npc-character-dialog");
    const footer = document.createElement("footer");
    const dismiss = document.createElement("button");
    dismiss.type = "button";
    dismiss.textContent = __("Common.Close");
    dismiss.addEventListener("click", () => dialog.close());
    footer.append(dismiss);
    dialog.append(footer);
  }
  dialog.addEventListener(
    "close",
    () => {
      dialog.remove();
      if (dialog.returnValue && onSelect) {
        onSelect(dialog.returnValue);
      } else {
        trigger.focus();
      }
    },
    { once: true },
  );
  (trigger.closest(".npc-wrap") ?? document.body).append(dialog);
  dialog.showModal();
}

/** TinyMCE 字符面板的可选字符，保留原顺序与英文 Unicode 描述；末行空格不生成按钮。 */
const characters: ReadonlyArray<readonly [string, string]> = [
  ["\u00a0", "no-break space"],
  ["\u00ad", "soft hyphen"],
  ['"', "quotation mark"],
  ["¢", "cent sign"],
  ["€", "euro sign"],
  ["£", "pound sign"],
  ["¥", "yen sign"],
  ["©", "copyright sign"],
  ["®", "registered sign"],
  ["™", "trade mark sign"],
  ["‰", "per mille sign"],
  ["µ", "micro sign"],
  ["·", "middle dot"],
  ["•", "bullet"],
  ["…", "three dot leader"],
  ["′", "minutes / feet"],
  ["″", "seconds / inches"],
  ["§", "section sign"],
  ["¶", "paragraph sign"],
  ["ß", "sharp s / ess-zed"],
  ["‹", "single left-pointing angle quotation mark"],
  ["›", "single right-pointing angle quotation mark"],
  ["«", "left pointing guillemet"],
  ["»", "right pointing guillemet"],
  ["‘", "left single quotation mark"],
  ["’", "right single quotation mark"],
  ["“", "left double quotation mark"],
  ["”", "right double quotation mark"],
  ["‚", "single low-9 quotation mark"],
  ["„", "double low-9 quotation mark"],
  ["<", "less-than sign"],
  [">", "greater-than sign"],
  ["≤", "less-than or equal to"],
  ["≥", "greater-than or equal to"],
  ["–", "en dash"],
  ["—", "em dash"],
  ["¯", "macron"],
  ["‾", "overline"],
  ["¤", "currency sign"],
  ["¦", "broken bar"],
  ["¨", "diaeresis"],
  ["¡", "inverted exclamation mark"],
  ["¿", "turned question mark"],
  ["ˆ", "circumflex accent"],
  ["˜", "small tilde"],
  ["°", "degree sign"],
  ["−", "minus sign"],
  ["±", "plus-minus sign"],
  ["÷", "division sign"],
  ["⁄", "fraction slash"],
  ["×", "multiplication sign"],
  ["¹", "superscript one"],
  ["²", "superscript two"],
  ["³", "superscript three"],
  ["¼", "fraction one quarter"],
  ["½", "fraction one half"],
  ["¾", "fraction three quarters"],
  ["ƒ", "function / florin"],
  ["∫", "integral"],
  ["∑", "n-ary sumation"],
  ["∞", "infinity"],
  ["√", "square root"],
  ["∼", "similar to"],
  ["≅", "approximately equal to"],
  ["≈", "almost equal to"],
  ["≠", "not equal to"],
  ["≡", "identical to"],
  ["∈", "element of"],
  ["∉", "not an element of"],
  ["∋", "contains as member"],
  ["∏", "n-ary product"],
  ["∧", "logical and"],
  ["∨", "logical or"],
  ["¬", "not sign"],
  ["∩", "intersection"],
  ["∪", "union"],
  ["∂", "partial differential"],
  ["∀", "for all"],
  ["∃", "there exists"],
  ["∅", "diameter"],
  ["∇", "backward difference"],
  ["∗", "asterisk operator"],
  ["∝", "proportional to"],
  ["∠", "angle"],
  ["´", "acute accent"],
  ["¸", "cedilla"],
  ["ª", "feminine ordinal indicator"],
  ["º", "masculine ordinal indicator"],
  ["†", "dagger"],
  ["‡", "double dagger"],
  ["À", "A - grave"],
  ["Á", "A - acute"],
  ["Â", "A - circumflex"],
  ["Ã", "A - tilde"],
  ["Ä", "A - diaeresis"],
  ["Å", "A - ring above"],
  ["Ā", "A - macron"],
  ["Æ", "ligature AE"],
  ["Ç", "C - cedilla"],
  ["È", "E - grave"],
  ["É", "E - acute"],
  ["Ê", "E - circumflex"],
  ["Ë", "E - diaeresis"],
  ["Ē", "E - macron"],
  ["Ì", "I - grave"],
  ["Í", "I - acute"],
  ["Î", "I - circumflex"],
  ["Ï", "I - diaeresis"],
  ["Ī", "I - macron"],
  ["Ð", "ETH"],
  ["Ñ", "N - tilde"],
  ["Ò", "O - grave"],
  ["Ó", "O - acute"],
  ["Ô", "O - circumflex"],
  ["Õ", "O - tilde"],
  ["Ö", "O - diaeresis"],
  ["Ø", "O - slash"],
  ["Ō", "O - macron"],
  ["Œ", "ligature OE"],
  ["Š", "S - caron"],
  ["Ù", "U - grave"],
  ["Ú", "U - acute"],
  ["Û", "U - circumflex"],
  ["Ü", "U - diaeresis"],
  ["Ū", "U - macron"],
  ["Ý", "Y - acute"],
  ["Ÿ", "Y - diaeresis"],
  ["Ȳ", "Y - macron"],
  ["Þ", "THORN"],
  ["à", "a - grave"],
  ["á", "a - acute"],
  ["â", "a - circumflex"],
  ["ã", "a - tilde"],
  ["ä", "a - diaeresis"],
  ["å", "a - ring above"],
  ["ā", "a - macron"],
  ["æ", "ligature ae"],
  ["ç", "c - cedilla"],
  ["è", "e - grave"],
  ["é", "e - acute"],
  ["ê", "e - circumflex"],
  ["ë", "e - diaeresis"],
  ["ē", "e - macron"],
  ["ì", "i - grave"],
  ["í", "i - acute"],
  ["î", "i - circumflex"],
  ["ï", "i - diaeresis"],
  ["ī", "i - macron"],
  ["ð", "eth"],
  ["ñ", "n - tilde"],
  ["ò", "o - grave"],
  ["ó", "o - acute"],
  ["ô", "o - circumflex"],
  ["õ", "o - tilde"],
  ["ö", "o - diaeresis"],
  ["ø", "o slash"],
  ["ō", "o macron"],
  ["œ", "ligature oe"],
  ["š", "s - caron"],
  ["ù", "u - grave"],
  ["ú", "u - acute"],
  ["û", "u - circumflex"],
  ["ü", "u - diaeresis"],
  ["ū", "u - macron"],
  ["ý", "y - acute"],
  ["þ", "thorn"],
  ["ÿ", "y - diaeresis"],
  ["ȳ", "y - macron"],
  ["Α", "Alpha"],
  ["Β", "Beta"],
  ["Γ", "Gamma"],
  ["Δ", "Delta"],
  ["Ε", "Epsilon"],
  ["Ζ", "Zeta"],
  ["Η", "Eta"],
  ["Θ", "Theta"],
  ["Ι", "Iota"],
  ["Κ", "Kappa"],
  ["Λ", "Lambda"],
  ["Μ", "Mu"],
  ["Ν", "Nu"],
  ["Ξ", "Xi"],
  ["Ο", "Omicron"],
  ["Π", "Pi"],
  ["Ρ", "Rho"],
  ["Σ", "Sigma"],
  ["Τ", "Tau"],
  ["Υ", "Upsilon"],
  ["Φ", "Phi"],
  ["Χ", "Chi"],
  ["Ψ", "Psi"],
  ["Ω", "Omega"],
  ["α", "alpha"],
  ["β", "beta"],
  ["γ", "gamma"],
  ["δ", "delta"],
  ["ε", "epsilon"],
  ["ζ", "zeta"],
  ["η", "eta"],
  ["θ", "theta"],
  ["ι", "iota"],
  ["κ", "kappa"],
  ["λ", "lambda"],
  ["μ", "mu"],
  ["ν", "nu"],
  ["ξ", "xi"],
  ["ο", "omicron"],
  ["π", "pi"],
  ["ρ", "rho"],
  ["ς", "final sigma"],
  ["σ", "sigma"],
  ["τ", "tau"],
  ["υ", "upsilon"],
  ["φ", "phi"],
  ["χ", "chi"],
  ["ψ", "psi"],
  ["ω", "omega"],
  ["ℵ", "alef symbol"],
  ["ϖ", "pi symbol"],
  ["ℜ", "real part symbol"],
  ["ϒ", "upsilon - hook symbol"],
  ["℘", "Weierstrass p"],
  ["ℑ", "imaginary part"],
  ["←", "leftwards arrow"],
  ["↑", "upwards arrow"],
  ["→", "rightwards arrow"],
  ["↓", "downwards arrow"],
  ["↔", "left right arrow"],
  ["↵", "carriage return"],
  ["⇐", "leftwards double arrow"],
  ["⇑", "upwards double arrow"],
  ["⇒", "rightwards double arrow"],
  ["⇓", "downwards double arrow"],
  ["⇔", "left right double arrow"],
  ["∴", "therefore"],
  ["⊂", "subset of"],
  ["⊃", "superset of"],
  ["⊄", "not a subset of"],
  ["⊆", "subset of or equal to"],
  ["⊇", "superset of or equal to"],
  ["⊕", "circled plus"],
  ["⊗", "circled times"],
  ["⊥", "perpendicular"],
  ["⋅", "dot operator"],
  ["⌈", "left ceiling"],
  ["⌉", "right ceiling"],
  ["⌊", "left floor"],
  ["⌋", "right floor"],
  ["〈", "left-pointing angle bracket"],
  ["〉", "right-pointing angle bracket"],
  ["◊", "lozenge"],
  ["♠", "black spade suit"],
  ["♣", "black club suit"],
  ["♥", "black heart suit"],
  ["♦", "black diamond suit"],
  ["\u2002", "en space"],
  ["\u2003", "em space"],
  ["\u2009", "thin space"],
  ["\u200c", "zero width non-joiner"],
  ["\u200d", "zero width joiner"],
  ["\u200e", "left-to-right mark"],
  ["\u200f", "right-to-left mark"],
];

/** 选择字符后交给编辑器插入，取消时回到工具条。 */
export function showCharacterDialog(trigger: HTMLElement, onSelect: (char: string) => void): void {
  const content = document.createElement("div");
  content.className = "npc-characters";
  const grid = document.createElement("div");
  grid.className = "npc-characters__grid";
  const preview = document.createElement("div");
  preview.className = "npc-characters__preview";
  const symbol = document.createElement("div");
  const description = document.createElement("div");
  preview.append(symbol, description);
  const buttons = characters.map(([char, name], index) => {
    const button = document.createElement("button");
    button.type = "button";
    button.tabIndex = index === 0 ? 0 : -1;
    button.title = name;
    button.textContent = char;
    if (/^[\s\u00ad\u200c-\u200f]$/u.test(char)) button.setAttribute("aria-label", name);
    button.addEventListener("click", (event) => {
      if (event.ctrlKey) {
        onSelect(char);
        button.focus();
      } else {
        button.closest("dialog")?.close(char);
      }
    });
    return button;
  });
  function updatePreview(target: EventTarget | null) {
    if (target instanceof HTMLButtonElement) {
      symbol.textContent = target.textContent;
      description.textContent = target.title;
    }
  }
  grid.append(...buttons);
  // 补齐 25 列的表格外观；末行空白不参与选择或键盘导航。
  const remainder = (25 - (buttons.length % 25)) % 25;
  for (let index = 0; index < remainder; index++) grid.append(document.createElement("span"));
  grid.addEventListener("pointerover", (event) => updatePreview(event.target));
  grid.addEventListener("focusin", (event) => {
    if (!(event.target instanceof HTMLButtonElement)) return;
    grid.querySelector<HTMLButtonElement>('[tabindex="0"]')?.setAttribute("tabindex", "-1");
    event.target.tabIndex = 0;
    updatePreview(event.target);
  });
  grid.addEventListener("keydown", (event) => {
    const index = buttons.indexOf(event.target as HTMLButtonElement);
    if (index < 0) return;
    const columns = getComputedStyle(grid).gridTemplateColumns.split(" ").length;
    const offsets: Record<string, number> = {
      ArrowLeft: -1,
      ArrowRight: 1,
      ArrowUp: -columns,
      ArrowDown: columns,
      Home: -index,
      End: buttons.length - 1 - index,
    };
    const offset = offsets[event.key];
    if (offset === undefined) return;
    event.preventDefault();
    buttons[Math.min(buttons.length - 1, Math.max(0, index + offset))]?.focus();
  });
  content.append(grid, preview);
  showDialog(trigger, __("Main.SpecialCharacter"), content, onSelect);
}

/** 仅列出经典可视化视图已绑定的按键，修饰键与段落格式菜单一致。 */
export function showShortcutsDialog(trigger: HTMLElement): void {
  const mod = formatShortcutModifiers === "Ctrl+Alt" ? "⌘" : "Ctrl";
  const shortcuts = [
    [__("Main.Bold"), `${mod}+B`],
    [__("Main.Italic"), `${mod}+I`],
    [__("Linktoolbar.InsertEditLink"), `${mod}+K`],
    [__("Header.Undo"), `${mod}+Z`],
    [__("Header.Redo"), `${mod}+Shift+Z`],
    [__("Toolsdialog.InsertALineBreak"), "Shift+Enter"],
    [__("Toolsdialog.IncreaseListIndent"), "Tab"],
    [__("Toolsdialog.DecreaseListIndent"), "Shift+Tab"],
    [__("Toolsdialog.Headings"), `${formatShortcutModifiers}+1–6`],
    [__("Commands.Paragraph"), `${formatShortcutModifiers}+7`],
  ] as const;
  const list = document.createElement("dl");
  list.className = "npc-shortcuts";
  for (const [action, shortcut] of shortcuts) {
    const label = document.createElement("dt");
    label.textContent = action;
    const keys = document.createElement("dd");
    const key = document.createElement("kbd");
    key.textContent = shortcut;
    keys.append(key);
    list.append(label, keys);
  }
  showDialog(trigger, __("CommandPalette.KeyboardShortcuts"), list);
}
