import { closeHistory, redo, undo } from "prosemirror-history";
import { expect, it, vi } from "vitest";
import { createCanvas } from "./create";
import { linkMove } from "./linked-history";
import { CORE_BLOCKS } from "../schema/definitions";

it("模板与部件的移动只在两端历史对齐时一起撤销和重做", () => {
  const create = (...texts: string[]) => createCanvas(document.createElement("div"), {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: texts.map(text => ({ id: text, type: "core/paragraph", attrs: { text } })) },
  });
  const root = create("moving", "staying");
  const part = create("footer");
  try {
    const source = root.view;
    const target = part.view;
    const blocked = vi.fn();
    const changed = vi.fn();
    const node = source.state.doc.firstChild!;
    const moved = linkMove(source, closeHistory(source.state.tr.delete(0, node.nodeSize)),
      target, closeHistory(target.state.tr.insert(0, target.state.schema.nodeFromJSON(node.toJSON()))), blocked, changed);
    expect(moved).not.toBeNull();
    const documents = () => [source.state.doc.textContent, target.state.doc.textContent];
    expect(documents()).toEqual(["staying", "movingfooter"]);
    source.dispatch(closeHistory(source.state.tr.insertText("later", 1)));
    expect(undo(target.state, target.dispatch)).toBe(true);
    expect(blocked).toHaveBeenCalledOnce();
    expect(documents()).toEqual(["laterstaying", "movingfooter"]);
    undo(source.state, source.dispatch);
    undo(target.state, target.dispatch);
    expect(documents()).toEqual(["movingstaying", "footer"]);
    expect(moved?.applied).toBe(false);
    redo(source.state, source.dispatch);
    expect(documents()).toEqual(["staying", "movingfooter"]);
    expect(moved?.applied).toBe(true);
    expect(changed).toHaveBeenCalledTimes(2);
  } finally {
    part.destroy();
    root.destroy();
  }
});
