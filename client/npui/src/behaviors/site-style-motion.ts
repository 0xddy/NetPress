const clipProperty = "--np-style-motion-clip";
let activeScreen: ViewTransition | undefined;

/** 样式侧栏只快照内页，表单、草稿和预览保持原有实例。 */
export function changeStyleScreen(form: HTMLFormElement, back: boolean, update: () => void, animate = true): void {
  const root = document.documentElement;
  if (activeScreen) {
    activeScreen.skipTransition();
    activeScreen = undefined;
    root.style.removeProperty(clipProperty);
  }
  const screen = form.querySelector("[data-site-style-screen]");
  if (!animate || typeof document.startViewTransition !== "function" ||
    !CSS.supports("selector(:active-view-transition-type(np-style-screen))") ||
    !matchMedia("(prefers-reduced-motion: no-preference)").matches ||
    !screen?.parentElement || !screen.getClientRects().length) {
    update();
    return;
  }

  const controls = screen.parentElement;
  const transition = document.startViewTransition({
    types: ["np-style-screen", back ? "np-style-back" : "np-style-next"],
    update: () => {
      if (!form.isConnected || activeScreen !== transition) return;
      update();
      // 快照在文档顶层绘制，限制在侧栏的可滚动区域与底部操作之间。
      const { top, right, bottom, left } = controls.getBoundingClientRect();
      const screenTop = screen.getBoundingClientRect().top;
      const actionsTop = controls.querySelector(".pg-design__actions")?.getBoundingClientRect().top ?? bottom;
      const insets = [Math.max(top, screenTop), innerWidth - right, innerHeight - Math.min(bottom, actionsTop), left];
      root.style.setProperty(clipProperty, `inset(${insets.map((value) => `${Math.max(0, value)}px`).join(" ")})`);
    },
  });
  activeScreen = transition;
  void transition.ready.catch(() => { /* 跳过快照时仍由浏览器调用更新。 */ });
  const clear = () => {
    if (activeScreen === transition) {
      activeScreen = undefined;
      root.style.removeProperty(clipProperty);
    }
  };
  void transition.finished.then(clear, clear);
}
