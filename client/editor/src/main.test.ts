import { describe, expect, it } from "vitest";
import { loadDefinitions } from "./main";
import { CORE_BLOCKS } from "./schema/definitions";

function response(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json" },
  });
}

describe("取区块定义", () => {
  it("用 GET /blocks 的 items", async () => {
    const items = [
      {
        name: "acme/card",
        title: "卡片",
        category: "widgets",
        icon: "calendar",
        attributes: {},
        content: { kind: "none" },
      },
    ];
    const calls: string[] = [];
    const definitions = await loadDefinitions("/api/v1", async (input) => {
      calls.push(String(input));
      return response(200, { items });
    });
    expect(calls).toEqual(["/api/v1/blocks"]);
    expect(definitions.map((d) => d.name)).toEqual(["acme/card"]);
  });

  it("取不到就退回内置镜像", async () => {
    const definitions = await loadDefinitions("/api/v1", async () => response(500, { title: "x" }));
    expect(definitions).toBe(CORE_BLOCKS);
    const empty = await loadDefinitions("/api/v1", async () => response(200, { items: [] }));
    expect(empty).toBe(CORE_BLOCKS);
  });
});
