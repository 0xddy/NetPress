const card = "button:is([data-np-style-book-section], [data-np-style-book-block])";

function visibleCards(book: HTMLElement): HTMLButtonElement[] {
  return [...book.querySelectorAll<HTMLButtonElement>(card)].filter((button) =>
    !button.disabled && !button.closest("[hidden]"));
}

/** 样式样例组以 Tab 进入，组内用方向键在可见样例间导航。 */
export function syncStyleBookKeys(book: HTMLElement, preferred?: HTMLButtonElement): void {
  const visible = visibleCards(book);
  const current = preferred ?? visible.find((button) => button.tabIndex === 0) ?? visible[0];
  for (const button of book.querySelectorAll<HTMLButtonElement>(card)) button.tabIndex = button === current ? 0 : -1;
}

export function initStyleBookKeys(book: HTMLElement): void {
  book.addEventListener("focusin", (event) => {
    // iframe 的元素与事件来自另一份文档。
    const button = (event.target as Element | null)?.closest<HTMLButtonElement>(card);
    if (button) syncStyleBookKeys(book, button);
  });
  book.addEventListener("keydown", (event) => {
    if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
    const button = (event.target as Element | null)?.closest<HTMLButtonElement>(card);
    if (!button) return;
    const visible = visibleCards(book);
    const index = visible.indexOf(button);
    const next = { ArrowUp: index - 1, ArrowLeft: index - 1, ArrowDown: index + 1, ArrowRight: index + 1,
      Home: 0, End: visible.length - 1 }[event.key];
    if (next === undefined || index < 0) return;
    event.preventDefault();
    visible[(next + visible.length) % visible.length]?.focus();
  });
}
