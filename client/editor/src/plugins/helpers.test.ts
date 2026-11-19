import { runInNewContext } from "node:vm";
import { ApiError, apiFetch, controlId, pluginApi, setTranslations } from "@netpress/editor-sdk";
import { afterEach, describe, expect, it, vi } from "vitest";

const CTX = { apiBase: "/api/v1", csrf: { header: "X-CSRF-Token", token: "t" } };

afterEach(() => {
  setTranslations(undefined);
  vi.restoreAllMocks();
});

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

  it("插件保存失败保留业务码、字段、编号与等待时间，服务器错误可带本地化编号", async () => {
    setTranslations({
      locale: "en",
      domains: { netpress: { messages: { "Errors.Reference": "Reference" } } },
    });
    const validation = new Response(
      JSON.stringify({
        detail: "名额满了",
        code: "events.capacity_exceeded",
        traceId: "event-validation-1",
        errors: ["请降低报名人数"],
        fieldErrors: { attendees: ["人数超出剩余名额"] },
      }),
      { status: 422, headers: { "Retry-After": "10", "X-Request-ID": "header-id" } },
    );
    const json = vi.spyOn(validation, "json");
    const fetcher = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(validation)
      .mockResolvedValueOnce(
        new Response(
          JSON.stringify({
            title: "版本有冲突",
            errors: { version: ["请刷新后再试"] },
          }),
          { status: 409, headers: { "X-Request-ID": "event-conflict-1" } },
        ),
      )
      .mockResolvedValueOnce(
        new Response(
          JSON.stringify({
            detail: "暂时无法保存",
            code: "server.unavailable",
            traceId: "event-save-1",
          }),
          { status: 503 },
        ),
      );
    const error: unknown = await apiFetch(CTX, "/api/events/v1/items", {
      body: { attendees: 2 },
      fetcher,
    }).catch((caught: unknown) => caught);
    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({
      status: 422,
      message: "名额满了",
      code: "events.capacity_exceeded",
      traceId: "event-validation-1",
      errors: ["请降低报名人数"],
      fieldErrors: { attendees: ["人数超出剩余名额"] },
      retryAfterSeconds: 10,
    });
    expect(json).toHaveBeenCalledTimes(1);
    await expect(apiFetch(CTX, "/api/events/v1/items", { fetcher })).rejects.toMatchObject({
      status: 409,
      code: "http.409",
      traceId: "event-conflict-1",
      message: "版本有冲突",
      errors: { version: ["请刷新后再试"] },
    });
    await expect(apiFetch(CTX, "/api/events/v1/items", { fetcher })).rejects.toMatchObject({
      status: 503,
      code: "server.unavailable",
      traceId: "event-save-1",
      message: "暂时无法保存 (Reference: event-save-1)",
    });
  });

  it("代理返回非 JSON 时保留状态和响应头编号，空的成功响应仍返回 undefined", async () => {
    setTranslations({
      locale: "en",
      domains: {
        netpress: {
          messages: {
            "Errors.Reference": "Reference",
            "Helpers.RequestFailedHTTP": "Request failed (HTTP {0})",
          },
        },
      },
    });
    const fetcher = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(
        new Response("<html>Bad gateway</html>", {
          status: 502,
          headers: { "X-Request-ID": "gateway-1", "Retry-After": "5" },
        }),
      )
      .mockResolvedValueOnce(new Response(null, { status: 204 }));
    await expect(apiFetch(CTX, "/api/events/v1/items", { fetcher })).rejects.toMatchObject({
      status: 502,
      code: "http.502",
      traceId: "gateway-1",
      message: "Request failed (HTTP 502) (Reference: gateway-1)",
      retryAfterSeconds: 5,
    });
    await expect(apiFetch(CTX, "/api/events/v1/items", { fetcher })).resolves.toBeUndefined();
  });

  it("请求序列化失败与取消原样传播，真实断网保留原因且不自动重试", async () => {
    const invalid: Record<string, unknown> = {};
    invalid.self = invalid;
    const notSent = vi.fn<typeof fetch>();
    const serializationError: unknown = await apiFetch(CTX, "/api/events/v1/items", {
      body: invalid, fetcher: notSent,
    }).catch((error: unknown) => error);
    expect(serializationError).toBeInstanceOf(TypeError);
    expect(serializationError).not.toBeInstanceOf(ApiError);
    expect(notSent).not.toHaveBeenCalled();

    const abort: unknown = runInNewContext(
      'Object.assign(new Error("用户取消"), { name: "AbortError" })',
    );
    expect(abort).not.toBeInstanceOf(Error);
    await expect(
      apiFetch(CTX, "/api/events/v1/items", {
        fetcher: vi.fn<typeof fetch>().mockRejectedValue(abort),
      }),
    ).rejects.toBe(abort);

    const controller = new AbortController();
    const reason = new Error("切换了编辑内容");
    await expect(
      apiFetch(CTX, "/api/events/v1/items", {
        signal: controller.signal,
        fetcher: vi.fn<typeof fetch>().mockImplementation(async () => {
          controller.abort(reason);
          throw reason;
        }),
      }),
    ).rejects.toBe(reason);

    const cause = new TypeError("Failed to fetch");
    const fetcher = vi.fn<typeof fetch>().mockRejectedValue(cause);
    const error: unknown = await apiFetch(CTX, "/api/events/v1/items", { fetcher }).catch(
      (caught: unknown) => caught,
    );
    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({ status: 0, code: "network.unavailable", cause });
    expect(fetcher).toHaveBeenCalledTimes(1);

    const response = new Response(null, { status: 500 });
    vi.spyOn(response, "json").mockRejectedValue(abort);
    await expect(
      apiFetch(CTX, "/api/events/v1/items", {
        fetcher: vi.fn<typeof fetch>().mockResolvedValue(response),
      }),
    ).rejects.toBe(abort);
  });
});
