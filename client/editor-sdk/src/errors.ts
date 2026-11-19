/** 跨编辑器与后台页面共用的错误协议；此入口不依赖 UI 运行时。 */
export type FieldErrors = Readonly<Record<string, readonly string[]>>;

export interface ApiErrorDetails {
  readonly code?: string | undefined;
  readonly traceId?: string | undefined;
  readonly errors?: readonly string[] | FieldErrors | undefined;
  readonly fieldErrors?: FieldErrors | undefined;
  readonly retryAfterSeconds?: number | undefined;
  readonly cause?: unknown;
}

/** 保留旧的 message/status 构造签名，结构化信息只作增量扩展。 */
export class ApiError extends Error implements ApiErrorDetails {
  readonly code: string | undefined;
  readonly traceId: string | undefined;
  readonly errors: readonly string[] | FieldErrors | undefined;
  readonly fieldErrors: FieldErrors | undefined;
  readonly retryAfterSeconds: number | undefined;

  constructor(message: string, readonly status: number, details: ApiErrorDetails = {}) {
    super(message, { cause: details.cause });
    this.name = "ApiError";
    this.code = details.code;
    this.traceId = details.traceId;
    this.errors = details.errors;
    this.fieldErrors = details.fieldErrors;
    this.retryAfterSeconds = details.retryAfterSeconds;
  }
}

function object(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function text(value: unknown): string | undefined {
  return typeof value === "string" && value.trim() ? value : undefined;
}

function fields(value: unknown): FieldErrors | undefined {
  if (!object(value)) return undefined;
  return Object.fromEntries(Object.entries(value).filter((entry): entry is [string, string[]] =>
    Array.isArray(entry[1]) && entry[1].every((item: unknown) => typeof item === "string")));
}

/** 跨 realm 的 DOMException 也按原始取消传播。 */
export function isAbortError(error: unknown): boolean {
  return object(error) && error.name === "AbortError";
}

/** 解析一次响应；不丢失错误码、字段、编号或等待提示，也不自动重试请求。 */
export async function readApiError(response: Response, fallback: string, referenceLabel?: string): Promise<ApiError> {
  let payload: unknown;
  try {
    payload = await response.json();
  } catch (error) {
    if (isAbortError(error)) throw error;
  }
  const problem = object(payload) ? payload : {};
  const traceId = text(problem.traceId) ?? text(response.headers.get("X-Request-ID"));
  let message = text(problem.detail) ?? text(problem.title) ?? fallback;
  if (response.status >= 500 && traceId && referenceLabel) message += ` (${referenceLabel}: ${traceId})`;
  const rawRetry = response.headers.get("Retry-After");
  const retry = rawRetry === null ? NaN : /^\d+$/.test(rawRetry.trim())
    ? Number(rawRetry) : Math.ceil((Date.parse(rawRetry) - Date.now()) / 1000);
  return new ApiError(message, response.status, {
    code: text(problem.code) ?? `http.${response.status}`,
    traceId,
    errors: Array.isArray(problem.errors) && problem.errors.every((item: unknown) => typeof item === "string")
      ? problem.errors as string[] : fields(problem.errors),
    fieldErrors: fields(problem.fieldErrors),
    retryAfterSeconds: Number.isFinite(retry) ? Math.max(0, retry) : undefined,
  });
}
