/** 与 SDK InlineMath 一致，只保留无交互、无外部资源的 MathML 表达。 */
import { blockCssDeclarations } from "./block-css";

const NS = "http://www.w3.org/1998/Math/MathML";
const ELEMENTS = new Set(
  "semantics annotation mi mn mo mtext ms mspace mrow mfrac msqrt mroot mstyle merror mpadded mphantom mfenced menclose msub msup msubsup munder mover munderover mmultiscripts mprescripts none mtable mtr mlabeledtr mtd".split(
    " ",
  ),
);
const PRESENTATION = new Set(
  "accent accentunder align bevelled close columnalign columnlines columnspacing columnspan columnwidth depth displaystyle fence form frame framespacing height largeop linethickness lspace mathbackground mathcolor mathsize mathvariant maxsize minsize movablelimits notation open rowalign rowlines rowspacing rowspan rspace scriptlevel separator separators stretchy symmetric voffset width".split(
    " ",
  ),
);
export interface InlineMathAttrs {
  readonly latex: string;
  readonly mathML: string;
}
function clean(root: Element, latex: unknown, blockStyles = false): InlineMathAttrs | null {
  if (
    typeof latex !== "string" ||
    latex.length > 4096 ||
    root.localName !== "math" ||
    ![NS, "", null].includes(root.namespaceURI)
  )
    return null;
  const output = document.createElementNS(NS, "math");
  let count = 0;
  const visit = (source: Element, target: Element, depth: number): boolean => {
    if (depth > 32) return false;
    for (const child of source.childNodes) {
      if (++count > 1024) return false;
      if (child.nodeType === Node.TEXT_NODE) {
        target.appendChild(document.createTextNode(child.textContent ?? ""));
        continue;
      }
      if (
        !(child instanceof Element) ||
        ![NS, "", null].includes(child.namespaceURI) ||
        !ELEMENTS.has(child.localName)
      )
        continue;
      if (
        child.localName === "annotation" &&
        child.getAttribute("encoding") !== "application/x-tex"
      )
        continue;
      const element = document.createElementNS(NS, child.localName);
      if (child.localName === "annotation") {
        element.setAttribute("encoding", "application/x-tex");
        element.textContent = Array.from(child.childNodes)
          .filter((part) => part.nodeType === Node.TEXT_NODE)
          .map((part) => part.textContent ?? "")
          .join("");
      } else {
        for (const attr of child.attributes) {
          const style = blockStyles && attr.localName === "style" && !attr.namespaceURI ? blockCssDeclarations(attr.value) : null;
          if (style !== null) element.setAttribute("style", style);
          else if (
            !attr.namespaceURI &&
            PRESENTATION.has(attr.localName) &&
            attr.value.length <= 128 &&
            /^[A-Za-z0-9 +.#,%/-]*$/.test(attr.value)
          )
            element.setAttribute(attr.localName, attr.value);
        }
        if (!visit(child, element, depth + 1)) return false;
      }
      target.appendChild(element);
    }
    return true;
  };
  return visit(root, output, 0) ? { latex, mathML: output.innerHTML } : null;
}
export function inlineMathAttrs(element: Element): InlineMathAttrs | null {
  if (element.outerHTML.length > 65536 || !element.hasAttribute("data-latex")) return null;
  return clean(element, element.getAttribute("data-latex"));
}
export function normalizeInlineMath(latex: unknown, mathML: unknown): InlineMathAttrs | null {
  return normalizeMath(latex, mathML, false);
}
/** 独立公式保留矩阵间距及颜色等已通过无资源 CSS 白名单的原生样式。 */
export function normalizeBlockMath(latex: unknown, mathML: unknown): InlineMathAttrs | null {
  return normalizeMath(latex, mathML, true);
}
function normalizeMath(latex: unknown, mathML: unknown, blockStyles: boolean): InlineMathAttrs | null {
  if (typeof mathML !== "string" || mathML.length > 65536) return null;
  const template = document.createElement("template");
  template.innerHTML = `<math>${mathML}</math>`;
  const root = template.content.firstElementChild;
  if (!root || template.content.childNodes.length !== 1) return null;
  const result = clean(root, latex, blockStyles);
  if (!result) return null;
  root.innerHTML = result.mathML;
  root.setAttribute("data-latex", result.latex);
  return root.outerHTML.length <= 65536 ? result : null;
}
export function inlineMathDOM(attrs: InlineMathAttrs): Element {
  attrs = normalizeInlineMath(attrs.latex, attrs.mathML) ?? { latex: "", mathML: "" };
  const template = document.createElement("template");
  template.innerHTML = `<math>${attrs.mathML}</math>`;
  const root = template.content.firstElementChild!;
  root.setAttribute("data-latex", attrs.latex);
  return root;
}
