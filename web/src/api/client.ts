import createClient from "openapi-fetch";
import type { components, paths } from "./schema";

type ApiFailure = components["schemas"]["ApiFailure"];

export class ApiError extends Error {
  readonly status: number;
  readonly code: string | null;

  constructor(status: number, message: string, code: string | null = null) {
    super(message);
    this.name = "ApiError";
    this.status = status;
    this.code = code;
  }
}

const origin =
  typeof window !== "undefined" && window.location?.origin && window.location.origin !== "null"
    ? window.location.origin
    : "http://localhost";

export const api = createClient<paths>({
  baseUrl: origin,
  fetch: (request) => globalThis.fetch(request),
});

export async function call<T>(request: Promise<{ data?: T; error?: unknown; response: Response }>): Promise<T> {
  const { data, error, response } = await request;
  if (data !== undefined && response.ok) {
    return data;
  }
  const failure = error as Partial<ApiFailure> | undefined;
  const message =
    typeof failure?.message === "string" && failure.message.trim() !== "" ? failure.message : `HTTP ${response.status}`;
  const code = typeof failure?.error === "string" ? failure.error : null;
  throw new ApiError(response.status, message, code);
}
