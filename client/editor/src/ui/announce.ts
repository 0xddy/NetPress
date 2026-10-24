/**
 * 屏幕阅读器播报：一个 aria-live 区，选中 / 移动 / 删除 / 插入之后说一句。
 * 同一句连说两次要先清空再写，否则读屏软件认为没变。
 */

/** 播报器。 */
export interface Announcer {
  announce(text: string): void;
  destroy(): void;
}

/** 在根元素里放一个 live region。 */
export function createAnnouncer(root: HTMLElement): Announcer {
  const region = document.createElement("div");
  region.className = "npe-live np-sr";
  region.setAttribute("aria-live", "polite");
  region.setAttribute("aria-atomic", "true");
  root.appendChild(region);
  let timer: ReturnType<typeof setTimeout> | null = null;
  return {
    announce(text) {
      region.textContent = "";
      if (timer) clearTimeout(timer);
      timer = setTimeout(() => {
        region.textContent = text;
      }, 30);
    },
    destroy() {
      if (timer) clearTimeout(timer);
      region.remove();
    },
  };
}
