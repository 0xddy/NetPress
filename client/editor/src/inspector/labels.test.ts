import { describe, expect, it } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { enumLabel, enumOptions } from "./labels";
import { alignOptions } from "./supports";

describe("检查器的显示名", () => {
  it("对齐与垂直对齐有中文，别的原样", () => {
    expect(enumLabel("align", "wide")).toBe("宽");
    expect(enumLabel("verticalAlign", "bottom")).toBe("底");
    expect(enumLabel("tagName", "section")).toBe("section");
    expect(enumOptions("align", ["left", "center"])).toEqual([
      { value: "left", label: "左" },
      { value: "center", label: "中" },
    ]);
  });

  it("对齐选项：定义自己的 align 优先，其次 supports.align 前面加「无」，都没有就没有", () => {
    const image = CORE_BLOCKS.find((d) => d.name === "core/image")!;
    expect(alignOptions(image)!.map((o) => o.value)).toEqual([
      "none",
      "left",
      "center",
      "right",
      "wide",
      "full",
    ]);
    const group = {
      ...CORE_BLOCKS.find((d) => d.name === "core/group")!,
      supports: { align: ["wide", "full"] },
    };
    expect(alignOptions(group)!.map((o) => o.label)).toEqual(["无", "宽", "通栏"]);
    expect(
      alignOptions(CORE_BLOCKS.find((d) => d.name === "core/separator")!)?.map(
        (option) => option.value,
      ),
    ).toEqual(["none", "left", "center", "right", "wide", "full"]);
    expect(alignOptions(CORE_BLOCKS.find((d) => d.name === "core/freeform")!)).toBeNull();
  });
});
