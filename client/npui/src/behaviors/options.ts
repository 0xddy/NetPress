// 设置页（WordPress options-general.php 等）的小交互：
// - input[data-np-site-title="<站点地址>"]：输入时把管理栏的站点名（.np-ab__site）当场换成输入的值（options_general_add_js 的 #blogname）：
//   去掉首尾空白，超过 40 个字截断并加「…」；空了就显示站点地址（去掉 http(s):// 与 www.）。
// - [data-np-canonical="<地址>"]：页面载入后用 history.replaceState 把地址栏换成它（wp_admin_canonical_url：去掉 settings-updated 这类只用一次的参数，
//   刷新时不再出「设置已保存。」），保留 # 后面的部分。

let installed = false;

/** 管理栏站点名最多显示几个字（同 WordPress）。 */
export const TITLE_MAX = 40;

/** 装上（幂等）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("input", onInput);
  }

  const canonical = document.querySelector<HTMLElement>("[data-np-canonical]")?.dataset["npCanonical"];
  if (canonical !== undefined && canonical.length > 0) {
    const target = canonical + window.location.hash;
    if (window.location.pathname + window.location.search + window.location.hash !== target) {
      history.replaceState(history.state, "", target);
    }
  }
}

/** 管理栏里显示的站点名。 */
export function barTitle(value: string, home: string): string {
  let title = value.trim() || home.replace(/^(https?:\/\/)?(www\.)?/, "");
  if (title.length > TITLE_MAX) {
    title = `${title.substring(0, TITLE_MAX)}…`;
  }

  return title;
}

function onInput(event: Event): void {
  const field = event.target;
  if (!(field instanceof HTMLInputElement) || !field.hasAttribute("data-np-site-title")) {
    return;
  }

  const label = document.querySelector(".np-ab__site");
  if (label !== null) {
    label.textContent = barTitle(field.value, field.dataset["npSiteTitle"] ?? "");
  }
}
