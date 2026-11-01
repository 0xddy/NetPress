import type { Block, BlockTree, BlockVisibility } from "@netpress/editor-sdk";
import { redo, redoDepth, undo, undoDepth } from "prosemirror-history";
import { NodeSelection, TextSelection, type Command, type Transaction } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { VISIBILITY_ATTR } from "../schema/schema";
import { duplicateBlocks, moveBlocks, removeBlocks, transformBlock } from "./blocks";
import { createCanvas, type Canvas } from "./create";
import { setBlockLock } from "./locks";
import {
  currentViewport,
  setBlocksVisibility,
  setBlockVisibility,
  setVisibilityViewport,
  visibilityKey,
  visibilityTargets,
  type BlockViewport,
} from "./visibility";

let canvas: Canvas;
afterEach(() => {
  canvas?.destroy();
  document.body.replaceChildren();
});

it("可见性在设备预览、批量独立历史、转换复制与保存重开中保留，并兼容锁、绑定和未知区块", () => {
  const element = document.createElement("div");
  document.body.append(element);
  const mobileOnly: BlockVisibility = { viewport: { mobile: false, futureDevice: false } };
  const allDevices: BlockVisibility = {
    viewport: { desktop: false, tablet: false, mobile: false },
  };
  const peerVisibility = {
    viewport: { tablet: false, mobile: true, futureDevice: true },
    futurePolicy: { mode: "保留扩展规则" },
  };
  const tracked = {
    id: "tracked",
    type: "core/paragraph",
    name: "活动引言",
    attrs: {
      text: "保留<strong>正文</strong>",
      lock: { move: true, remove: true },
      future: { value: 7 },
    },
    bindings: { text: { source: "core/field", args: { key: "introduction" } } },
  } satisfies Block;
  const initial: BlockTree = {
    v: 1,
    ignoredHookedBlocks: ["future/banner"],
    blocks: [
      tracked,
      { id: "other", type: "core/paragraph", attrs: { text: "后文" } },
      { id: "omitted", type: "core/paragraph", visibility: false, attrs: { text: "省略" } },
      { id: "devices", type: "core/paragraph", visibility: allDevices, attrs: { text: "隐藏" } },
      { id: "disabled-partial", type: "core/separator", visibility: allDevices },
      { id: "disabled-omitted", type: "core/separator", visibility: false },
      {
        id: "unknown-omitted",
        type: "missing/block",
        name: "未知区块",
        visibility: false,
        attrs: { future: { value: 9 }, lock: { remove: true } },
        bindings: tracked.bindings,
        children: [{ id: "unknown-child", type: "missing/child", attrs: { value: 3 } }],
      },
      { id: "unknown-partial", type: "missing/block", visibility: allDevices },
      {
        id: "split",
        type: "core/quote",
        name: "两段引用",
        visibility: mobileOnly,
        attrs: { text: "引用第一段", future: { value: 11 } },
        children: [{ id: "split-child", type: "core/paragraph", attrs: { text: "引用第二段" } }],
      },
      {
        id: "batch-peer",
        type: "core/paragraph",
        name: "批量后段",
        visibility: peerVisibility,
        attrs: { text: "批量第二段", future: { value: 13 } },
      },
      { id: "quote", type: "core/quote", attrs: { text: "前引用" } },
      { id: "markdown", type: "core/paragraph", visibility: false, attrs: { text: "&gt;" } },
    ],
  };
  const onChange = vi.fn<(tree: BlockTree) => void>();
  const onTransaction = vi.fn<(transaction: Transaction) => void>();
  const options = {
    definitions: CORE_BLOCKS.map((definition) =>
      definition.name === "core/separator"
        ? { ...definition, supports: { ...definition.supports, visibility: false } }
        : definition,
    ),
    onChange,
    onTransaction,
  };
  canvas = createCanvas(element, { ...options, tree: initial });
  let { view, codec } = canvas;
  const run = (command: Command) => command(view.state, view.dispatch, view);
  const find = (id: string) => canvas.getTree().blocks.find((block) => block.id === id)!;
  const position = (id: string) => {
    let found = -1;
    view.state.doc.descendants((node, pos) => {
      if (node.attrs.id === id) found = pos;
    });
    expect(found, id).toBeGreaterThanOrEqual(0);
    return found;
  };
  const select = (id: string) => {
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, position(id))));
  };
  const expectHidden = (id: string, hidden: boolean) => {
    const dom = view.nodeDOM(position(id));
    expect(dom, id).toBeInstanceOf(HTMLElement);
    expect((dom as HTMLElement).classList.contains("npe-block-hidden"), id).toBe(hidden);
  };
  const switchViewport = (viewport: BlockViewport) => {
    const doc = view.state.doc;
    const body = JSON.stringify(canvas.getTree());
    const changes = onChange.mock.calls.length;
    const undos = undoDepth(view.state);
    const redos = redoDepth(view.state);
    setVisibilityViewport(view, viewport);
    expect(currentViewport(view.state)).toBe(viewport);
    expect(visibilityKey.getState(view.state)).toBe(viewport);
    expect(view.state.doc).toBe(doc);
    expect(JSON.stringify(canvas.getTree())).toBe(body);
    expect(onChange).toHaveBeenCalledTimes(changes);
    expect(undoDepth(view.state)).toBe(undos);
    expect(redoDepth(view.state)).toBe(redos);
    const transaction = onTransaction.mock.lastCall![0];
    expect(transaction.docChanged).toBe(false);
    expect(transaction.getMeta("addToHistory")).toBe(false);
  };

  expect(canvas.getTree()).toEqual(initial);
  expect(view.state.doc.nodeAt(position("tracked"))!.attrs[VISIBILITY_ATTR]).toBeNull();
  expect(currentViewport(view.state)).toBe("desktop");
  expect(visibilityKey.getState(view.state)).toBe("desktop");
  expect(run(setBlockVisibility(codec, "tracked", null))).toBe(false);

  // 禁用能力的已知区块忽略设备条件，但仍尊重完全省略；未知区块仅往返保存。
  for (const viewport of ["tablet", "mobile", "desktop"] as const) {
    switchViewport(viewport);
    expectHidden("tracked", false);
    expectHidden("omitted", true);
    expectHidden("devices", true);
    expectHidden("disabled-partial", false);
    expectHidden("disabled-omitted", true);
    expectHidden("unknown-omitted", false);
    expectHidden("unknown-partial", false);
  }
  for (const id of [
    "disabled-partial",
    "disabled-omitted",
    "unknown-omitted",
    "unknown-partial",
    "missing",
  ]) {
    expect(run(setBlockVisibility(codec, id, null)), id).toBe(false);
    expect(run(setBlockVisibility(codec, id, mobileOnly)), id).toBe(false);
  }
  expect(canvas.getTree()).toEqual(initial);
  expect(onChange).not.toHaveBeenCalled();
  expect(run(undo)).toBe(false);

  // 选区留在另一段，按稳定 ID 修改锁定区块；命令自行划分历史边界。
  select("other");
  view.dispatch(view.state.tr.insertText("续写", position("other") + 1));
  expect(run(setBlockVisibility(codec, "tracked", mobileOnly))).toBe(true);
  expect(onChange).toHaveBeenLastCalledWith(canvas.getTree());
  expect(find("tracked")).toEqual({ ...tracked, visibility: mobileOnly });
  expectHidden("tracked", false);
  switchViewport("tablet");
  expectHidden("tracked", false);
  switchViewport("mobile");
  expectHidden("tracked", true);
  expect(run(undo)).toBe(true);
  expect(find("tracked")).toEqual(tracked);
  expect(find("other").attrs?.text).toBe("续写后文");
  expect(currentViewport(view.state)).toBe("mobile");
  expectHidden("tracked", false);
  expect(run(redo)).toBe(true);
  expect(find("tracked")).toEqual({ ...tracked, visibility: mobileOnly });
  expect(currentViewport(view.state)).toBe("mobile");
  expectHidden("tracked", true);

  // false 与三设备全 false 保留各自 JSON 语义，清空省略字段，连续操作分别撤销。
  expect(run(setBlockVisibility(codec, "tracked", false))).toBe(true);
  expect(find("tracked")).toEqual({ ...tracked, visibility: false });
  expect(run(setBlockVisibility(codec, "tracked", allDevices))).toBe(true);
  expect(find("tracked")).toEqual({ ...tracked, visibility: allDevices });
  expect(run(setBlockVisibility(codec, "tracked", null))).toBe(true);
  expect(find("tracked")).toEqual(tracked);
  expect(find("tracked")).not.toHaveProperty("visibility");
  expect(view.state.doc.nodeAt(position("tracked"))!.attrs[VISIBILITY_ATTR]).toBeNull();
  expectHidden("tracked", false);
  expect(run(setBlockVisibility(codec, "tracked", null))).toBe(false);
  expect(run(undo)).toBe(true);
  expect(find("tracked")).toEqual({ ...tracked, visibility: allDevices });
  expect(run(undo)).toBe(true);
  expect(find("tracked")).toEqual({ ...tracked, visibility: false });
  expect(run(redo)).toBe(true);
  expect(find("tracked")).toEqual({ ...tracked, visibility: allDevices });
  expect(run(redo)).toBe(true);
  expect(find("tracked")).toEqual(tracked);
  expect(run(undo)).toBe(true);
  expect(find("tracked")).toEqual({ ...tracked, visibility: allDevices });
  expect(currentViewport(view.state)).toBe("mobile");
  expectHidden("tracked", true);

  select("tracked");
  expect(run(moveBlocks(1))).toBe(false);
  expect(run(removeBlocks)).toBe(false);
  expect(run(transformBlock(codec, "core/heading"))).toBe(false);
  expect(run(duplicateBlocks)).toBe(true);
  const copy = canvas.getTree().blocks[1]!;
  expect(copy.id).not.toBe("tracked");
  expect(copy).toEqual({ ...find("tracked"), id: copy.id });
  expectHidden(copy.id, true);
  expect(run(setBlockLock("tracked", { move: false, remove: false }))).toBe(true);
  select("tracked");
  expect(run(transformBlock(codec, "core/heading", { level: 3 }))).toBe(true);
  const heading = find("tracked");
  expect(heading).toEqual({
    ...tracked,
    type: "core/heading",
    visibility: allDevices,
    attrs: { ...tracked.attrs, level: 3, lock: { move: false, remove: false } },
  });
  expect(run(moveBlocks(1))).toBe(true);
  expect(canvas.getTree().blocks[1]).toEqual(heading);
  expect(find(copy.id)).toEqual(copy);

  // 文本多选跨过引用及其子块，只对两个根分别更新，未知设置保持各自的值。
  const batchBefore = canvas.getTree();
  const splitBefore = find("split");
  const peerBefore = find("batch-peer");
  const peerPos = position("batch-peer");
  view.dispatch(
    view.state.tr.setSelection(
      TextSelection.create(
        view.state.doc,
        position("split") + 2,
        peerPos + 1 + view.state.doc.nodeAt(peerPos)!.content.size,
      ),
    ),
  );
  const targets = visibilityTargets(codec, view.state);
  expect(targets.map((target) => target.id)).toEqual(["split", "batch-peer"]);
  const update = vi.fn((current: BlockVisibility | null): BlockVisibility => {
    const settings = current || {};
    return { ...settings, viewport: { ...settings.viewport, desktop: false } };
  });
  const batchUndoDepth = undoDepth(view.state);
  const batchChanges = onChange.mock.calls.length;
  expect(
    run(
      setBlocksVisibility(
        codec,
        targets.map((target) => target.id),
        update,
      ),
    ),
  ).toBe(true);
  expect(update).toHaveBeenCalledTimes(2);
  expect(update).toHaveBeenNthCalledWith(1, mobileOnly);
  expect(update).toHaveBeenNthCalledWith(2, peerVisibility);
  expect(undoDepth(view.state)).toBe(batchUndoDepth + 1);
  expect(onChange).toHaveBeenCalledTimes(batchChanges + 1);
  expect(find("split")).toEqual({
    ...splitBefore,
    visibility: { viewport: { mobile: false, futureDevice: false, desktop: false } },
  });
  expect(find("batch-peer")).toEqual({
    ...peerBefore,
    visibility: {
      viewport: { tablet: false, mobile: true, futureDevice: true, desktop: false },
      futurePolicy: { mode: "保留扩展规则" },
    },
  });
  expect(view.state.doc.nodeAt(position("split-child"))!.attrs[VISIBILITY_ATTR]).toBeNull();
  const batchAfter = canvas.getTree();
  switchViewport("desktop");
  expectHidden("split", true);
  expectHidden("batch-peer", true);
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(batchBefore);
  expect(undoDepth(view.state)).toBe(batchUndoDepth);
  expect(currentViewport(view.state)).toBe("desktop");
  expectHidden("split", false);
  expectHidden("batch-peer", false);
  expect(run(redo)).toBe(true);
  expect(canvas.getTree()).toEqual(batchAfter);
  expectHidden("split", true);
  expectHidden("batch-peer", true);
  expect(run(undo)).toBe(true);
  expect(canvas.getTree()).toEqual(batchBefore);
  switchViewport("mobile");

  // 一块展开成多段时，只有第一个输出承接可见性和原身份。
  select("split");
  const splitIndex = canvas.getTree().blocks.findIndex((block) => block.id === "split");
  expect(run(transformBlock(codec, "core/paragraph"))).toBe(true);
  expect(find("split")).toEqual({
    id: "split",
    type: "core/paragraph",
    name: "两段引用",
    visibility: mobileOnly,
    attrs: { text: "引用第一段", future: { value: 11 } },
  });
  const second = canvas.getTree().blocks[splitIndex + 1]!;
  expect(second).toEqual({ id: second.id, type: "core/paragraph", attrs: { text: "引用第二段" } });
  expect(second.id).not.toBe("split");
  expectHidden("split", true);
  expectHidden(second.id, false);

  // 不借助名称或锁阻止合并，单独验证 false 由 Markdown 外层承接。
  const beforeMarkdown = canvas.getTree().blocks.length;
  const quote = find("quote");
  const at = position("markdown") + 2;
  view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, at)));
  expect(
    view.someProp("handleTextInput", (handler) =>
      handler(view, at, at, " ", () => view.state.tr.insertText(" ")),
    ),
  ).toBe(true);
  expect(canvas.getTree().blocks).toHaveLength(beforeMarkdown);
  expect(find("quote")).toEqual(quote);
  expect(find("markdown")).toMatchObject({ id: "markdown", type: "core/quote", visibility: false });
  expect(find("markdown").attrs?.text).toBeUndefined();
  expect(
    view.state.doc.nodeAt(position("markdown"))!.firstChild!.attrs[VISIBILITY_ATTR],
  ).toBeNull();
  expectHidden("markdown", true);

  // 使用真实 JSON 保存并重建画布，设备属于临时状态，正文及所有区块数据完整往返。
  const saved = canvas.getTree();
  canvas.destroy();
  canvas = createCanvas(element, { ...options, tree: JSON.parse(JSON.stringify(saved)) });
  ({ view, codec } = canvas);
  expect(canvas.getTree()).toEqual(saved);
  expect(currentViewport(view.state)).toBe("desktop");
  expect(run(undo)).toBe(false);
  expect(find("omitted").visibility).toBe(false);
  expect(find("devices").visibility).toEqual(allDevices);
  expect(find("other")).not.toHaveProperty("visibility");
  expect(find("tracked")).toEqual(heading);
  expect(find(copy.id)).toEqual(copy);
  for (const id of ["disabled-partial", "disabled-omitted", "unknown-omitted", "unknown-partial"])
    expect(find(id)).toEqual(initial.blocks.find((block) => block.id === id));
  expectHidden("split", false);
  switchViewport("mobile");
  expectHidden("split", true);
  expectHidden("tracked", true);
  expectHidden("disabled-partial", false);
  expectHidden("disabled-omitted", true);
  expectHidden("unknown-omitted", false);
  expectHidden("unknown-partial", false);
});
