import { afterEach, describe, expect, it, vi } from "vitest";
import { api, ApiError, call, worthRetrying } from "./client";

function answerWith(response: Response) {
  const fetchMock = vi.fn<(request: Request) => Promise<Response>>(async () => response);
  vi.stubGlobal("fetch", fetchMock);
  return fetchMock;
}

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe("call", () => {
  it("returns the parsed body of a successful answer", async () => {
    answerWith(json({ text: "## Must\n" }));

    const reply = await call(api.GET("/api/persona"));

    expect(reply).toEqual({ text: "## Must\n" });
  });

  it("sends the JSON content type with a write, even without a body", async () => {
    const fetchMock = answerWith(json({}));

    await call(api.POST("/api/reindex"));

    expect(fetchMock.mock.calls[0]?.[0].headers.get("Content-Type")).toBe("application/json");
  });

  it("throws the service's error name and message", async () => {
    answerWith(json({ error: "MemoryNotFound", message: "No such page." }, 404));

    const failure = await call(api.GET("/api/pages/{slug}", { params: { path: { slug: "gone" } } })).catch(
      (error: unknown) => error,
    );

    expect(failure).toBeInstanceOf(ApiError);
    expect(failure).toMatchObject({ status: 404, error: "MemoryNotFound", message: "No such page." });
  });

  it("throws a refused write's message without an error name", async () => {
    answerWith(json({ status: "refused", message: "Workstream exists." }, 422));

    const failure = await call(api.POST("/api/workstreams", { body: { name: "dup", summary: "Dup" } })).catch(
      (error: unknown) => error,
    );

    expect(failure).toMatchObject({ status: 422, error: null, message: "Workstream exists." });
  });

  it("throws an unnamed error when the failure is not the service's", async () => {
    answerWith(new Response("Bad gateway", { status: 502 }));

    const failure = await call(api.GET("/api/status")).catch((error: unknown) => error);

    expect(failure).toMatchObject({ status: 502, error: null });
  });
});

describe("worthRetrying", () => {
  it("asks again after a failure on the way or of the service, up to three times, but not after a refusal", () => {
    expect(worthRetrying(0, new TypeError("Failed to fetch"))).toBe(true);
    expect(worthRetrying(0, new ApiError(503, { error: "Unavailable", message: "restarting" }))).toBe(true);
    expect(worthRetrying(3, new ApiError(503, { error: "Unavailable", message: "restarting" }))).toBe(false);
    expect(worthRetrying(0, new ApiError(404, { error: "MemoryNotFound", message: "no page" }))).toBe(false);
  });
});
