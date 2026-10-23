import { beforeEach, describe, expect, it, vi } from "vitest";

import { ApiError, CSRF_HEADER, apiFetch, csrfToken, readPaging } from "./api";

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
