import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const { init } = await import("./sidebar");

interface Fake {
  navigateTo: ReturnType<typeof vi.fn<(url: string) => void>>;
  listeners: Map<string, Set<() => void>>;
  update: (() => Promise<void>) | null;
}

let fake: Fake;

function menu(extra = ""): void {
  document.body.innerHTML = `
    <div class="np-app"><div class="np-body">
      <nav class="np-menu" data-np-sidebar><ul class="np-menu__list">
        <li class="np-menu__top has-sub" data-np-nav="pages"><a class="np-menu__link" id="pages" href="/admin/content/page">页面</a></li>
      </ul></nav>
      <div class="np-content">${extra}<a id="body-link" href="/admin/users">用户</a></div>
    </div></div>`;
}

function click(id: string, init: MouseEventInit = {}): MouseEvent {
  const event = new MouseEvent("click", { bubbles: true, cancelable: true, button: 0, ...init });
  document.getElementById(id)!.dispatchEvent(event);
  return event;
}

describe("左侧菜单换页的视图过渡", () => {
  beforeEach(() => {
    fake = { navigateTo: vi.fn<(url: string) => void>(), listeners: new Map(), update: null };
    window.Blazor = {
      navigateTo: fake.navigateTo,
      addEventListener: (type, handler) => {
        fake.listeners.set(type, (fake.listeners.get(type) ?? new Set()).add(handler));
      },
      removeEventListener: (type, handler) => fake.listeners.get(type)?.delete(handler),
    };
    document.startViewTransition = ((update: () => Promise<void>) => {
      fake.update = update;
      return { ready: Promise.resolve(), finished: Promise.resolve(), updateCallbackDone: Promise.resolve(), skipTransition: () => undefined };
    }) as unknown as typeof document.startViewTransition;
    window.matchMedia = ((query: string) => ({ matches: false, media: query })) as unknown as typeof window.matchMedia;
    init();
  });

  afterEach(() => {
    delete window.Blazor;
    vi.useRealTimers();
  });

  it("点菜单链接：在过渡里走增强导航，新页面换上（enhancedload）才放行", async () => {
    menu();
    const event = click("pages");
    expect(event.defaultPrevented).toBe(true);
    expect(fake.update).not.toBeNull();

    let settled = false;
    const done = fake.update!().then(() => {
      settled = true;
    });
    expect(fake.navigateTo).toHaveBeenCalledWith(new URL("/admin/content/page", location.href).href);
    await Promise.resolve();
    expect(settled).toBe(false);

    for (const handler of [...(fake.listeners.get("enhancedload") ?? [])]) {
      handler();
    }

    await done;
    expect(settled).toBe(true);
    expect(fake.listeners.get("enhancedload")?.size ?? 0).toBe(0);
  });

  it("新页面迟迟不来：到时间也放行", async () => {
    vi.useFakeTimers();
    menu();
    click("pages");
    const done = fake.update!();
    vi.advanceTimersByTime(3000);
    await expect(done).resolves.toBeUndefined();
  });

  it("带修饰键、主区的链接、有未保存改动、减少动态效果时不接管", () => {
    menu(`<form data-np-confirm-leave></form>`);
    expect(click("pages", { ctrlKey: true }).defaultPrevented).toBe(false);
    expect(click("body-link").defaultPrevented).toBe(false);

    document.querySelector("form")!.setAttribute("data-np-dirty", "");
    expect(click("pages").defaultPrevented).toBe(false);
    document.querySelector("form")!.removeAttribute("data-np-dirty");

    window.matchMedia = ((query: string) => ({ matches: query.includes("reduce"), media: query })) as unknown as typeof window.matchMedia;
    expect(click("pages").defaultPrevented).toBe(false);
    expect(fake.navigateTo).not.toHaveBeenCalled();
  });
});
