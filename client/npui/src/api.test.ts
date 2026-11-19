import { runInNewContext } from "node:vm";
import { ApiError as SharedApiError } from "@netpress/editor-sdk/errors";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { ApiError, CSRF_HEADER, apiFetch, apiJson, csrfToken, readPaging } from "./api";

interface Call {
  path: string;
  init: RequestInit;
}

const calls: Call[] = [];

function stubFetch(status = 200): void {
  globalThis.fetch = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    calls.push({ path: String(input), init: init ?? {} });
    return Promise.resolve(new Response("{}", { status }));
  }) as unknown as typeof fetch;
}

function headers(init: RequestInit): Headers {
  return new Headers(init.headers);
}

beforeEach(() => {
  calls.length = 0;
  document.head.innerHTML = '<meta name="np-csrf" content="tok-1">';
  stubFetch();
});

describe("防伪令牌", () => {
  it("从 meta 读，meta 不在时给 null", () => {
    expect(csrfToken()).toBe("tok-1");
    document.head.innerHTML = "";
    expect(csrfToken()).toBeNull();
  });
});

describe("apiFetch", () => {
  it("GET 带 Accept 与同源 cookie，不加防伪头", async () => {
    await apiFetch("/api/v1/media?page=1");
    const call = calls[0];
    expect(call?.path).toBe("/api/v1/media?page=1");
    expect(call?.init.credentials).toBe("same-origin");
    expect(headers(call?.init ?? {}).get("Accept")).toBe("application/json");
    expect(headers(call?.init ?? {}).has(CSRF_HEADER)).toBe(false);
  });

  it("写请求加防伪头", async () => {
    await apiFetch("/api/v1/media/7", { method: "patch", body: "{}" });
    const call = calls[0];
    expect(call?.init.method).toBe("PATCH");
    expect(headers(call?.init ?? {}).get(CSRF_HEADER)).toBe("tok-1");
  });

  it("meta 不在时写请求直接失败，不发请求", async () => {
    document.head.innerHTML = "";
    await expect(apiFetch("/api/v1/media", { method: "POST" })).rejects.toBeInstanceOf(ApiError);
    expect(calls).toHaveLength(0);
  });

  it("不盖掉调用方给的 Accept", async () => {
    await apiFetch("/api/v1/media", { headers: { Accept: "text/plain" } });
    expect(headers(calls[0]?.init ?? {}).get("Accept")).toBe("text/plain");
  });

  it("取消原样传播，真实断网保留原因且不自动重试，网络恢复后可重新请求", async () => {
    const abort: unknown = runInNewContext(
      'Object.assign(new Error("用户取消"), { name: "AbortError" })',
    );
    expect(abort).not.toBeInstanceOf(Error);
    globalThis.fetch = vi.fn<typeof fetch>().mockRejectedValue(abort);
    await expect(apiFetch("/api/v1/media")).rejects.toBe(abort);

    const controller = new AbortController();
    const reason = new Error("切换了页面");
    globalThis.fetch = vi.fn<typeof fetch>().mockImplementation(async () => {
      controller.abort(reason);
      throw reason;
    });
    await expect(apiFetch("/api/v1/media", { signal: controller.signal })).rejects.toBe(reason);

    const cause = new TypeError("Failed to fetch");
    globalThis.fetch = vi.fn<typeof fetch>().mockRejectedValue(cause);
    const error: unknown = await apiFetch("/api/v1/media").catch((caught: unknown) => caught);
    expect(error).toBeInstanceOf(ApiError);
    expect(error).toBeInstanceOf(SharedApiError);
    expect(error).toMatchObject({ status: 0, code: "network.unavailable", cause });
    expect(fetch).toHaveBeenCalledTimes(1);

    stubFetch();
    await expect(apiFetch("/api/v1/media")).resolves.toHaveProperty("status", 200);
  });
});

describe("apiJson", () => {
  it("媒体保存失败保留业务校验、字段、请求编号和等待提示，并兼容旧错误构造", async () => {
    const response = new Response(
      JSON.stringify({
        title: "保存失败",
        detail: "文件名已被占用",
        code: "media.name_conflict",
        traceId: "media-validation-1",
        errors: ["请换一个文件名"],
        fieldErrors: { name: ["同一目录内不能重名"] },
      }),
      { status: 422, headers: { "X-Request-ID": "header-id", "Retry-After": "15" } },
    );
    const json = vi.spyOn(response, "json");
    globalThis.fetch = vi.fn<typeof fetch>().mockResolvedValue(response);
    const error: unknown = await apiJson("/api/v1/media/7", { method: "PATCH", body: "{}" }).catch(
      (caught: unknown) => caught,
    );
    expect(error).toBeInstanceOf(ApiError);
    expect(error).toBeInstanceOf(SharedApiError);
    expect(error).toMatchObject({
      status: 422,
      message: "文件名已被占用",
      code: "media.name_conflict",
      traceId: "media-validation-1",
      errors: ["请换一个文件名"],
      fieldErrors: { name: ["同一目录内不能重名"] },
      retryAfterSeconds: 15,
    });
    expect(json).toHaveBeenCalledTimes(1);
    expect(new ApiError(422, "原有调用")).toMatchObject({ status: 422, message: "原有调用" });

    globalThis.fetch = vi.fn<typeof fetch>().mockResolvedValue(
      new Response(
        JSON.stringify({
          title: "请稍后再试",
          errors: { file: ["上传过于频繁"] },
        }),
        { status: 429, headers: { "X-Request-ID": "media-throttle-1", "Retry-After": "2" } },
      ),
    );
    await expect(apiJson("/api/v1/media")).rejects.toMatchObject({
      status: 429,
      message: "请稍后再试",
      code: "http.429",
      traceId: "media-throttle-1",
      errors: { file: ["上传过于频繁"] },
      retryAfterSeconds: 2,
    });
  });

  it("服务器错误显示本地化编号，非 JSON 错误保持权限与文件大小提示", async () => {
    document.head.insertAdjacentHTML(
      "beforeend",
      '<script id="np-i18n" type="application/json">' +
        JSON.stringify({
          locale: "en",
          domains: {
            netpress: {
              messages: {
                "Errors.Reference": "Reference",
                "Api.YouDoNotHavePermissionOrYourSessionHasExpired":
                  "Permission denied or session expired",
                "Api.TheFileExceedsTheMaximumSize": "File too large",
                "Api.RequestFailed": "Request failed ({0})",
              },
            },
          },
        }) +
        "</script>",
    );
    globalThis.fetch = vi.fn<typeof fetch>().mockResolvedValue(
      new Response(
        JSON.stringify({
          detail: "暂时无法保存",
          code: "server.unavailable",
          traceId: "save-failed-1",
        }),
        { status: 503, headers: { "X-Request-ID": "header-id" } },
      ),
    );
    await expect(apiJson("/api/v1/media/7")).rejects.toMatchObject({
      status: 503,
      message: "暂时无法保存 (Reference: save-failed-1)",
      code: "server.unavailable",
      traceId: "save-failed-1",
    });

    for (const [status, message] of [
      [401, "Permission denied or session expired"],
      [403, "Permission denied or session expired"],
      [413, "File too large"],
      [502, "Request failed (502) (Reference: proxy-error-1)"],
    ] as const) {
      const response = new Response("<html>proxy error</html>", {
        status,
        headers: { "X-Request-ID": "proxy-error-1" },
      });
      const json = vi.spyOn(response, "json");
      globalThis.fetch = vi.fn<typeof fetch>().mockResolvedValue(response);
      await expect(apiJson("/api/v1/media")).rejects.toMatchObject({
        status,
        message,
        code: `http.${status}`,
        traceId: "proxy-error-1",
      });
      expect(json).toHaveBeenCalledTimes(1);
    }
  });

  it("成功的 JSON 与空响应保持既有结果，读取正文时的取消继续抛出", async () => {
    globalThis.fetch = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(new Response('{"id":7}'))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))
      .mockResolvedValueOnce(new Response(""));
    await expect(apiJson("/api/v1/media/7")).resolves.toEqual({ id: 7 });
    await expect(apiJson("/api/v1/media/7", { method: "DELETE" })).resolves.toBeNull();
    await expect(apiJson("/api/v1/media/7")).resolves.toBeNull();

    const abort: unknown = runInNewContext(
      'Object.assign(new Error("用户取消"), { name: "AbortError" })',
    );
    for (const status of [200, 500]) {
      const response = new Response(null, { status });
      vi.spyOn(response, "json").mockRejectedValue(abort);
      globalThis.fetch = vi.fn<typeof fetch>().mockResolvedValue(response);
      await expect(apiJson("/api/v1/media/7")).rejects.toBe(abort);
    }
  });
});

describe("readPaging", () => {
  it("读 X-Total-Count 与 X-Total-Pages", () => {
    const response = new Response("", {
      headers: { "X-Total-Count": "41", "X-Total-Pages": "2" },
    });
    expect(readPaging(response)).toEqual({ total: 41, totalPages: 2 });
  });

  it("头不在或不是数字按 0 算", () => {
    expect(readPaging(new Response(""))).toEqual({ total: 0, totalPages: 0 });
    expect(readPaging(new Response("", { headers: { "X-Total-Count": "x" } })).total).toBe(0);
  });
});
