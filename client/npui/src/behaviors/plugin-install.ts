// 安装插件页（照 WordPress plugin-install.php：plugin-install.js + updates.js + common.js）。
// - [data-np-upload-toggle="<上传区 id>"]（标题旁「上传插件」）：有脚本时是开关按钮（role=button、aria-expanded），就地显示 / 藏起上传区，不跳页、没有动画。
// - form[data-np-upload-form]：没选文件时「立即安装」灰掉（common.js 的 wp-upload-form）。
// - [data-np-plugin-install="id"]（卡片上的「立即安装」）：Ajax 装（缺省选项：最新稳定版、查漏洞库、不启用），按钮依次是
//   「正在安装…」（转圈）→「已安装！」（对勾，灰掉）→ 1 秒后换成主按钮「启用」（卡片里预先放好的 [data-np-plugin-activate] 提交按钮，长操作）；
//   失败时按钮写「安装失败」并灰掉，卡片底部出一条可关闭的错误提示（审计能强制越过的，提示里给「安装选项」链接去带选项的对话框）。读屏逐步播报。
// - [data-np-plugin-card-update="id"]（卡片上的「马上更新」）：点击即刻通过 Ajax 下载并更新到卡片对应的最新版本，按钮依次是
//   「正在更新…」（转圈）→「已更新！」（对勾，灰掉，同时刷新底部已安装版本号与顶部更新角标）；失败时在卡片底部出可关闭错误提示并允许重试。

import { __, sprintf } from "@netpress/i18n";

import { beginUpdating, decrementUpdates, endUpdating, enqueue, post } from "./plugins";
import { speak } from "./speak";
import { closestFrom, make } from "./util";

let installed = false;

/** 装上（幂等）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("change", onChange);
  }

  for (const toggle of document.querySelectorAll<HTMLElement>("[data-np-upload-toggle]")) {
    const target = document.getElementById(toggle.dataset["npUploadToggle"] ?? "");
    if (target !== null) {
      toggle.setAttribute("role", "button");
      toggle.setAttribute("aria-expanded", target.hidden ? "false" : "true");
      toggle.setAttribute("aria-controls", target.id);
    }
  }

  for (const form of document.querySelectorAll<HTMLFormElement>("form[data-np-upload-form]")) {
    syncUpload(form);
  }
}

/** 没选文件就灰掉提交按钮。 */
function syncUpload(form: HTMLFormElement): void {
  const empty = [...form.querySelectorAll<HTMLInputElement>("input[type='file']")].every(
    (input) => input.value.length === 0,
  );
  for (const button of form.querySelectorAll<HTMLButtonElement>(
    "button[type='submit'], input[type='submit']",
  )) {
    button.disabled = empty;
  }
}

function onChange(event: Event): void {
  const form = closestFrom<HTMLFormElement>(event.target, "form[data-np-upload-form]");
  if (form !== null && event.target instanceof HTMLInputElement && event.target.type === "file") {
    syncUpload(form);
  }
}

function onClick(event: MouseEvent): void {
  if (
    event.defaultPrevented ||
    event.button !== 0 ||
    event.ctrlKey ||
    event.metaKey ||
    event.shiftKey ||
    event.altKey
  ) {
    return;
  }

  const toggle = closestFrom(event.target, "[data-np-upload-toggle]");
  if (toggle !== null) {
    const target = document.getElementById(toggle.dataset["npUploadToggle"] ?? "");
    if (target !== null) {
      event.preventDefault();
      target.hidden = !target.hidden;
      toggle.setAttribute("aria-expanded", target.hidden ? "false" : "true");
    }

    return;
  }

  const button = closestFrom(event.target, "[data-np-plugin-install]");
  if (button !== null) {
    event.preventDefault();
    if (button.getAttribute("aria-disabled") !== "true") {
      void install(button);
    }

    return;
  }

  const updateButton = closestFrom(event.target, "[data-np-plugin-card-update]");
  if (updateButton !== null) {
    event.preventDefault();
    if (updateButton.getAttribute("aria-disabled") !== "true") {
      void updateCard(updateButton);
    }
  }
}

function setButton(
  button: HTMLElement,
  state: "installing" | "installed" | "failed",
  text: string,
  label: string,
  disableOnFailed = true,
): void {
  button.classList.remove("is-updating", "is-installed", "is-failed");
  button.classList.add(
    state === "installing" ? "is-updating" : state === "installed" ? "is-installed" : "is-failed",
  );
  const slot = button.querySelector<HTMLElement>("[data-np-button-text]") ?? button;
  slot.textContent = text;
  button.setAttribute("aria-label", label);
  if (state === "installed" || (state === "failed" && disableOnFailed)) {
    button.setAttribute("aria-disabled", "true");
  }
}

async function install(button: HTMLElement): Promise<void> {
  if (button.classList.contains("is-updating")) {
    return;
  }

  const id = button.dataset["npPluginInstall"] ?? "";
  const name = button.dataset["name"] ?? id;
  const card = button.closest<HTMLElement>("[data-np-card]");
  card?.querySelector("[data-np-card-error]")?.remove();
  card?.classList.remove("is-failed");
  setButton(
    button,
    "installing",
    __("Plugininstall.Installing"),
    sprintf(__("Plugins.InstallingNamed"), name),
  );
  speak(__("Plugininstall.InstallingPleaseWait"));
  const body = await enqueue(() =>
    post(
      {
        action: `install:${id}`,
        source: button.dataset["npSource"] ?? "",
        version: button.dataset["npVersion"] ?? "",
        sha256: button.dataset["npSha256"] ?? "",
        audit: "1",
      },
      button.dataset["npForm"] ?? "np-plugin-actions",
    ),
  );
  if (!body.success) {
    const message = sprintf(
      __("Errors.InstallFailedWithReason"),
      body.error ?? __("Plugininstall.TheRequestCouldNotBeCompleted"),
    );
    setButton(
      button,
      "failed",
      __("Plugininstall.InstallationFailed"),
      sprintf(__("Plugininstall.InstallationFailedFor"), name),
    );
    card?.classList.add("is-failed");
    card?.append(errorNotice(message, body.canForce === true ? button.getAttribute("href") : null));
    speak(message, "assertive");
    return;
  }

  setButton(
    button,
    "installed",
    __("Plugininstall.Installed"),
    sprintf(__("Plugininstall.InstalledSuccessfully"), body.pluginName ?? name),
  );
  speak(__("Plugininstall.TheInstallationCompletedSuccessfully"));
  // WordPress 装完 1 秒后查依赖、把按钮换成「启用」；NetPress 启用时自己检查依赖，这里直接换
  window.setTimeout(() => {
    const activate = card?.querySelector<HTMLElement>("[data-np-plugin-activate]");
    if (activate === null || activate === undefined) {
      return;
    }

    const item = activate.closest<HTMLElement>("[data-np-plugin-activate-item]") ?? activate;
    item.hidden = false;
    const own = button.closest<HTMLElement>("li");
    if (own !== null) {
      own.hidden = true;
    }

    if (document.activeElement === button) {
      activate.focus();
    }
  }, 1000);
}

/** 卡片上的「马上更新」：就地通过 Ajax 下载并切换到新版本，刷新卡片版本标记与更新计数。 */
async function updateCard(button: HTMLElement): Promise<void> {
  if (button.classList.contains("is-updating")) {
    return;
  }

  const id = button.dataset["npPluginCardUpdate"] ?? "";
  if (id.length === 0) {
    return;
  }

  const name = button.dataset["name"] ?? id;
  const card = button.closest<HTMLElement>("[data-np-card]");
  card?.querySelector("[data-np-card-error]")?.remove();
  card?.classList.remove("is-failed");
  setButton(
    button,
    "installing",
    __("Plugins.Updating"),
    sprintf(__("Plugins.UpdatingNamed"), name),
    false,
  );
  speak(sprintf(__("Plugins.UpdatingNamed"), name));
  beginUpdating();
  const body = await enqueue(() =>
    post(
      {
        action: `update:${id}`,
        version: button.dataset["npVersion"] ?? "",
      },
      button.dataset["npForm"] ?? "np-plugin-actions",
    ),
  );
  endUpdating();
  if (!body.success) {
    const message = sprintf(
      __("Errors.UpdateFailedWithReason"),
      body.error ?? __("Plugininstall.TheRequestCouldNotBeCompleted"),
    );
    setButton(
      button,
      "failed",
      __("Plugins.UpdateFailed"),
      sprintf(__("Plugins.UpdateFailedFor"), body.pluginName ?? name),
      false,
    );
    card?.classList.add("is-failed");
    card?.append(errorNotice(message, null));
    speak(message, "assertive");
    document.dispatchEvent(new CustomEvent("np:plugin-update", { detail: { ...body, plugin: id } }));
    return;
  }

  button.classList.remove("np-btn--primary");
  setButton(
    button,
    "installed",
    __("Plugins.Updated"),
    sprintf(__("Plugins.UpdatedSuccessfully"), body.pluginName ?? name),
  );
  if (body.newVersion !== undefined) {
    const stateHost = card?.querySelector<HTMLElement>(".pg-card__state");
    const stateBadge = card?.querySelector<HTMLElement>("[data-np-card-state]");
    const template = stateHost?.dataset["npInstalledLabel"];
    if (stateBadge !== null && stateBadge !== undefined && template !== undefined) {
      stateBadge.textContent = template.replace("{0}", body.newVersion);
    }
  }

  decrementUpdates();
  speak(__("Plugins.UpdateCompletedSuccessfully"));
  document.dispatchEvent(new CustomEvent("np:plugin-update", { detail: { ...body, plugin: id } }));
}

/** 卡片底部的错误提示（.notice.notice-error.notice-alt.is-dismissible），关闭照 common.js 先淡出再收起。 */
function errorNotice(message: string, optionsUrl: string | null): HTMLElement {
  const notice = make("div", "np-banner np-banner--danger pg-card__notice");
  notice.setAttribute("role", "alert");
  notice.setAttribute("data-np-dismiss", "");
  notice.setAttribute("data-np-card-error", "");
  const body = make("div", "np-banner__body");
  const text = make("p", "np-banner__text", message);
  if (optionsUrl !== null) {
    const link = make("a", undefined, __("Plugininstall.InstallationOptions"));
    link.href = optionsUrl;
    text.append(" ", link);
  }

  body.append(text);
  const close = make("button", "np-icon-btn np-icon-btn--sm np-banner__close");
  close.type = "button";
  close.setAttribute("data-np-dismiss-button", "");
  close.setAttribute("aria-label", __("Account.DismissThisNotice"));
  close.innerHTML =
    '<svg data-icon="close" width="16" height="16" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M6 6l12 12M18 6L6 18"></path></svg>';
  notice.append(body, close);
  return notice;
}
