// 文件树（照 WordPress theme-plugin-editor.js 的 TreeLinks / TreeitemLink，即 W3C ARIA「用作文件浏览的树」）。
// 挂载：ul[role="tree"][data-np-tree]。目录是 li[role="treeitem"][aria-expanded]（第一个子元素是标签，后面 ul[role="group"]），
// 文件是 a[role="treeitem"]。服务端把目录都渲染成展开（没有脚本时全都看得见）；脚本初始化时全部收起、只展开当前文件的上级目录，
// 把当前文件滚进树的可视区，并做漫游 tabindex（整棵树只有一个 tabindex=0）。
// 键盘：↑ / ↓ 上一个 / 下一个看得见的项；→ 展开目录（已展开时到第一个子项）；← 收起目录（文件或已收起时到上级目录）；
// Home / End 第一个 / 最后一个；回车 / 空格开合目录（文件上回车照常打开链接）；* 展开同级的全部目录；打字母跳到下一个以它开头的项。
// 鼠标点目录标签开合。

import { closestFrom } from "./util";

const READY = "data-np-tree-ready";

/** 装上（幂等；新换进来的树也会初始化）。 */
export function init(): void {
  for (const tree of document.querySelectorAll<HTMLElement>("[role='tree'][data-np-tree]")) {
    if (tree.hasAttribute(READY)) {
      continue;
    }

    tree.setAttribute(READY, "");
    setup(tree);
  }
}

function items(tree: HTMLElement): HTMLElement[] {
  return [...tree.querySelectorAll<HTMLElement>("[role='treeitem']")];
}

function isFolder(item: HTMLElement): boolean {
  return item.hasAttribute("aria-expanded");
}

function visible(tree: HTMLElement, item: HTMLElement): boolean {
  for (let parent = item.parentElement; parent !== null && parent !== tree; parent = parent.parentElement) {
    if (parent.getAttribute("aria-expanded") === "false") {
      return false;
    }
  }

  return true;
}

function visibleItems(tree: HTMLElement): HTMLElement[] {
  return items(tree).filter((item) => visible(tree, item));
}

function labelOf(item: HTMLElement): HTMLElement {
  return isFolder(item) ? (item.firstElementChild as HTMLElement | null) ?? item : item;
}

function parentFolder(tree: HTMLElement, item: HTMLElement): HTMLElement | null {
  const folder = item.parentElement?.closest<HTMLElement>("[role='treeitem'][aria-expanded]") ?? null;
  return folder !== null && tree.contains(folder) ? folder : null;
}

/** 让某一项拿到焦点（只有它 tabindex=0）。 */
export function focusItem(tree: HTMLElement, item: HTMLElement): void {
  for (const other of items(tree)) {
    other.tabIndex = other === item ? 0 : -1;
  }

  item.focus();
}

function setup(tree: HTMLElement): void {
  const all = items(tree);
  if (all.length === 0) {
    return;
  }

  // 全部收起，再展开当前文件的上级（WordPress initFileBrowser）
  for (const item of all) {
    if (isFolder(item)) {
      item.setAttribute("aria-expanded", "false");
    }

    item.tabIndex = -1;
  }

  const current = tree.querySelector<HTMLElement>("[role='treeitem'][aria-current]");
  for (let folder = current === null ? null : parentFolder(tree, current); folder !== null; folder = parentFolder(tree, folder)) {
    folder.setAttribute("aria-expanded", "true");
  }

  (current ?? all[0])!.tabIndex = 0;
  if (current !== null) {
    scrollIntoTree(tree, current);
  }

  tree.addEventListener("keydown", (event) => onKeyDown(tree, event));
  tree.addEventListener("click", (event) => onClick(tree, event));
  tree.addEventListener("focusin", (event) => toggleFocus(event, true));
  tree.addEventListener("focusout", (event) => toggleFocus(event, false));
}

/** 只滚树自己的滚动框，不动整页。 */
function scrollIntoTree(tree: HTMLElement, item: HTMLElement): void {
  const box = tree.closest<HTMLElement>("[data-np-tree-scroll]") ?? tree;
  const top = item.getBoundingClientRect().top - box.getBoundingClientRect().top + box.scrollTop;
  if (top < box.scrollTop || top + item.offsetHeight > box.scrollTop + box.clientHeight) {
    box.scrollTop = Math.max(0, top - box.clientHeight / 2);
  }
}

function toggleFocus(event: FocusEvent, on: boolean): void {
  const item = closestFrom(event.target, "[role='treeitem']");
  if (item !== null && isFolder(item) && event.target === item) {
    labelOf(item).classList.toggle("is-focus", on);
  }
}

function setExpanded(tree: HTMLElement, folder: HTMLElement, open: boolean): void {
  folder.setAttribute("aria-expanded", open ? "true" : "false");
  // 收起时焦点若在里面，移到这个目录
  if (!open && folder.contains(document.activeElement) && document.activeElement !== folder) {
    focusItem(tree, folder);
  }
}

function onClick(tree: HTMLElement, event: MouseEvent): void {
  const item = closestFrom(event.target, "[role='treeitem']");
  if (item === null || !isFolder(item)) {
    return;
  }

  // 只认点在目录本身或它的标签上（点子项不算）
  if (event.target !== item && closestFrom(event.target, "[role='treeitem']") === item && labelOf(item).contains(event.target as Node)) {
    setExpanded(tree, item, item.getAttribute("aria-expanded") !== "true");
    focusItem(tree, item);
  } else if (event.target === item) {
    setExpanded(tree, item, item.getAttribute("aria-expanded") !== "true");
  }
}

function onKeyDown(tree: HTMLElement, event: KeyboardEvent): void {
  if (event.altKey || event.ctrlKey || event.metaKey) {
    return;
  }

  const item = event.target instanceof HTMLElement && event.target.getAttribute("role") === "treeitem" ? event.target : null;
  if (item === null) {
    return;
  }

  const list = visibleItems(tree);
  const index = list.indexOf(item);
  const folder = isFolder(item);
  const expanded = item.getAttribute("aria-expanded") === "true";
  let handled = true;
  switch (event.key) {
    case "ArrowDown":
      if (list[index + 1] !== undefined) {
        focusItem(tree, list[index + 1]!);
      }

      break;
    case "ArrowUp":
      if (index > 0) {
        focusItem(tree, list[index - 1]!);
      }

      break;
    case "ArrowRight":
      if (folder) {
        if (expanded) {
          if (list[index + 1] !== undefined) {
            focusItem(tree, list[index + 1]!);
          }
        } else {
          setExpanded(tree, item, true);
        }
      }

      break;
    case "ArrowLeft":
      if (folder && expanded) {
        setExpanded(tree, item, false);
      } else {
        const parent = parentFolder(tree, item);
        if (parent !== null) {
          focusItem(tree, parent);
        } else {
          handled = false;
        }
      }

      break;
    case "Home":
      focusItem(tree, list[0]!);
      break;
    case "End":
      focusItem(tree, list[list.length - 1]!);
      break;
    case "Enter":
    case " ":
      if (folder) {
        setExpanded(tree, item, !expanded);
      } else if (event.key === "Enter") {
        // 文件是链接：回车照常打开
        handled = false;
      }

      break;
    case "*":
      for (const sibling of items(tree)) {
        if (isFolder(sibling) && parentFolder(tree, sibling) === parentFolder(tree, item)) {
          sibling.setAttribute("aria-expanded", "true");
        }
      }

      break;
    default:
      if (event.key.length === 1 && /\S/.test(event.key)) {
        typeAhead(tree, item, event.key.toLowerCase());
      } else {
        handled = false;
      }
  }

  if (handled) {
    event.preventDefault();
    event.stopPropagation();
  }
}

/** 打字母：从当前项往后找第一个以它开头的看得见的项，找不到再从头找。 */
function typeAhead(tree: HTMLElement, item: HTMLElement, char: string): void {
  const all = items(tree);
  const start = all.indexOf(item) + 1;
  const order = [...all.slice(start), ...all.slice(0, start)];
  const match = order.find((candidate) => visible(tree, candidate) && labelOf(candidate).textContent?.trim().toLowerCase().startsWith(char) === true);
  if (match !== undefined) {
    focusItem(tree, match);
  }
}
