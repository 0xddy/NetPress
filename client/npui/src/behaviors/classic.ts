// 经典编辑页（照 WordPress post.php）上的两个小部件：
// 1) 「发布」框 [data-np-publish] 里「状态」「可见性」「发布时间」的「编辑」：是一个 <details>（没有脚本也能展开改），这里补「确定 / 取消」：
//    [data-np-misc-cancel] 把里面的控件还原成打开页面时的值（同 WordPress 回到 hidden_* 的值）后收起；确定或取消之后都照 WordPress post.js 的
//    updateText 重算一遍：时间行（预定发布于 / 发布于 / 原样）、主按钮（定时发布 / 发布 / 更新）、可见性私密时状态行「已私密发布」、
//    「保存草稿」的显隐与文字。年月日不合法时日期框标红、不收起，也拦下提交。
//    可见性那一组还照 updateVisibility：「公开」才显示置顶（换走就取消勾选）、「密码保护」才显示密码框；确定后那一行的文字是
//    「公开」「公开，置顶」「密码保护」「私密」。
// 2) 「标签」框 [data-np-tags]（WordPress tags-box.js）：服务端给的是一个带 name 的文本框（逗号分隔，没有脚本时直接改它）；有脚本时换成
//    「输入框 + 添加」+ 下面一串带 ⓧ 的标签，真正提交的值放进一个隐藏字段（同名）。回车或「添加」加进去，ⓧ 去掉，各播报一句；
//    分隔符认英文逗号、中文逗号与顿号（WordPress 中文的标签分隔符是「、」）。提交时输入框里还没加进去的也算上（flushTags）。
//    [data-np-tag-cloud]「从常用标签中选择」：第一次点时 GET 它的 data-np-tag-cloud-url 取用得最多的标签，按次数排成 8–22pt 的标签云
//    （wp_generate_tag_cloud），点一个就加进去；之后再点只是开合（aria-expanded）。

import { __, sprintf, currentLocale } from "@netpress/i18n";

import { closeDetails } from "./slide";
import { speak } from "./speak";
import { closestFrom, icon, make } from "./util";

let installed = false;

/** 装上（幂等；标签框每次换页后重新接管）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("change", onChange);
    document.addEventListener("toggle", onToggle, true);
    document.addEventListener("submit", onSubmit, true);
  }

  for (const box of document.querySelectorAll<HTMLElement>(
    "[data-np-tags]:not([data-np-tags-ready])",
  )) {
    upgradeTags(box);
  }
}

// ───────── 状态 / 发布时间的「编辑」 ─────────

function controls(details: Element): Array<HTMLInputElement | HTMLSelectElement> {
  return Array.from(
    details.querySelectorAll<HTMLInputElement | HTMLSelectElement>("input, select"),
  );
}

function onToggle(event: Event): void {
  const details = event.target;
  if (
    !(details instanceof HTMLDetailsElement) ||
    !details.hasAttribute("data-np-misc") ||
    !details.open
  ) {
    return;
  }

  // 可见性：打开时先按选中项显隐置顶 / 密码（WordPress 在 slideDown 前调 updateVisibility），焦点给第一个单选
  if (details.hasAttribute("data-np-misc-visibility")) {
    updateVisibility(details);
    details.querySelector<HTMLInputElement>("input[type=radio]")?.focus();
    return;
  }

  details.querySelector<HTMLElement>("select, input:not([type=hidden]):not([type=radio])")?.focus();
}

/** 可见性的单选一变就显隐置顶 / 密码（WordPress 给单选绑的 change）。 */
function onChange(event: Event): void {
  const radio = closestFrom<HTMLInputElement>(event.target, "input[name=visibility]");
  const details = radio === null ? null : radio.closest("details[data-np-misc-visibility]");
  if (details !== null) {
    updateVisibility(details);
  }
}

function onClick(event: MouseEvent): void {
  const ok = closestFrom(event.target, "[data-np-misc-ok]");
  const cancel = ok === null ? closestFrom(event.target, "[data-np-misc-cancel]") : null;
  const misc = (ok ?? cancel)?.closest<HTMLDetailsElement>("details[data-np-misc]") ?? null;
  if (misc !== null) {
    event.preventDefault();
    if (cancel !== null) {
      restore(misc);
      apply(misc);
      close(misc);
    } else if (apply(misc)) {
      close(misc);
    }

    return;
  }

  // 提交前再核一遍日期（WordPress：#post 的 submit 里 updateText() 为假就拦下并展开日期框）
  const submit = closestFrom(event.target, "button[type=submit]");
  const box =
    submit?.closest<HTMLElement>("form")?.querySelector<HTMLElement>("[data-np-publish]") ?? null;
  if (box !== null && !updatePublish(box)) {
    event.preventDefault();
    const date = box.querySelector<HTMLDetailsElement>("details[data-np-misc-date]");
    if (date !== null) {
      date.open = true;
    }

    return;
  }

  const add = closestFrom(event.target, "[data-np-tags-add]");
  if (add !== null) {
    event.preventDefault();
    const box = add.closest<HTMLElement>("[data-np-tags]");
    if (box !== null) {
      addTyped(box);
    }

    return;
  }

  const remove = closestFrom(event.target, "[data-np-tag-remove]");
  if (remove !== null) {
    event.preventDefault();
    const box = remove.closest<HTMLElement>("[data-np-tags]");
    const name = remove.dataset["npTagRemove"] ?? "";
    if (box !== null) {
      setTags(
        box,
        tags(box).filter((t) => t !== name),
      );
      speak(__("Classic.TagRemoved"), "assertive");
      box.querySelector<HTMLInputElement>("[data-np-tags-input]")?.focus();
    }

    return;
  }

  const cloudLink = closestFrom<HTMLButtonElement>(event.target, "[data-np-tag-cloud]");
  if (cloudLink !== null) {
    event.preventDefault();
    void toggleCloud(cloudLink);
    return;
  }

  const cloudTag = closestFrom<HTMLAnchorElement>(event.target, "[data-np-cloud-tag]");
  if (cloudTag !== null) {
    event.preventDefault();
    const box =
      cloudTag
        .closest(".np-postbox__inside, .np-postbox")
        ?.querySelector<HTMLElement>("[data-np-tags]") ?? null;
    const name = cloudTag.textContent?.trim() ?? "";
    if (box !== null && name.length > 0) {
      if (!tags(box).includes(name)) {
        setTags(box, [...tags(box), name]);
      }

      speak(__("Classic.TagAdded"), "assertive");
    }
  }
}

/** 提交前把输入框里还没加进去的标签加上（tags-box.js 在 #post 的 submit 里 flushTags）。 */
function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement)) {
    return;
  }

  for (const box of form.querySelectorAll<HTMLElement>("[data-np-tags][data-np-tags-ready]")) {
    const input = box.querySelector<HTMLInputElement>("[data-np-tags-input]");
    if (input !== null && input.value.trim().length > 0) {
      const next = [...tags(box)];
      for (const name of split(input.value)) {
        if (!next.includes(name)) {
          next.push(name);
        }
      }

      input.value = "";
      setTags(box, next, false);
    }
  }
}

/** 标签云的字号：用得最少 8pt、最多 22pt，中间按次数线性（wp_generate_tag_cloud 的缺省）。 */
export function cloudSize(count: number, min: number, max: number): number {
  const spread = Math.max(1, max - min);
  return 8 + ((count - min) * (22 - 8)) / spread;
}

async function toggleCloud(link: HTMLButtonElement): Promise<void> {
  const holder = link.closest(".np-postbox__inside") ?? link.parentElement?.parentElement ?? null;
  const existing = holder?.querySelector<HTMLElement>("[data-np-tags-cloud-for]") ?? null;
  if (existing !== null) {
    const open = link.getAttribute("aria-expanded") !== "true";
    link.setAttribute("aria-expanded", open ? "true" : "false");
    existing.hidden = !open;
    return;
  }

  if (link.dataset["npLoading"] !== undefined) {
    return;
  }

  link.dataset["npLoading"] = "";
  link.setAttribute("aria-expanded", "true");
  const taxonomy = link.dataset["npTagCloud"] ?? "";
  const cloud = make("div", "pg-tags__cloud");
  cloud.dataset["npTagsCloudFor"] = taxonomy;
  cloud.id = `tagcloud-${taxonomy}`;
  try {
    const response = await fetch(
      `${link.dataset["npTagCloudUrl"] ?? ""}?taxonomy=${encodeURIComponent(taxonomy)}`,
      { credentials: "same-origin", headers: { Accept: "application/json" } },
    );
    const items = response.ok
      ? ((await response.json()) as Array<{ name: string; count: number }>)
      : [];
    if (items.length === 0) {
      cloud.textContent = link.dataset["npTagCloudEmpty"] ?? "";
    } else {
      const counts = items.map((item) => item.count);
      const min = Math.min(...counts);
      const max = Math.max(...counts);
      const list = make("ul", "pg-tags__cloud-list");
      list.setAttribute("role", "list");
      for (const item of items) {
        const li = make("li");
        const a = make("a", "pg-tags__cloud-tag", item.name);
        a.href = "#";
        a.setAttribute("role", "button");
        a.dataset["npCloudTag"] = "";
        a.style.fontSize = `${Math.round(cloudSize(item.count, min, max) * 1000) / 1000}pt`;
        a.setAttribute("aria-label", sprintf(__("Classic.Items"), item.name, item.count));
        li.append(a);
        list.append(li);
      }

      cloud.append(list);
    }
  } catch {
    delete link.dataset["npLoading"];
    return;
  }

  link.parentElement?.after(cloud);
  delete link.dataset["npLoading"];
}

function onKeyDown(event: KeyboardEvent): void {
  if (event.key !== "Enter" || !(event.target instanceof HTMLInputElement)) {
    return;
  }

  if (event.target.hasAttribute("data-np-tags-input")) {
    event.preventDefault();
    const box = event.target.closest<HTMLElement>("[data-np-tags]");
    if (box !== null) {
      addTyped(box);
    }

    return;
  }

  // 「编辑」面板里回车 = 确定，不提交整张表单
  const misc = event.target.closest<HTMLDetailsElement>("details[data-np-misc]");
  if (misc !== null) {
    event.preventDefault();
    if (apply(misc)) {
      close(misc);
    }
  }
}

/** 收起（照 post.js：slideUp('fast')，「编辑」链接立刻露出来并拿到焦点）。 */
function close(details: HTMLDetailsElement): void {
  void closeDetails(details);
  details.querySelector<HTMLElement>("summary")?.focus();
}

/** 还原成打开页面时的值（HTML 里写的缺省值）。toggle 事件晚到，不能拿它记原值。 */
function restore(details: HTMLDetailsElement): void {
  for (const control of controls(details)) {
    if (control instanceof HTMLSelectElement) {
      for (const option of control.options) {
        option.selected = option.defaultSelected;
      }
    } else if (control.type === "radio" || control.type === "checkbox") {
      control.checked = control.defaultChecked;
    } else {
      control.value = control.defaultValue;
    }
  }
}

/** 可见性面板里选中的那一项（public / password / private）。 */
function visibility(details: Element): string {
  return (
    details.querySelector<HTMLInputElement>("input[name=visibility]:checked")?.value ?? "public"
  );
}

/**
 * 照 WordPress post.js 的 updateVisibility：「公开」才显示置顶（换到别的就取消勾选并藏起来），「密码保护」才显示密码框。
 * 没有脚本时两组都在（服务端按当前值出 hidden）。
 */
function updateVisibility(details: Element): void {
  const selected = visibility(details);
  const sticky = details.querySelector<HTMLElement>("[data-np-visibility-sticky]");
  if (sticky !== null) {
    if (selected !== "public") {
      const box = sticky.querySelector<HTMLInputElement>("[data-np-sticky]");
      if (box !== null) {
        box.checked = false;
      }
    }

    sticky.hidden = selected !== "public";
  }

  const password = details.querySelector<HTMLElement>("[data-np-visibility-password]");
  if (password !== null) {
    password.hidden = selected !== "password";
  }
}

/** 确定 / 取消之后：可见性写摘要，整个「发布」框重算；日期不合法返回 false。 */
function apply(details: HTMLDetailsElement): boolean {
  if (details.hasAttribute("data-np-misc-visibility")) {
    // WordPress：确定时非「公开」的先取消置顶，再按 public / public+sticky / password / private 写那一行的文字
    updateVisibility(details);
    const label = details.parentElement?.querySelector<HTMLElement>("[data-np-misc-label]") ?? null;
    if (label !== null) {
      const sticky = details.querySelector<HTMLInputElement>("[data-np-sticky]")?.checked === true;
      label.textContent =
        { private: __("Format.Private"), password: __("Format.PasswordProtected") }[
          visibility(details)
        ] ?? (sticky ? __("Classic.PublicSticky") : __("Format.Public"));
    }
  }

  const box = details.closest<HTMLElement>("[data-np-publish]");
  const valid = box === null || updatePublish(box);
  // 改了就派发 input，自动保存与离开确认照常
  details.dispatchEvent(new Event("input", { bubbles: true }));
  return valid;
}

/** "yyyy-MM-ddTHH:mm"（站点时区）→ 本地 Date；不合法为 null。 */
function localDate(value: string | undefined): Date | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})$/.exec(value ?? "");
  return m === null
    ? null
    : new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3]), Number(m[4]), Number(m[5]));
}

/** WordPress 简体中文「发布」框的日期写法（%3$s 年 %1$s %2$s 日 %4$s:%5$s，月份取「10 月」）。 */
function stampDate(at: Date): string {
  if (currentLocale() !== "zh-CN") {
    return at.toLocaleString(currentLocale(), {
      year: "numeric",
      month: "long",
      day: "numeric",
      hour: "2-digit",
      minute: "2-digit",
    });
  }

  const pad = (n: number): string => String(n).padStart(2, "0");
  return sprintf(
    __("Classic.Label"),
    at.getFullYear(),
    at.getMonth() + 1,
    at.getDate(),
    pad(at.getHours()),
    pad(at.getMinutes()),
  );
}

/** 照 WordPress post.js 的 updateText 重算「发布」框；年月日不合法返回 false。 */
function updatePublish(box: HTMLElement): boolean {
  const original = box.dataset["npPublishOriginal"] ?? "";
  const primary = box.querySelector<HTMLButtonElement>("[data-np-publish-primary]");
  const status = box.querySelector<HTMLSelectElement>("select[name=status]");
  const isPrivate =
    box.querySelector<HTMLInputElement>("input[name=visibility][value=private]")?.checked === true;

  const date = box.querySelector<HTMLDetailsElement>("details[data-np-misc-date]");
  if (date !== null) {
    const fields = Array.from(
      date.querySelectorAll<HTMLInputElement | HTMLSelectElement>(
        "[name=aa], [name=mm], [name=jj], [name=hh], [name=mn]",
      ),
    );
    const [aa, mm, jj, hh, mn] = ["aa", "mm", "jj", "hh", "mn"].map((name) =>
      Number(fields.find((f) => f.name === name)?.value.trim() || Number.NaN),
    ) as [number, number, number, number, number];
    const attempted = new Date(aa, mm - 1, jj, hh, mn);
    const invalid =
      Number.isNaN(attempted.getTime()) ||
      attempted.getFullYear() !== aa ||
      attempted.getMonth() + 1 !== mm ||
      attempted.getDate() !== jj ||
      attempted.getMinutes() !== mn;
    for (const field of fields) {
      if (invalid) {
        field.setAttribute("aria-invalid", "true");
      } else {
        field.removeAttribute("aria-invalid");
      }
    }

    if (invalid) {
      return false;
    }

    const now = localDate(box.dataset["npPublishNow"]) ?? new Date();
    let publishOn = __("Classic.PublishOn");
    let action = __("Content.Publish");
    if (attempted > now) {
      publishOn = __("Classic.ScheduleFor");
      action = __("Classic.Schedule");
    } else if (original === "published") {
      action = __("Linkoptions.Update");
    }

    if (primary !== null) {
      primary.textContent = action;
    }

    // 和打开页面时一样：时间行还原、when 回原值；不一样：写新时间、按定时提交
    const label = date.parentElement?.querySelector<HTMLElement>("[data-np-misc-label]") ?? null;
    const when = date.querySelector<HTMLInputElement>("[data-np-when]");
    const same = localDate(date.dataset["npMiscDate"])?.getTime() === attempted.getTime();
    if (label !== null) {
      label.dataset["npStamp"] ??= label.innerHTML;
      if (same) {
        label.innerHTML = label.dataset["npStamp"];
      } else {
        const b = document.createElement("b");
        b.textContent = stampDate(attempted);
        label.replaceChildren(publishOn, b);
      }
    }

    if (when !== null) {
      when.value = same ? when.defaultValue : "later";
    }
  }

  // 可见性私密：状态下拉多一项「已私密发布」并选中，状态的「编辑」藏起来；改回公开时去掉加的那项
  if (status !== null) {
    let publish = status.querySelector<HTMLOptionElement>("option[value=published]");
    const statusEdit = box.querySelector<HTMLElement>("details[data-np-misc-status]");
    if (isPrivate) {
      if (primary !== null) {
        primary.textContent = __("Linkoptions.Update");
      }

      if (publish === null) {
        publish = new Option(__("Classic.PrivatelyPublished"), "published");
        publish.dataset["npAdded"] = "";
        status.prepend(publish);
      } else {
        publish.dataset["npText"] ??= publish.textContent ?? "";
        publish.textContent = __("Classic.PrivatelyPublished");
      }

      publish.selected = true;
      statusEdit?.setAttribute("hidden", "");
    } else {
      if (publish?.dataset["npAdded"] !== undefined) {
        publish.remove();
        status.value = status.dataset["npOriginal"] ?? "draft";
      } else if (publish !== null) {
        publish.textContent =
          original === "private"
            ? __("PublishPanel.Published")
            : (publish.dataset["npText"] ?? publish.textContent);
        if (original === "private" && status.value === "published") {
          publish.selected = true;
        }
      }

      statusEdit?.removeAttribute("hidden");
    }

    const statusLabel =
      statusEdit?.parentElement?.querySelector<HTMLElement>("[data-np-misc-label]") ?? null;
    if (statusLabel !== null) {
      statusLabel.textContent = status.selectedOptions[0]?.textContent ?? status.value;
    }

    // 「保存草稿」：已发布 / 私密时藏起来，待审时叫「保存为待审」
    const save = box.querySelector<HTMLButtonElement>("[data-np-publish-save]");
    if (save !== null) {
      save.hidden = status.value === "published" || status.value === "private";
      save.textContent =
        status.value === "pending" ? __("Classic.SaveAsPending") : __("SavedState.SaveDraft");
    }
  }

  return true;
}

// ───────── 标签框 ─────────

function upgradeTags(box: HTMLElement): void {
  const input = box.querySelector<HTMLInputElement>("[data-np-tags-input]");
  if (input === null || input.name.length === 0) {
    return;
  }

  const hidden = document.createElement("input");
  hidden.type = "hidden";
  hidden.name = input.name;
  hidden.setAttribute("data-np-tags-value", "");
  input.removeAttribute("name");
  input.after(hidden);
  box.setAttribute("data-np-tags-ready", "");
  const initial = split(input.value);
  input.value = "";
  setTags(box, initial, false);
}

function split(value: string): string[] {
  return value
    .split(/[,，、\n]/) // i18n: ignore 兼容中英文标签分隔符与换行的解析规则
    .map((t) => t.trim())
    .filter((t) => t.length > 0);
}

function tags(box: HTMLElement): string[] {
  return split(box.querySelector<HTMLInputElement>("[data-np-tags-value]")?.value ?? "");
}

function addTyped(box: HTMLElement): void {
  const input = box.querySelector<HTMLInputElement>("[data-np-tags-input]");
  if (input === null) {
    return;
  }

  // 什么都没填：不加、不播报（tags-box.js 的 flushTags 直接返回）
  if (split(input.value).length === 0) {
    input.value = "";
    input.focus();
    return;
  }

  const next = [...tags(box)];
  for (const name of split(input.value)) {
    if (!next.includes(name)) {
      next.push(name);
    }
  }

  input.value = "";
  setTags(box, next);
  speak(__("Classic.TagAdded"), "assertive");
  input.focus();
}

function setTags(box: HTMLElement, list: string[], notify = true): void {
  const hidden = box.querySelector<HTMLInputElement>("[data-np-tags-value]");
  const holder = box.querySelector<HTMLElement>("[data-np-tags-list]");
  if (hidden === null || holder === null) {
    return;
  }

  hidden.value = list.join(",");
  holder.replaceChildren(
    ...list.map((name) => {
      const li = document.createElement("li");
      const remove = document.createElement("button");
      remove.type = "button";
      remove.className = "pg-tags__remove";
      remove.dataset["npTagRemove"] = name;
      remove.setAttribute("aria-label", sprintf(__("Classic.RemoveTag"), name));
      remove.append(icon("close", 20));
      li.append(remove, document.createTextNode(" " + name));
      return li;
    }),
  );
  if (notify) {
    hidden.dispatchEvent(new Event("input", { bubbles: true }));
  }
}
