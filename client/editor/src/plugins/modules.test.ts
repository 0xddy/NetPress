import { defineBlockEditor } from "@netpress/editor-sdk";
import { describe, expect, it } from "vitest";
import type { BlockDefinition } from "../schema/definitions";
import { createModuleRegistry } from "./modules";
import { createBindingModules } from "./binding-modules";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

function definition(partial: Partial<BlockDefinition> = {}): BlockDefinition {
  return {
    name: "acme/card",
    title: "卡片",
    category: "widgets",
    icon: "package",
    attributes: {},
    content: { kind: "none" },
    pluginId: "acme",
    editor: "/_plugins/acme/1.0.0/admin/card.js",
    ...partial,
  };
}

describe("编辑模块注册表", () => {
  it("绑定来源按站内地址共享一次加载；未知、跨域及损坏的模块继续使用预览", async () => {
    const calls: string[] = [];
    const editor = { getValues: () => "text" };
    const modules = createBindingModules(
      { first: "/plugin.js", alias: "/plugin.js", broken: "/broken.js", external: "//external.invalid/a.js", invalid: "//[" },
      async (url) => {
        calls.push(url);
        if (url.endsWith("broken.js")) throw new Error();
        return { default: editor };
      },
    );
    expect(calls).toHaveLength(0);
    expect(await Promise.all([modules.load("first"), modules.load("alias")])).toEqual([editor, editor]);
    expect(await modules.load("broken")).toBeNull();
    for (const source of ["external", "invalid", "toString"]) expect(modules.load(source)).toBeUndefined();
    expect(calls).toHaveLength(2);
  });
  it("默认导出 defineBlockEditor 的结果就登记；同一区块只取一次；取回来通知订阅者", async () => {
    const calls: string[] = [];
    const editor = defineBlockEditor({ edit: () => null });
    const registry = createModuleRegistry((url) => {
      calls.push(url);
      return Promise.resolve({ default: editor });
    });
    const seen: string[] = [];
    registry.subscribe((name) => seen.push(name));
    const def = definition();
    expect(registry.get(def.name)).toBeUndefined();
    expect(registry.settled(def.name)).toBe(false);
    const [a, b] = await Promise.all([registry.load(def), registry.load(def)]);
    expect(a).toBe(editor);
    expect(b).toBe(editor);
    expect(calls).toEqual(["/_plugins/acme/1.0.0/admin/card.js"]);
    expect(registry.get(def.name)).toBe(editor);
    expect(registry.settled(def.name)).toBe(true);
    expect(seen).toEqual(["acme/card"]);
    await registry.load(def);
    expect(calls).toHaveLength(1);
  });

  it("没有 editor 的定义直接是 null；取不到或不合法也是 null（服务端预览兜底）", async () => {
    const registry = createModuleRegistry((url) =>
      url.endsWith("bad.js")
        ? Promise.resolve({ default: { nope: true } })
        : Promise.reject(new Error("404")),
    );
    expect(await registry.load(definition({ editor: null }))).toBeNull();
    expect(await registry.load(definition({ name: "acme/bad", editor: "/bad.js" }))).toBeNull();
    expect(await registry.load(definition({ name: "acme/gone", editor: "/gone.js" }))).toBeNull();
    expect(registry.settled("acme/gone")).toBe(true);
    expect(registry.get("acme/gone")).toBeUndefined();
  });

  it("编辑器样式表挂一次", async () => {
    const registry = createModuleRegistry(() =>
      Promise.resolve({ default: defineBlockEditor({ edit: () => null }) }),
    );
    const def = definition({ editorStyle: "/_plugins/acme/1.0.0/admin/card.css" });
    await registry.load(def);
    await registry.load(definition({ name: "acme/other", editorStyle: def.editorStyle ?? null }));
    await flush();
    expect(document.head.querySelectorAll("link[data-npe-plugin]")).toHaveLength(1);
    document.head.querySelector("link[data-npe-plugin]")?.remove();
  });
});
