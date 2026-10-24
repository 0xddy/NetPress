import { ApiError, apiFetch, controlId, pluginApi } from "@netpress/editor-sdk";
import { describe, expect, it } from "vitest";

const CTX = { apiBase: "/api/v1", csrf: { header: "X-CSRF-Token", token: "t" } };

describe("编辑模块的小工具", () => {
  it("控件 id 与编辑器自动生成的同一套规则；插件 API 基址从 apiBase 与插件 id 拼", () => {
    expect(controlId({ id: "ab12" }, "count")).toBe("npe-ab12-count");
    expect(pluginApi(CTX, { pluginId: "netpress.samples.events" })).toBe(
      "/api/netpress.samples.events/v1",
    );
    expect(pluginApi(CTX, { pluginId: "netpress" })).toBeNull();
    expect(pluginApi(CTX, {})).toBeNull();
  });

  it("apiFetch 带 cookie 与防伪头，JSON 进出，非 2xx 抛带状态码的错", async () => {
    const seen: { url: string; init: RequestInit }[] = [];
    const fetcher: typeof fetch = (input, init) => {
      seen.push({ url: String(input), init: init ?? {} });
      if (String(input).endsWith("/bad"))
        return Promise.resolve(
          new Response(JSON.stringify({ title: "不行", detail: "名额满了" }), { status: 422 }),
        );
      return Promise.resolve(new Response(JSON.stringify({ ok: true })));
    };
    const result = await apiFetch<{ ok: boolean }>(CTX, "/api/x/v1/items", { fetcher });
    expect(result).toEqual({ ok: true });
    expect(seen[0]?.init.method).toBe("GET");
    expect((seen[0]?.init.headers as Record<string, string>)["X-CSRF-Token"]).toBe("t");
    expect(seen[0]?.init.credentials).toBe("same-origin");

    await apiFetch(CTX, "/api/x/v1/items", { body: { a: 1 }, fetcher });
    expect(seen[1]?.init.method).toBe("POST");
    expect(seen[1]?.init.body).toBe('{"a":1}');

    await expect(apiFetch(CTX, "/api/x/v1/bad", { fetcher })).rejects.toMatchObject({
      name: "ApiError",
      status: 422,
      message: "名额满了",
    });
    expect(new ApiError("x", 500).status).toBe(500);
  });
});
