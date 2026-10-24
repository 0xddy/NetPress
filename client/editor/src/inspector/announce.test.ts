import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import type { ThemePalette } from "./controls/types";
import { attributeSaid } from "./announce";

const PALETTE: ThemePalette = {
  colors: [],
  fontSizes: [],
  spacing: [{ slug: "sp-3", name: "中", value: "1rem" }],
};

function definition(name: string): BlockDefinition {
  const found = CORE_BLOCKS.find((item) => item.name === name);
  if (!found) throw new Error(`没有 ${name}`);
  return found;
}

const image = definition("core/image");
const list = definition("core/list");

describe("检查器属性改动的播报", () => {
  it("对齐用显示名", () => {
    expect(attributeSaid(image, PALETTE, "align", "center")).toBe("对齐：中");
    expect(attributeSaid(image, PALETTE, "align", null)).toBe("对齐：无");
  });

  it("间距取主题预设的名字，空是「无」", () => {
    expect(attributeSaid(image, PALETTE, "padding", "sp-3")).toBe("内边距：中");
    expect(attributeSaid(image, PALETTE, "marginTop", "")).toBe("上外边距：无");
    expect(attributeSaid(image, PALETTE, "marginBottom", "sp-9")).toBe("下外边距：sp-9");
  });

  it("样式变体用它的显示名，空是「默认」", () => {
    const styled: BlockDefinition = { ...image, styles: [{ name: "frame", label: "描边" }] };
    expect(attributeSaid(styled, PALETTE, "style", "frame")).toBe("样式：描边");
    expect(attributeSaid(styled, PALETTE, "style", null)).toBe("样式：默认");
  });

  it("开关说开 / 关", () => {
    expect(attributeSaid(list, PALETTE, "ordered", true)).toBe("有序：开");
    expect(attributeSaid(list, PALETTE, "ordered", false)).toBe("有序：关");
  });

  it("看得见的那些不播：文字、地址、数字、不认识的属性", () => {
    expect(attributeSaid(image, PALETTE, "alt", "一只猫")).toBeNull();
    expect(attributeSaid(image, PALETTE, "src", "/media/1.png")).toBeNull();
    expect(attributeSaid(image, PALETTE, "width", 320)).toBeNull();
    expect(attributeSaid(image, PALETTE, "没这个属性", "x")).toBeNull();
  });
});
