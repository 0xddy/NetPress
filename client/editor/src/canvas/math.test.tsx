import { __ } from "@netpress/editor-sdk";
import { act } from "preact/test-utils";
import { redo, undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import type * as Temml from "temml";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { createCanvas } from "./create";

const converterGate = vi.hoisted(() => {
  let resolve!: () => void;
  const ready = new Promise<void>(release => { resolve = release; });
  return { ready, release: () => resolve(), entered: false };
});
vi.mock("temml", async importOriginal => {
  converterGate.entered = true;
  await converterGate.ready;
  const actual = await importOriginal<typeof Temml>();
  return { ...actual, default: { ...actual.default, renderToString: vi.fn(actual.default.renderToString) } };
});

it("数学区块同一文档：分数矩阵、错误源码、恢复历史及失效异步请求", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const announce = vi.fn(), changed = vi.fn();
  let canvas = createCanvas(mount, { definitions: CORE_BLOCKS, announce, onChange: changed, tree: { v: 1, blocks: [
    { id: "math", type: "core/math" },
    { id: "deferred-delete", type: "core/math" },
    { id: "initial-error", type: "core/math" },
    { id: "initial", type: "core/math" },
    { id: "next", type: "core/paragraph", attrs: { text: "next" } },
  ] } });
  let view = canvas.view;
  const flush = async () => { await act(() => new Promise(resolve => setTimeout(resolve, 15))); };
  const found = (id = "math") => findById(view.state.doc, id)!;
  const textarea = () => document.querySelector<HTMLTextAreaElement>(`textarea[aria-label="${__("MathBlock.Syntax")}"]`);
  const select = async (id = "math") => { act(() => view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)))); await flush(); };
  const input = (latex: string) => { act(() => { textarea()!.value = latex; textarea()!.dispatchEvent(new Event("input", { bubbles: true })); }); };
  const math = () => (view.nodeDOM(found().pos) as HTMLElement).querySelector("math");
  try {
    await flush();
    expect(converterGate.entered).toBe(false);
    expect(changed).not.toHaveBeenCalled();
    expect(found("initial").node.attrs.mathML).toBeNull();
    // 首次模块加载被显式挂起；离开、关闭或删块均不能吞掉已经输入的源码。
    await select(); input("first-load");
    expect(found().node.attrs).toMatchObject({ latex: "first-load", mathML: "" });
    await select("next");
    expect(converterGate.entered).toBe(true);
    act(() => { undo(view.state, view.dispatch); }); await flush();
    expect(found().node.attrs.latex).toBeNull();
    act(() => { redo(view.state, view.dispatch); }); await flush();
    expect(found().node.attrs).toMatchObject({ latex: "first-load", mathML: "" });
    await select("deferred-delete"); input("deleted-source");
    act(() => view.dispatch(view.state.tr.delete(found("deferred-delete").pos, found("deferred-delete").pos + found("deferred-delete").node.nodeSize)));
    expect(findById(view.state.doc, "deferred-delete")).toBeNull();
    const beforeModule = canvas.getTree();
    converterGate.release();
    const renderer = vi.mocked((await import("temml")).default.renderToString);
    await flush(); expect(canvas.getTree()).toEqual(beforeModule);
    act(() => { undo(view.state, view.dispatch); });
    expect(found("deferred-delete").node.attrs).toMatchObject({ latex: "deleted-source", mathML: "" });
    await flush();
    act(() => { undo(view.state, view.dispatch); }); await flush();
    expect(found("deferred-delete").node.attrs.latex).toBeNull();
    await select("next"); expect(textarea()).toBeNull();
    await select();
    expect(textarea()?.placeholder).toBe(__("MathBlock.Placeholder"));
    input("\\frac{a}{b}"); await flush();
    expect(renderer).toHaveBeenCalledWith("\\frac{a}{b}", { displayMode: true, annotate: true, trust: false, throwOnError: true });
    expect(found().node.attrs).toMatchObject({ latex: "\\frac{a}{b}" });
    expect(math()?.getAttribute("display")).toBe("block");
    expect(math()?.querySelector("mfrac")).not.toBeNull();
    expect(math()?.querySelector("annotation")?.textContent).toBe("\\frac{a}{b}");
    const fraction = found().node.attrs.mathML;
    input("\\begin{pmatrix}a&b\\\\c&d\\end{pmatrix}"); await flush();
    expect(math()?.querySelectorAll("mtr")).toHaveLength(2);
    expect(math()?.querySelector("mtd")?.getAttribute("style")).toContain("padding-left:0em");
    expect(math()?.querySelectorAll("mtd")[1]?.getAttribute("style")).toContain("padding-right:0em");
    expect(found().node.attrs.mathML).not.toBe(fraction);
    const matrix = found().node.attrs.mathML;
    input("\\frac{"); await flush();
    expect(found().node.attrs).toMatchObject({ latex: "\\frac{", mathML: "" });
    expect(math()).toBeNull();
    expect(document.querySelector(".npe-math__error")?.textContent).toContain(__("MathBlock.Error").split("{0}")[0]);
    expect(announce).toHaveBeenCalledWith(expect.stringContaining(__("MathBlock.ParseError").split("{0}")[0]!));
    input("x^2"); await flush();
    expect(math()?.querySelector("msup")).not.toBeNull();
    expect(document.querySelector(".npe-math__error")).toBeNull();
    act(() => { undo(view.state, view.dispatch); }); await flush();
    expect(found().node.attrs).toMatchObject({ latex: "\\frac{", mathML: "" });
    act(() => { undo(view.state, view.dispatch); }); await flush();
    expect(found().node.attrs.mathML).toBe(matrix);
    act(() => { redo(view.state, view.dispatch); redo(view.state, view.dispatch); }); await flush();
    expect(found().node.attrs.latex).toBe("x^2");
    expect(math()?.querySelector("msup")).not.toBeNull();
    expect(found().node.attrs.mathML).toContain("msup");
    input("\\color{red}{x}"); await flush();
    expect(found().node.attrs.mathML).toContain("color:#ff0000");
    expect(math()?.querySelector("[style]")?.getAttribute("style")).toContain("color:#ff0000");
    act(() => { undo(view.state, view.dispatch); }); await flush();
    input("late-close");
    act(() => { textarea()!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })); });
    await flush();
    expect(found().node.attrs).toMatchObject({ latex: "late-close", mathML: "" });
    expect(textarea()).toBeNull();
    act(() => { undo(view.state, view.dispatch); }); await flush();
    expect(found().node.attrs.latex).toBe("x^2");
    expect(found().node.attrs.mathML).toContain("msup");
    await select("next"); await select();
    input("late-selection"); await select("next"); await select();
    expect(found().node.attrs).toMatchObject({ latex: "late-selection", mathML: "" });
    input("late-readonly"); view.setProps({ editable: () => false }); await flush();
    expect(found().node.attrs).toMatchObject({ latex: "late-readonly", mathML: "" }); expect(textarea()?.disabled).toBe(true);
    view.setProps({ editable: () => true }); await flush();
    input("late-undo"); act(() => { undo(view.state, view.dispatch); }); await flush();
    expect(found().node.attrs).toMatchObject({ latex: "late-readonly", mathML: "" });
    await select(); input("late-delete");
    act(() => view.dispatch(view.state.tr.delete(found().pos, found().pos + found().node.nodeSize))); await flush();
    expect(findById(view.state.doc, "math")).toBeNull();
    await select("next"); expect(textarea()).toBeNull();
    // 同一文档以只读和可编辑模式重开，初始派生结果只在可编辑视图进入下一次保存。
    act(() => view.dispatch(view.state.tr.setNodeAttribute(found("initial").pos, "latex", "\\frac{1}{2}")
      .setNodeAttribute(found("initial-error").pos, "latex", "\\frac{")));
    const saved = canvas.getTree();
    canvas.destroy();
    canvas = createCanvas(mount, { definitions: CORE_BLOCKS, announce, onChange: changed, tree: saved });
    view = canvas.view;
    view.setProps({ editable: () => false }); changed.mockClear();
    await flush();
    expect(canvas.getTree()).toEqual(saved); expect(changed).not.toHaveBeenCalled();
    expect(found("initial").node.attrs.mathML).toBeNull();
    canvas.destroy();
    canvas = createCanvas(mount, { definitions: CORE_BLOCKS, announce, onChange: changed, tree: saved });
    view = canvas.view; changed.mockClear();
    await flush();
    expect(found("initial").node.attrs.mathML).toContain("mfrac");
    expect(found("initial-error").node.attrs.latex).toBe("\\frac{");
    expect(found("initial-error").node.attrs.mathML).toBeNull();
    expect(changed).not.toHaveBeenCalled();
    expect(undo(view.state, view.dispatch)).toBe(false);
    const initialMathML = found("initial").node.attrs.mathML;
    act(() => view.dispatch(view.state.tr.insertText("saved-edit", found("next").pos + 1)));
    expect(changed).toHaveBeenCalledTimes(1);
    expect(changed.mock.lastCall?.[0].blocks.find((block: { id: string }) => block.id === "initial")?.attrs?.mathML).toBe(initialMathML);
    // 豁免只属于 mathML AttrStep；借同名 meta 改作者源码仍必须发出变更通知。
    act(() => view.dispatch(view.state.tr.setNodeAttribute(found("initial").pos, "latex", "spoofed-source")
      .setMeta("mathInitialProjection", true).setMeta("addToHistory", false)));
    expect(changed).toHaveBeenCalledTimes(2);
    expect(changed.mock.lastCall?.[0].blocks.find((block: { id: string }) => block.id === "initial")?.attrs?.latex).toBe("spoofed-source");
  } finally { converterGate.release(); canvas.destroy(); mount.remove(); }
}, 15000);
