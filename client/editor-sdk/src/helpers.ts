/**
 * 编辑模块里常用的小工具：控件 id、插件自己的 API 基址、带防伪头的 JSON 请求。
 * 都是从示例插件写下来时重复出现的代码里抽的（Events 的「近期活动」）。
 */
import type { BlockDefinitionInfo, BlockEditContext, BlockEditProps } from "./editor.js";
import { __, sprintf } from "./i18n.js";

/** 控件的表单元素 id：与编辑器自动生成的那组同一套规则（`npe-{区块 id}-{属性名}`），不会撞。 */
export function controlId(props: Pick<BlockEditProps, "id">, name: string): string {
  return `npe-${props.id}-${name}`;
}

/**
 * 插件自己的 API 基址：`/api/v1` → `/api/{插件 id}/v1`（插件用 `shell.Api` 登记的端点都在这下面）。
 * 定义不是插件的（核心区块）给 null。
 */
export function pluginApi(
  context: Pick<BlockEditContext, "apiBase">,
  definition: Pick<BlockDefinitionInfo, "pluginId">,
): string | null {
  const id = definition.pluginId;
  if (!id || id === "netpress") return null;
  return `${context.apiBase.replace(/\/v1$/, "")}/${id}/v1`;
}

/** 请求出错时抛的错，带状态码。 */
export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
    this.name = "ApiError";
  }
}

/**
 * 带 cookie 与防伪头的 JSON 请求：GET 不带 body，其余把 body 编成 JSON；非 2xx 抛 ApiError
 * （message 取 Problem Details 的 detail / title）。204 给 undefined。
 */
export async function apiFetch<T = unknown>(
  context: Pick<BlockEditContext, "csrf">,
  url: string,
  init: {
    readonly method?: string | undefined;
    readonly body?: unknown;
    /** 条件写入时要求服务端内容仍处于这个 ETag。 */
    readonly ifMatch?: string | undefined;
    readonly signal?: AbortSignal | undefined;
    readonly fetcher?: typeof fetch | undefined;
  } = {},
): Promise<T> {
  const fetcher = init.fetcher ?? ((input, options) => fetch(input, options));
  const method = init.method ?? (init.body === undefined ? "GET" : "POST");
  const headers: Record<string, string> = {
    Accept: "application/json",
    [context.csrf.header]: context.csrf.token,
  };
  if (init.body !== undefined) headers["Content-Type"] = "application/json";
  if (init.ifMatch !== undefined) headers["If-Match"] = init.ifMatch;
  const response = await fetcher(url, {
    method,
    credentials: "same-origin",
    headers,
    ...(init.body !== undefined ? { body: JSON.stringify(init.body) } : {}),
    ...(init.signal ? { signal: init.signal } : {}),
  });
  if (!response.ok) {
    let message = sprintf(__("Helpers.RequestFailedHTTP"), response.status);
    try {
      const problem = (await response.json()) as { detail?: string; title?: string };
      message = problem.detail ?? problem.title ?? message;
    } catch {
      // 不是 JSON 就用默认那句
    }
    throw new ApiError(message, response.status);
  }
  if (response.status === 204) return undefined as T;
  return (await response.json()) as T;
}
