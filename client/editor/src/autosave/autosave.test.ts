import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { MountContext } from "../context";
import { AUTOSAVE_SELECTORS, createAutosave, interceptPreview, type Autosave } from "./autosave";

const CTX: MountContext = {
  apiBase: "/api/v1",
  csrf: { header: "X-CSRF-Token", token: "tok" },
  user: { id: 1, name: "管理员", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/admin/content/post/7", title: "编辑", pluginId: "netpress.core" },
};

const TREE = { v: 1 as const, blocks: [{ id: "a", type: "core/paragraph", attrs: { text: "你好" } }] };

function form(): HTMLFormElement {
  document.body.innerHTML = `
    <form data-np-editor data-np-autosave="/admin/_actions/content-autosave" data-np-confirm-leave>
      <input id="np-edit-title" name="title" value="标题" />
      <textarea id="np-edit-excerpt" name="excerpt">摘要</textarea>
      <label><input type="radio" name="mode" value="blocks" checked /></label>
      <label><input type="radio" name="mode" value="text" /></label>
      <span data-np-autosave-status hidden></span>
      <a class="np-btn" href="/_np/preview/7" target="_blank">预览</a>
      <textarea id="np-edit-body" name="body"></textarea>
    </form>`;
  return document.querySelector("form")!;
}

function fakeFetch(status = 200) {
  const calls: { url: string; init: RequestInit }[] = [];
  const fetcher: typeof fetch = (input, init) => {
    calls.push({ url: String(input), init: init ?? {} });
    return Promise.resolve(
      new Response(JSON.stringify({ id: 1 }), {
        status,
        headers: { "Content-Type": "application/json" },
      }),
    );
  };
  return { fetcher, calls };
}

function slowFetch() {
  let complete!: (response: Response) => void;
  const firstResponse = new Promise<Response>((resolve) => {
    complete = resolve;
  });
  const fetcher = vi.fn<typeof fetch>()
    .mockResolvedValue(new Response())
    .mockReturnValueOnce(firstResponse);
  return { fetcher, complete };
}

let created: Autosave[] = [];

function create(
  el: HTMLFormElement | null,
  fetcher: typeof fetch,
  tree: () => unknown = () => TREE,
  announce?: (text: string) => void,
): Autosave {
  const saver = createAutosave({
    context: CTX,
    content: { id: 7, type: "post" },
    getTree: () => tree() as never,
    form: el,
    delay: 1000,
    fetcher,
    now: () => new Date(2026, 9, 25, 17, 3),
    announce,
  });
  created.push(saver);
  return saver;
}

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  for (const saver of created) saver.destroy();
  created = [];
  vi.useRealTimers();
  vi.restoreAllMocks();
  document.body.innerHTML = "";
});

describe("自动保存", () => {
  it("改动后停一会才发，体只带标题、摘要与区块树，带防伪头", async () => {
    const el = form();
    const { fetcher, calls } = fakeFetch();
    const saver = create(el, fetcher);
    expect(el.dataset[AUTOSAVE_SELECTORS.owner]).toBe("editor");

    saver.markChanged();
    expect(saver.pending).toBe(true);
    await vi.advanceTimersByTimeAsync(500);
    expect(calls).toHaveLength(0);
    saver.markChanged();
    await vi.advanceTimersByTimeAsync(999);
    expect(calls).toHaveLength(0);
    await vi.advanceTimersByTimeAsync(1);
    expect(calls).toHaveLength(1);
    expect(calls[0]!.url).toBe("/api/v1/content/post/7/autosave");
    expect(calls[0]!.init.method).toBe("POST");
    expect((calls[0]!.init.headers as Record<string, string>)["X-CSRF-Token"]).toBe("tok");
    expect(JSON.parse(String(calls[0]!.init.body))).toEqual({
      title: "标题",
      excerpt: "摘要",
      body: TREE,
    });
    expect(saver.pending).toBe(false);
    const status = el.querySelector<HTMLElement>("[data-np-autosave-status]")!;
    expect(status.textContent).toBe("已自动保存 17:03");
    expect(status.hidden).toBe(false);
  });

  it("同样的内容不重复发；标题 / 摘要输入也算改动", async () => {
    const el = form();
    const { fetcher, calls } = fakeFetch();
    const saver = create(el, fetcher);
    saver.markChanged();
    await vi.advanceTimersByTimeAsync(1000);
    expect(calls).toHaveLength(1);

    saver.markChanged();
    await vi.advanceTimersByTimeAsync(1000);
    expect(calls).toHaveLength(1);

    const title = el.querySelector<HTMLInputElement>("#np-edit-title")!;
    title.value = "新标题";
    title.dispatchEvent(new Event("input", { bubbles: true }));
    await vi.advanceTimersByTimeAsync(1000);
    expect(calls).toHaveLength(2);
    expect(JSON.parse(String(calls[1]!.init.body)).title).toBe("新标题");
  });

  it.each([200, 500])("长请求（HTTP %s）结束后继续自动保存期间的改动", async (status) => {
    vi.spyOn(console, "warn").mockImplementation(() => undefined);
    const el = form();
    const { fetcher, complete } = slowFetch();
    const saver = create(el, fetcher);
    saver.markChanged();
    await vi.advanceTimersByTimeAsync(1000);

    const title = el.querySelector<HTMLInputElement>("#np-edit-title")!;
    title.value = "请求中的新标题";
    title.dispatchEvent(new Event("input", { bubbles: true }));
    await vi.advanceTimersByTimeAsync(1000);
    expect(fetcher).toHaveBeenCalledTimes(1);

    complete(new Response(null, { status }));
    await vi.advanceTimersByTimeAsync(1000);
    expect(fetcher).toHaveBeenCalledTimes(2);
    expect(JSON.parse(String(fetcher.mock.calls[1]![1]?.body)).title).toBe(title.value);
    expect(saver.pending).toBe(false);
  });

  it("失败了提示稍后再试，改动留着下次再发", async () => {
    const el = form();
    const warn = vi.spyOn(console, "warn").mockImplementation(() => undefined);
    const { fetcher, calls } = fakeFetch(500);
    const saver = create(el, fetcher);
    saver.markChanged();
    await vi.advanceTimersByTimeAsync(1000);
    expect(calls).toHaveLength(1);
    expect(el.querySelector("[data-np-autosave-status]")!.textContent).toBe(
      "自动保存失败，稍后再试",
    );
    expect(saver.pending).toBe(true);
    expect(warn).toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(5000);
    expect(calls).toHaveLength(1);
  });

  it("作者取消自动保存时保留改动并传播原取消，随后手动重试成功", async () => {
    const el = form();
    const aborted = new DOMException("作者取消", "AbortError");
    const fetcher = vi.fn<typeof fetch>().mockRejectedValueOnce(aborted).mockResolvedValue(new Response());
    const warn = vi.spyOn(console, "warn").mockImplementation(() => undefined);
    const onState = vi.fn();
    const saver = createAutosave({ context: CTX, content: { id: 7, type: "post" },
      getTree: () => TREE, form: el, fetcher, onState });
    created.push(saver);
    saver.markChanged();
    await expect(saver.flush()).rejects.toBe(aborted);
    expect(saver.pending).toBe(true);
    expect(el.querySelector("[data-np-autosave-status]")?.textContent).toBe("");
    expect(onState).toHaveBeenLastCalledWith(false, false, undefined);
    expect(warn).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(20_000);
    expect(fetcher).toHaveBeenCalledTimes(1);
    expect(await saver.flush()).toBe(true);
    expect(saver.pending).toBe(false);
    expect(onState).toHaveBeenLastCalledWith(false, true, undefined);
  });

  it("存上了与没存上都播报给读屏", async () => {
    const good: string[] = [];
    const ok = create(
      form(),
      fakeFetch().fetcher,
      () => TREE,
      (text) => good.push(text),
    );
    ok.markChanged();
    await vi.advanceTimersByTimeAsync(1000);
    expect(good).toEqual(["已自动保存 17:03"]);

    vi.spyOn(console, "warn").mockImplementation(() => undefined);
    const bad: string[] = [];
    const failing = create(
      form(),
      fakeFetch(500).fetcher,
      () => TREE,
      (text) => bad.push(text),
    );
    failing.markChanged();
    await vi.advanceTimersByTimeAsync(1000);
    expect(bad).toEqual(["自动保存失败，稍后再试"]);
  });

  it("flush 立刻发；没改动就不发", async () => {
    const el = form();
    const { fetcher, calls } = fakeFetch();
    const saver = create(el, fetcher);
    expect(await saver.flush()).toBe(false);
    expect(calls).toHaveLength(0);
    saver.markChanged();
    expect(await saver.flush()).toBe(true);
    expect(calls).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(2000);
    expect(calls).toHaveLength(1);
  });

  it("切到纯文本就让回 npui，切回区块再接手", async () => {
    const el = form();
    const { fetcher, calls } = fakeFetch();
    const saver = create(el, fetcher);
    const [blocks, text] = [...el.querySelectorAll<HTMLInputElement>("input[name=mode]")];
    saver.markChanged();
    text!.checked = true;
    text!.dispatchEvent(new Event("change", { bubbles: true }));
    expect(el.dataset[AUTOSAVE_SELECTORS.owner]).toBeUndefined();
    expect(saver.active).toBe(false);
    await vi.advanceTimersByTimeAsync(1000);
    expect(calls).toHaveLength(0);
    saver.markChanged();
    await vi.advanceTimersByTimeAsync(1000);
    expect(calls).toHaveLength(0);

    blocks!.checked = true;
    blocks!.dispatchEvent(new Event("change", { bubbles: true }));
    expect(el.dataset[AUTOSAVE_SELECTORS.owner]).toBe("editor");
    saver.markChanged();
    await vi.advanceTimersByTimeAsync(1000);
    expect(calls).toHaveLength(1);
  });

  it("表单提交时取消排着的那次；销毁后把标记拿掉", async () => {
    const el = form();
    const { fetcher, calls } = fakeFetch();
    const saver = create(el, fetcher);
    saver.markChanged();
    el.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    await vi.advanceTimersByTimeAsync(1000);
    expect(calls).toHaveLength(0);
    expect(saver.pending).toBe(false);

    saver.destroy();
    expect(el.dataset[AUTOSAVE_SELECTORS.owner]).toBeUndefined();
    saver.markChanged();
    await vi.advanceTimersByTimeAsync(1000);
    expect(calls).toHaveLength(0);
  });

  it.each(["销毁", "提交表单", "切到纯文本"])("长请求期间%s后不追加保存", async (action) => {
    vi.spyOn(console, "warn").mockImplementation(() => undefined);
    const el = form();
    const { fetcher, complete } = slowFetch();
    const saver = create(el, fetcher);
    saver.markChanged();
    await vi.advanceTimersByTimeAsync(1000);
    const title = el.querySelector<HTMLInputElement>("#np-edit-title")!;
    title.value = "取消保存的标题";
    title.dispatchEvent(new Event("input", { bubbles: true }));
    await vi.advanceTimersByTimeAsync(1000);

    if (action === "销毁") saver.destroy();
    else if (action === "提交表单") {
      el.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    } else {
      const text = el.querySelector<HTMLInputElement>('input[name="mode"][value="text"]')!;
      text.checked = true;
      text.dispatchEvent(new Event("change", { bubbles: true }));
    }

    complete(new Response(null, { status: 500 }));
    await vi.advanceTimersByTimeAsync(5000);
    expect(fetcher).toHaveBeenCalledTimes(1);
    if (action === "提交表单") expect(saver.pending).toBe(false);
  });

  it("没有表单也能只发区块树", async () => {
    const { fetcher, calls } = fakeFetch();
    const saver = create(null, fetcher);
    saver.markChanged();
    await vi.advanceTimersByTimeAsync(1000);
    expect(calls).toHaveLength(1);
    expect(JSON.parse(String(calls[0]!.init.body))).toEqual({ body: TREE });
  });
});

describe("预览先存后看", () => {
  it("有没存的改动：先开窗、存上，再带 ?autosave=1 打开", async () => {
    const el = form();
    const { fetcher, calls } = fakeFetch();
    const saver = create(el, fetcher);
    const opened = { location: { href: "" } };
    const open = vi.spyOn(window, "open").mockReturnValue(opened as unknown as Window);
    const stop = interceptPreview(el, saver);

    saver.markChanged();
    const link = el.querySelector("a")!;
    const event = new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 });
    link.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    expect(open).toHaveBeenCalledWith("", "_blank");
    await vi.advanceTimersByTimeAsync(0);
    expect(calls).toHaveLength(1);
    expect(opened.location.href).toBe("/_np/preview/7?autosave=1");
    stop();
  });

  it.each(["返回 false", "拒绝 Promise"])("保存%s时关闭空窗，不导航", async (failure) => {
    vi.spyOn(console, "warn").mockImplementation(() => undefined);
    const el = form();
    const saver = create(el, fakeFetch(500).fetcher);
    if (failure === "拒绝 Promise") {
      vi.spyOn(saver, "flush").mockRejectedValue(new Error("预览保存异常"));
    }
    const opened = { location: { href: "" }, close: vi.fn() };
    const open = vi.spyOn(window, "open").mockReturnValue(opened as unknown as Window);
    const stop = interceptPreview(el, saver);
    saver.markChanged();

    el.querySelector("a")!.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }));
    await vi.advanceTimersByTimeAsync(0);
    expect(open).toHaveBeenCalledTimes(1);
    expect(opened.close).toHaveBeenCalledOnce();
    expect(opened.location.href).toBe("");
    expect(el.querySelector("[data-np-autosave-status]")!.textContent).toBe(
      "自动保存失败，稍后再试",
    );
    stop();
  });

  it("表单标了脏（标题刚改）也算；干净时不拦", () => {
    const el = form();
    const { fetcher } = fakeFetch();
    const saver = create(el, fetcher);
    const open = vi.spyOn(window, "open").mockReturnValue(null);
    const stop = interceptPreview(el, saver);
    const link = el.querySelector("a")!;

    const clean = new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 });
    link.dispatchEvent(clean);
    expect(clean.defaultPrevented).toBe(false);
    expect(open).not.toHaveBeenCalled();

    el.setAttribute("data-np-dirty", "");
    const dirty = new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 });
    link.dispatchEvent(dirty);
    expect(dirty.defaultPrevented).toBe(true);
    expect(open).toHaveBeenCalled();

    stop();
    const after = new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 });
    link.dispatchEvent(after);
    expect(after.defaultPrevented).toBe(false);
  });
});
