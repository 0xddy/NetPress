import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { MountContext } from "../../context";
import { createAutosave } from "../../autosave/autosave";
import type { EditorPageData } from "../data";
import { createPostStore, emptyPost } from "../post";
import type { AppServices } from "../services";
import { MetaBoxes } from "./MetaBoxes";
import { FieldEdit, fieldChanges, writeFieldEdits, bindingFormData } from "../../bindings/field-edits";
import { createUiStore } from "../ui";

let app: Pick<AppServices, "post" | "data" | "ui" | "context">;
vi.mock("../services", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../services")>()),
  useApp: () => app,
}));

const context: MountContext = {
  apiBase: "/api/v1",
  csrf: { header: "X-Csrf", token: "token" },
  user: { id: 1, name: "作者", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/admin/content/posts/7", title: "编辑", pluginId: "netpress" },
};

const data: EditorPageData = {
  type: { name: "posts", label: "文章", icon: "posts", supports: ["body", "customFields"] },
  contentId: 7,
  can: { publish: true, delete: true, editOthers: true, unfilteredHtml: true },
  taxonomies: [],
  templates: [],
  authors: [],
  site: {
    name: "测试站",
    url: "http://np.test",
    dateFormat: "yyyy-MM-dd",
    timeFormat: "HH:mm",
    timeZone: "Asia/Shanghai",
    weekStart: 1,
  },
  urls: {
    list: "/admin/content/posts",
    new: "/admin/content/posts/new",
    edit: "/admin/content/posts/{id}",
    classic: null,
    revisions: null,
    patterns: null,
  },
  newerAutosave: null,
  metaBoxes: { title: "文章字段", selector: "#np-meta-boxes", parseUrl: "/meta/parse" },
};

interface Request {
  url: string;
  init: RequestInit | undefined;
  reply: (body: unknown, status?: number) => void;
  reject: (error: Error) => void;
}

let requests: Request[];
let host: HTMLDivElement;
let form: HTMLFormElement;
let rating: HTMLInputElement;

beforeEach(() => {
  vi.useFakeTimers();
  requests = [];
  // 故意允许已取消的请求仍然返回，验证迟到响应不会写回。
  vi.stubGlobal(
    "fetch",
    vi.fn<typeof fetch>(
      (url, init) => {
        if (String(url).includes("/custom-field-keys")) return Promise.resolve(Response.json([]));
        return new Promise((resolve, reject) => {
          requests.push({
            url: String(url),
            init,
            reply: (body, status = 200) =>
              resolve(
                new Response(JSON.stringify(body), {
                  status,
                  headers: { "Content-Type": "application/json" },
                }),
              ),
            reject,
          });
        });
      },
    ),
  );
  // 测试表单只使用简单字段名，补齐 jsdom 缺少的浏览器接口。
  vi.stubGlobal("CSS", { escape: (value: string) => value });
  host = document.createElement("div");
  form = document.createElement("form");
  form.id = "np-meta-boxes";
  form.hidden = true;
  form.innerHTML = `
    <input type="hidden" name="__RequestVerificationToken" value="csrf">
    <div class="np-field"><input name="field.rating" value="1"></div>
    <input type="checkbox" name="field.featured" value="true">
    <input type="file" name="field.attachment">
    <select name="field.tags" multiple>
      <option selected value="news">新闻</option>
      <option selected value="tech">技术</option>
    </select>`;
  rating = form.querySelector<HTMLInputElement>('[name="field.rating"]')!;
  document.body.append(form, host);
  app = {
    context,
    data,
    ui: createUiStore(),
    post: createPostStore({
      context,
      data,
      initial: { ...emptyPost("posts"), id: 7, fields: { rating: 1 } },
      getBody: () => ({ v: 1, blocks: [] }),
    }),
  };
  act(() => render(<MetaBoxes />, host));
});

afterEach(() => {
  act(() => render(null, host));
  host.remove();
  form.remove();
  window.localStorage.clear();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

async function tick(milliseconds = 0) {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(milliseconds);
  });
}

function enter(value: string, event = "input") {
  act(() => {
    rating.value = value;
    rating.dispatchEvent(new Event(event, { bubbles: true }));
  });
}

function toggle() {
  return host.querySelector<HTMLButtonElement>(".npe-meta-boxes__toggle")!;
}

/** 自定义元框即时保存走真实文章存储；复用综合场景，检查隔离保存及在途输入。 */
async function verifyCustomFieldPersistence() {
  const customData: EditorPageData = { ...data, type: { ...data.type, supports: ["body", "customFields"] } };
  for (const id of [7, null]) {
    const onCreated = vi.fn();
    const replaceUrl = vi.fn();
    const body = { v: 1 as const, blocks: [{ id: "unsaved-body", type: "core/paragraph", attrs: { text: "未保存正文" } }] };
    const initial = { ...emptyPost("posts"), id, title: "服务器标题", version: id === null ? 0 : 4, fields: { rating: 1 } };
    const post = createPostStore({ context, data: customData, initial, getBody: () => body, onCreated, replaceUrl });
    const pendingFields = { rating: 9 };
    post.edit({ title: "未保存标题", fields: pendingFields });
    post.markBodyChanged();
    const customFields = { 来源: ["", "中文😀", "<script>文本()</script>", "中文😀"] };
    const saving = post.saveCustomFields!(customFields);
    const request = requests.at(-1)!;
    expect(request.url).toBe(id === null ? "/api/v1/content/posts" : `/api/v1/content/posts/${id}`);
    expect(request.init?.method).toBe(id === null ? "POST" : "PUT");
    expect(JSON.parse(request.init?.body as string)).toEqual(id === null ? { status: "draft", customFields } : { version: 4, customFields });
    const persistedId = id ?? 37;
    request.reply({ ...initial, id: persistedId, version: initial.version + 1, customFields });
    expect(await saving).toMatchObject({ ok: true });
    expect(post.get().edits).toEqual({ title: "未保存标题", fields: pendingFields });
    expect(post.get().bodyDirty).toBe(true);
    expect(post.isDirty()).toBe(true);
    if (id === null) {
      expect(onCreated).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ id: 37 }));
      expect(replaceUrl).toHaveBeenCalledExactlyOnceWith("/admin/content/posts/37");
    } else {
      expect(onCreated).not.toHaveBeenCalled();
      expect(replaceUrl).not.toHaveBeenCalled();
    }

    const sent = { 来源: ["发送值"] };
    const later = { 来源: ["请求后继续输入", ""] };
    const updating = post.saveCustomFields!(sent);
    const update = requests.at(-1)!;
    post.edit({ customFields: later });
    update.reply({ ...post.get().record, version: initial.version + 2, customFields: sent });
    expect(await updating).toMatchObject({ ok: true });
    expect(post.get().edits).toEqual({ title: "未保存标题", fields: pendingFields, customFields: later });

    const rejected = post.saveCustomFields!(later);
    requests.at(-1)!.reply({ message: "版本冲突" }, 409);
    expect(await rejected).toMatchObject({ ok: false });
    expect(post.get().conflict).toBe(true);
    expect(post.get().edits).toEqual({ title: "未保存标题", fields: pendingFields, customFields: later });
    expect(post.get().bodyDirty).toBe(true);
    post.rebase(12);

    // 自动保存跟随当前自定义字段，正式保存同时提交尚未保存的声明字段与正文。
    const autosave = createAutosave({ context, content: { id: persistedId, type: "posts" }, getTree: () => body,
      getFields: () => ({ title: post.current().title, customFields: post.current().customFields! }) });
    autosave.markChanged();
    const flushing = autosave.flush();
    const autoRequest = requests.at(-1)!;
    expect(autoRequest.url).toBe(`/api/v1/content/posts/${persistedId}/autosave`);
    expect(JSON.parse(autoRequest.init?.body as string)).toEqual({ title: "未保存标题", body, customFields: later });
    autoRequest.reply({ id: 83 });
    expect(await flushing).toBe(true);
    autosave.destroy();

    const finalSave = post.save("save");
    const finalRequest = requests.at(-1)!;
    expect(JSON.parse(finalRequest.init?.body as string)).toMatchObject({ version: 12, title: "未保存标题", body, fields: pendingFields, customFields: later });
    finalRequest.reply({ ...post.current(), version: 13, body });
    expect(await finalSave).toMatchObject({ ok: true });
    expect(post.isDirty()).toBe(false);
  }
}

describe("元框字段的预览与保存", () => {
  it("绑定把未填写字段写为空串时变脏，撤销恢复未填写，保存及在途编辑保留各自的空值语义", async () => {
    act(() => render(null, host));
    document.body.append(form);
    const alt = document.createElement("input");
    alt.name = "field.alt";
    alt.dataset.npBindingText = "true";
    form.append(alt);
    app = { ...app, post: createPostStore({ context, data,
      initial: { ...emptyPost("posts"), id: 7, fields: { rating: 1 } },
      getBody: () => ({ v: 1, blocks: [] }),
    }) };
    act(() => render(<MetaBoxes />, host));
    const steps = fieldChanges(form, { alt: "" })!;
    act(() => { expect(writeFieldEdits(form, steps)).toBe(true); });
    expect(app.post.isDirty()).toBe(true);
    act(() => { expect(writeFieldEdits(form, steps.map((step) => step.invert()))).toBe(true); });
    expect(app.post.isDirty()).toBe(false);
    act(() => { expect(writeFieldEdits(form, steps)).toBe(true); });
    await tick(300);
    expect((requests[0]!.init?.body as FormData).get("field.alt.binding-empty")).toBe("1");
    requests[0]!.reply({ fields: { rating: 1, alt: "" } });
    await tick();
    const saving = app.post.save("save");
    expect((requests[1]!.init?.body as FormData).get("field.alt.binding-empty")).toBe("1");
    requests[1]!.reply({ fields: { rating: 1, alt: "" } });
    await tick();
    expect(JSON.parse(requests[2]!.init?.body as string).fields).toEqual({ rating: 1, alt: "" });
    requests[2]!.reply({ id: 7, version: 1, fields: { rating: 1, alt: "" } });
    expect(await saving).toMatchObject({ ok: true });
    expect(app.post.isDirty()).toBe(false);
    const reset = fieldChanges(form, { alt: undefined }, undefined, true)!;
    act(() => { expect(writeFieldEdits(form, reset)).toBe(true); });
    const lateSave = app.post.save("save");
    expect((requests[3]!.init?.body as FormData).has("field.alt")).toBe(false);
    requests[3]!.reply({ fields: { rating: 1, alt: "" } });
    await tick();
    // 空文本的手动输入与服务器已有的明确空串仍有区别，迟到保存不能吞掉这个改动。
    act(() => { alt.dispatchEvent(new Event("input", { bubbles: true })); });
    requests[4]!.reply({ id: 7, version: 2, fields: { rating: 1, alt: "" } });
    expect(await lateSave).toMatchObject({ ok: true });
    expect(bindingFormData(form).get("field.alt")).toBe("");
    expect(bindingFormData(form).has("field.alt.binding-empty")).toBe(false);
    expect(app.post.isDirty()).toBe(true);
    await verifyCustomFieldPersistence();
  });

  it("重置预览使用暂存空值，保存省略来源但保留其它字段和创建后的正式ID，迟到解析不覆盖", async () => {
    const url = document.createElement("input");
    url.name = "field.url";
    url.dataset.npBindingText = "true";
    url.value = "/saved";
    const id = document.createElement("input");
    id.type = "hidden";
    id.name = "id";
    id.value = "0";
    form.append(url, id);
    act(() => {
      render(null, host);
      document.body.append(form);
      app = {
        ...app,
        post: createPostStore({
          context,
          data,
          initial: { ...emptyPost("posts"), fields: { rating: 1, url: "/saved" } },
          getBody: () => ({ v: 1, blocks: [] }),
        }),
      };
      render(<MetaBoxes />, host);
    });
    const creating = app.post.save("save");
    requests[0]!.reply({ fields: { rating: 1, url: "/saved" } });
    await tick();
    requests[1]!.reply({ id: 37, version: 1, fields: { rating: 1, url: "/saved" } });
    expect(await creating).toMatchObject({ ok: true });
    const edit = (before: string | null, after: string | null) => act(() => {
      expect(writeFieldEdits(form, [new FieldEdit("url", before, after)])).toBe(true);
    });
    edit("/saved", "/unsaved");
    await tick(300);
    const stale = requests[2]!;
    edit("/unsaved", null);
    expect(stale.init?.signal?.aborted).toBe(true);
    await tick(300);
    const preview = requests[3]!;
    expect((preview.init?.body as FormData).get("field.url")).toBe("");
    preview.reply({ fields: { rating: 1, url: "" } });
    await tick();
    stale.reply({ fields: { rating: 999, url: "/stale" } });
    await tick();
    expect(app.post.current().fields).toEqual({ rating: 1, url: "" });
    const saving = app.post.save("save");
    const body = requests[4]!.init?.body as FormData;
    expect(body.has("field.url")).toBe(false);
    expect(body.get("id")).toBe("37");
    expect(body.get("field.rating")).toBe("1");
    expect(body.getAll("field.tags")).toEqual(["news", "tech"]);
    requests[4]!.reply({ fields: { rating: 1, url: "/saved" } });
    await tick();
    expect(requests[5]!.url).toBe("/api/v1/content/posts/37");
    expect(JSON.parse(requests[5]!.init?.body as string).fields).toEqual({
      rating: 1,
      url: "/saved",
    });
    requests[5]!.reply({ id: 37, version: 2, fields: { rating: 1, url: "/saved" } });
    expect(await saving).toMatchObject({ ok: true });
    expect(url.value).toBe("/saved");
    expect(bindingFormData(form).get("field.url")).toBe("/saved");
    expect(app.post.isDirty()).toBe(false);
    edit(null, "/unsaved");
    expect(url.value).toBe("/unsaved");
    edit("/unsaved", null);
    expect(bindingFormData(form).has("field.url")).toBe(false);
    edit(null, "");
    expect(bindingFormData(form).get("field.url")).toBe("");
    const clearing = app.post.save("save");
    expect((requests[6]!.init?.body as FormData).get("field.url")).toBe("");
    requests[6]!.reply({ fields: { rating: 1, url: "" } });
    await tick();
    requests[7]!.reply({ id: 37, version: 3, fields: { rating: 1, url: "" } });
    expect(await clearing).toMatchObject({ ok: true });
    edit("", null);
    const lateSave = app.post.save("save");
    requests[8]!.reply({ fields: { rating: 1, url: "" } });
    await tick();
    act(() => {
      url.value = "/typed-during-save";
      url.dispatchEvent(new Event("input", { bubbles: true }));
    });
    requests[9]!.reply({ id: 37, version: 4, fields: { rating: 1, url: "" } });
    expect(await lateSave).toMatchObject({ ok: true });
    expect(url.value).toBe("/typed-during-save");
    expect(bindingFormData(form).get("field.url")).toBe("/typed-during-save");
    expect(app.post.isDirty()).toBe(true);
  });
  it("连续输入在停顿 300ms 后同步解析字段，失焦不重发，change 控件也能更新", async () => {
    const changed = vi.spyOn(app.post, "markFieldsChanged");
    expect(form.hidden).toBe(false);
    expect(host.contains(form)).toBe(true);
    expect(requests).toHaveLength(0);

    enter("2");
    await tick(200);
    enter("23");
    enter("23", "change");
    expect(changed).toHaveBeenCalledTimes(3);
    expect(app.post.isDirty()).toBe(true);
    await tick(299);
    expect(requests).toHaveLength(0);
    await tick(1);
    expect(requests).toHaveLength(1);
    expect(app.post.current().fields).toEqual({ rating: 1 });
    const request = requests[0]!;
    expect(request.url).toBe("/meta/parse");
    expect(request.init).toMatchObject({ method: "POST", credentials: "same-origin" });
    const body = request.init?.body as FormData;
    expect(body.get("field.rating")).toBe("23");
    expect(body.getAll("field.tags")).toEqual(["news", "tech"]);
    expect(body.get("__RequestVerificationToken")).toBe("csrf");
    request.reply({ fields: { rating: 23 }, errors: {} });
    await tick();
    expect(app.post.current().fields).toEqual({ rating: 23 });

    enter("23", "change");
    await tick(400);
    expect(changed).toHaveBeenCalledTimes(4);
    expect(requests).toHaveLength(1);
    const checkbox = form.querySelector<HTMLInputElement>('[type="checkbox"]')!;
    act(() => {
      checkbox.checked = true;
      checkbox.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await tick(300);
    expect(requests).toHaveLength(2);
    expect((requests[1]!.init?.body as FormData).get("field.featured")).toBe("true");
    requests[1]!.reply({ fields: { rating: 23, featured: true } });
    await tick();
    expect(app.post.current().fields).toEqual({ rating: 23, featured: true });
  });

  it("无效值、缺少字段和请求失败保留上次预览且不报错，后续合法输入可恢复", async () => {
    act(() => app.ui.set({ customFieldsEnabled: true }));
    const liner = host.querySelector<HTMLElement>(".npe-meta-boxes__liner")!;
    const custom = liner.querySelector(".npe-custom-fields");
    expect(custom).not.toBeNull();
    expect(liner.hidden).toBe(false);
    expect(liner.contains(form)).toBe(true);
    act(() => toggle().click());
    expect(form.closest("[hidden]")).toBe(liner);
    expect(liner.querySelector(".npe-custom-fields")).toBe(custom);
    enter("无效");
    await tick(300);
    requests[0]!.reply({ fields: { rating: null }, errors: { rating: "请输入数字" } });
    await tick();
    expect(app.post.current().fields).toEqual({ rating: 1 });
    expect(form.querySelector(".npe-meta-error")).toBeNull();
    expect(rating.hasAttribute("aria-invalid")).toBe(false);
    expect(toggle().getAttribute("aria-expanded")).toBe("false");

    enter("2");
    await tick(300);
    requests[1]!.reply({ errors: {} });
    await tick();
    expect(app.post.current().fields).toEqual({ rating: 1 });
    enter("3");
    await tick(300);
    requests[2]!.reply({}, 503);
    await tick();
    enter("4");
    await tick(300);
    requests[3]!.reject(new TypeError("网络不可用"));
    await tick();
    expect(app.post.current().fields).toEqual({ rating: 1 });
    expect(app.post.get().error).toBeNull();
    expect(form.querySelector(".npe-meta-error")).toBeNull();

    enter("");
    await tick(300);
    requests[4]!.reply({ fields: {} });
    await tick();
    expect(app.post.current().fields).toEqual({});
    expect(toggle().getAttribute("aria-expanded")).toBe("false");

    const separator = host.querySelector<HTMLButtonElement>('[role="separator"]')!;
    separator.focus();
    act(() => {
      separator.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowUp", bubbles: true }));
    });
    expect(toggle().getAttribute("aria-expanded")).toBe("true");
    expect(liner.hidden).toBe(false);
    expect(document.activeElement).toBe(separator);
  });

  it("新输入立即取消旧解析，旧请求迟到也不能覆盖新预览", async () => {
    enter("2");
    await tick(300);
    const old = requests[0]!;
    expect(old.init?.signal?.aborted).toBe(false);
    enter("3");
    expect(old.init?.signal?.aborted).toBe(true);
    await tick(300);
    requests[1]!.reply({ fields: { rating: 3 } });
    await tick();
    old.reply({ fields: { rating: 2 } });
    await tick();
    expect(app.post.current().fields).toEqual({ rating: 3 });
    expect(requests).toHaveLength(2);
  });

  it("防抖期间保存会立即解析当前表单，保存成功后没有预览请求使文章重新变脏", async () => {
    enter("2");
    await tick(300);
    requests[0]!.reply({ fields: { rating: 2 } });
    await tick();
    enter("3");
    const saving = app.post.save("save");
    expect(requests).toHaveLength(2);
    expect((requests[1]!.init?.body as FormData).get("field.rating")).toBe("3");
    requests[1]!.reply({ fields: { rating: 3 } });
    await tick();
    expect(requests[2]!.url).toBe("/api/v1/content/posts/7");
    expect(JSON.parse(requests[2]!.init?.body as string)).toMatchObject({ fields: { rating: 3 } });
    requests[2]!.reply({ id: 7, version: 1, fields: { rating: 3 } });
    expect(await saving).toMatchObject({ ok: true });
    await tick(600);
    expect(requests).toHaveLength(3);
    expect(app.post.current().fields).toEqual({ rating: 3 });
    expect(app.post.isDirty()).toBe(false);
    enter("4");
    expect(app.post.isDirty()).toBe(true);
    enter("3");
    expect(app.post.isDirty()).toBe(false);
    expect(app.post.get().edits.fields).toBeUndefined();
    app.post.markBodyChanged();
    enter("4");
    enter("3");
    expect(app.post.isDirty()).toBe(true);
  });

  it("保存取消进行中的预览，校验失败展开并标错，修正后重新解析并保存", async () => {
    enter("2");
    await tick(300);
    const oldPreview = requests[0]!;
    act(() => toggle().click());
    // 表单也可能被宿主程序直接修改，真正保存必须现取值。
    rating.value = "错误";
    const invalidSave = app.post.save("save");
    expect(oldPreview.init?.signal?.aborted).toBe(true);
    expect((requests[1]!.init?.body as FormData).get("field.rating")).toBe("错误");
    requests[1]!.reply({ fields: { rating: null }, errors: { rating: "请输入数字" } });
    expect(await invalidSave).toEqual({ ok: false, message: "请输入数字" });
    await tick();
    expect(requests).toHaveLength(2);
    expect(app.post.get().error).toBe("请输入数字");
    expect(form.querySelector(".npe-meta-error")?.textContent).toBe("请输入数字");
    expect(rating.getAttribute("aria-invalid")).toBe("true");
    expect(toggle().getAttribute("aria-expanded")).toBe("true");

    enter("4");
    expect(form.querySelectorAll(".npe-meta-error")).toHaveLength(1);
    const validSave = app.post.save("save");
    requests[2]!.reply({ fields: { rating: 4 } });
    await tick();
    expect(form.querySelector(".npe-meta-error")).toBeNull();
    expect(rating.hasAttribute("aria-invalid")).toBe(false);
    expect(JSON.parse(requests[3]!.init?.body as string)).toMatchObject({ fields: { rating: 4 } });
    requests[3]!.reply({ id: 7, version: 1, fields: { rating: 4 } });
    expect(await validSave).toMatchObject({ ok: true });
    oldPreview.reply({ fields: { rating: 2 } });
    await tick(600);
    expect(app.post.current().fields).toEqual({ rating: 4 });
    expect(app.post.isDirty()).toBe(false);
    expect(requests).toHaveLength(4);
  });

  it("字段解析在途时继续键入，已发送的版本保存后仍保留后续输入", async () => {
    enter("2");
    const saving = app.post.save("save");
    enter("3");
    requests[0]!.reply({ fields: { rating: 2 } });
    await tick();
    expect(JSON.parse(requests[1]!.init?.body as string).fields).toEqual({ rating: 2 });
    requests[1]!.reply({ id: 7, version: 1, fields: { rating: 2 } });
    expect(await saving).toMatchObject({ ok: true });
    expect(app.post.isDirty()).toBe(true);
    expect(rating.value).toBe("3");
    const latest = app.post.save("save");
    expect((requests[2]!.init?.body as FormData).get("field.rating")).toBe("3");
    requests[2]!.reply({ fields: { rating: 3 } });
    await tick();
    requests[3]!.reply({ id: 7, version: 2, fields: { rating: 3 } });
    expect(await latest).toMatchObject({ ok: true });
    expect(app.post.isDirty()).toBe(false);
  });

  it.each(["防抖", "解析"])(
    "在%s期间卸载会清除事件、计时器和 provider，忽略迟到结果",
    async (stage) => {
      const changed = vi.spyOn(app.post, "markFieldsChanged");
      const submit = new Event("submit", { bubbles: true, cancelable: true });
      form.dispatchEvent(submit);
      expect(submit.defaultPrevented).toBe(true);
      enter("2");
      if (stage === "解析") await tick(300);
      const old = requests[0];
      act(() => render(null, host));
      if (old) {
        expect(old.init?.signal?.aborted).toBe(true);
        old.reply({ fields: { rating: 2 } });
      }
      enter("3");
      enter("3", "change");
      const detachedSubmit = new Event("submit", { bubbles: true, cancelable: true });
      form.dispatchEvent(detachedSubmit);
      expect(detachedSubmit.defaultPrevented).toBe(false);
      await tick(600);
      expect(changed).toHaveBeenCalledTimes(1);
      expect(app.post.current().fields).toEqual({ rating: 1 });
      expect(requests).toHaveLength(old ? 1 : 0);
      expect(vi.getTimerCount()).toBe(0);

      const saving = app.post.save("save");
      expect(requests.at(-1)!.url).toBe("/api/v1/content/posts/7");
      requests.at(-1)!.reply({ id: 7, fields: { rating: 1 } });
      expect(await saving).toMatchObject({ ok: true });
    },
  );

  it("保存解析期间卸载会取消请求，迟到的校验结果不会标错或提交文章", async () => {
    const saving = app.post.save("save");
    const request = requests[0]!;
    act(() => render(null, host));
    expect(request.init?.signal?.aborted).toBe(true);
    request.reply({ fields: { rating: 2 }, errors: { rating: "旧错误" } });
    expect(await saving).toMatchObject({ ok: false });
    await tick(600);
    expect(form.querySelector(".npe-meta-error")).toBeNull();
    expect(requests).toHaveLength(1);
    expect(app.post.current().fields).toEqual({ rating: 1 });
  });
});
