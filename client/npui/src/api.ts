// 后台页面调 REST API v1 的小壳。
// cookie 登录（同源，带上 cookie），写请求自动加防伪头 X-CSRF-Token（ApiOptions.CsrfHeaderName），
// 令牌从页面的 <meta name="np-csrf" content="…"> 读；meta 不在时写请求直接失败，不去碰服务器。
// 不挂任何 data-np-*；只被 behaviors/ 里的模块引用。

import { __, sprintf } from "@netpress/i18n";
import {
  ApiError as SharedApiError,
  isAbortError,
  readApiError,
} from "@netpress/editor-sdk/errors";
import type { ApiErrorDetails } from "@netpress/editor-sdk/errors";

/** 防伪头的名字（和 ApiOptions.CsrfHeaderName 对齐）。 */
export const CSRF_HEADER = "X-CSRF-Token";

const CSRF_META = "meta[name='np-csrf']";
const SAFE_METHODS = new Set(["GET", "HEAD", "OPTIONS"]);

/** 共用错误协议，保留后台页面既有的状态码 / 消息构造顺序。 */
export class ApiError extends SharedApiError {
  constructor(status: number, message: string, details: ApiErrorDetails = {}) {
    super(message, status, details);
  }
}

/** 读页面上的防伪令牌；meta 不在或为空给 null。 */
export function csrfToken(): string | null {
  const meta = document.querySelector<HTMLMetaElement>(CSRF_META);
  const token = meta?.content ?? "";
  return token.length > 0 ? token : null;
}

/** 读页面配置的防伪请求头名；缺省为 <see cref="CSRF_HEADER"/>。 */
export function csrfHeader(): string {
  const meta = document.querySelector<HTMLMetaElement>(CSRF_META);
  const name = meta?.dataset["header"]?.trim() ?? "";
  return name.length > 0 ? name : CSRF_HEADER;
}

/** 调 API：同源 cookie、Accept: application/json，非安全方法自动带防伪头。 */
export async function apiFetch(path: string, init?: RequestInit): Promise<Response> {
  const method = (init?.method ?? "GET").toUpperCase();
  const headers = new Headers(init?.headers);
  if (!headers.has("Accept")) {
    headers.set("Accept", "application/json");
  }

  if (!SAFE_METHODS.has(method)) {
    const token = csrfToken();
    if (token === null) {
      throw new ApiError(0, __("Api.ThePageIsMissingAnAntiForgeryTokenPleaseReload"));
    }

    headers.set(csrfHeader(), token);
  }

  try {
    return await fetch(path, { ...init, method, headers, credentials: "same-origin" });
  } catch (error) {
    if (init?.signal?.aborted || isAbortError(error)) throw error;
    throw new ApiError(0, __("Service.NetworkUnavailablePleaseTryAgainLater"), {
      code: "network.unavailable",
      cause: error,
    });
  }
}

/** 调 API 并读 JSON；状态码不是 2xx 时抛 ApiError（尽量用 ProblemDetails 里的话）。 */
export async function apiJson<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await apiFetch(path, init);
  if (!response.ok) {
    const error = await readApiError(
      response,
      problemText(null, response.status),
      __("Errors.Reference"),
    );
    throw new ApiError(error.status, error.message, error);
  }

  return (await readJson(response, init?.signal)) as T;
}

/** 分页头（Paging.WriteHeaders 写的 X-Total-Count / X-Total-Pages）。 */
export interface Paging {
  /** 总条数。 */
  total: number;

  /** 总页数。 */
  totalPages: number;
}

/** 读分页头；头不在或不是数字时按 0 算。 */
export function readPaging(response: Response): Paging {
  return {
    total: header(response, "X-Total-Count"),
    totalPages: header(response, "X-Total-Pages"),
  };
}

/** 从 ProblemDetails 里取一句能给用户看的话；取不到按状态码给一句。 */
export function problemText(payload: unknown, status: number): string {
  if (typeof payload === "object" && payload !== null) {
    const record = payload as Record<string, unknown>;
    for (const key of ["detail", "title"]) {
      const value = record[key];
      if (typeof value === "string" && value.length > 0) {
        return value;
      }
    }
  }

  if (status === 401 || status === 403) {
    return __("Api.YouDoNotHavePermissionOrYourSessionHasExpired");
  }

  if (status === 413) {
    return __("Api.TheFileExceedsTheMaximumSize");
  }

  return sprintf(__("Api.RequestFailed"), String(status));
}

function header(response: Response, name: string): number {
  const raw = response.headers.get(name);
  if (raw === null) {
    return 0;
  }

  const value = Number.parseInt(raw, 10);
  return Number.isFinite(value) && value >= 0 ? value : 0;
}

async function readJson(response: Response, signal?: AbortSignal | null): Promise<unknown> {
  try {
    return await response.json();
  } catch (error) {
    if (signal?.aborted || isAbortError(error)) throw error;
    // 204、空响应或不是 JSON
    return null;
  }
}
