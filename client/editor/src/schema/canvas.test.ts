import { describe, expect, it } from "vitest";
import { canvasModel, consumedAttribute, readTableRows, readTableRowData } from "./canvas";
import { CORE_BLOCKS, indexDefinitions } from "./definitions";

const defs = indexDefinitions(CORE_BLOCKS);

describe("画布内容模型", () => {
  it("图片与图集的说明是内容，表格的 rows 是内容，其他按定义", () => {
    expect(canvasModel(defs.get("core/image")!)).toEqual({ kind: "caption", attribute: "caption" });
    expect(canvasModel(defs.get("core/gallery")!)).toEqual({
      kind: "caption",
      attribute: "caption",
    });
    expect(canvasModel(defs.get("core/table")!)).toEqual({ kind: "table", attribute: "rows" });
    expect(canvasModel(defs.get("core/video")!)).toEqual({ kind: "caption", attribute: "caption" });
    expect(canvasModel(defs.get("core/paragraph")!)).toEqual({ kind: "default" });
    expect(consumedAttribute(defs.get("core/image")!)).toBe("caption");
    expect(consumedAttribute(defs.get("core/separator")!)).toBeNull();
  });

  it("rows 读成规整的二维数组：补齐短行、坏数据按空格、至少一行一格", () => {
    expect(readTableRows([{ cells: ["a", "b"] }, { cells: ["c"] }])).toEqual([
      ["a", "b"],
      ["c", ""],
    ]);
    expect(readTableRows([{ cells: [1, null, "x"] }])).toEqual([["", "", "x"]]);
    expect(readTableRows(undefined)).toEqual([[""]]);
    expect(readTableRows([{}])).toEqual([[""]]);
    expect(readTableRows("nope")).toEqual([[""]]);
  });
});

it("方向与原行对应，异常行不挤掉相邻行，非法和多余方向丢弃", () => {
  expect(
    readTableRowData([
      { cells: ["a", "b"], alignments: ["right", null, "left"] },
      null,
      { cells: ["c"], alignments: ["center"] },
      { cells: ["d"], alignments: ["RIGHT", "justify"] },
    ]),
  ).toEqual([
    { cells: ["a", "b"], alignments: ["right", null] },
    { cells: ["", ""] },
    { cells: ["c", ""], alignments: ["center", null] },
    { cells: ["d", ""] },
  ]);
});
