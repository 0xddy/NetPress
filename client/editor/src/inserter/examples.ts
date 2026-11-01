/**
 * 悬停预览里的样例（WordPress 区块注册的 example）：核心区块各给一棵小树，变体把预设属性合到根区块上。
 * 插件区块与没有样例的（图片、视频这类要真媒体的）给 null，预览卡显示「无可用预览」。文字是自己写的，不照搬 WP。
 */
import { __, type Block, type BlockTree } from "@netpress/editor-sdk";
import type { BlockDefinition, BlockVariationModel } from "../schema/definitions";

let seq = 0;
const id = () => `ex${++seq}`;

const paragraph = (text: string): Block => ({ id: id(), type: "core/paragraph", attrs: { text } });

/** 各核心区块的样例（根区块，不含变体属性）。 */
const EXAMPLES: Readonly<Record<string, () => Block>> = {
  "core/paragraph": () =>
    paragraph(
      __(
        "在这里写下第一段文字。段落是文章最基本的组成部分：一个想法、一段叙述，或者一句简短的问候，都从这里开始。",
      ),
    ),
  "core/heading": () => ({
    id: id(),
    type: "core/heading",
    attrs: { text: __("章节标题"), level: 2 },
  }),
  "core/list": () => ({
    id: id(),
    type: "core/list",
    children: [__("列出要点"), __("一项一行"), __("顺序可以调整")].map((text) => ({
      id: id(),
      type: "core/list-item",
      attrs: { text },
    })),
  }),
  "core/quote": () => ({
    id: id(),
    type: "core/quote",
    attrs: { text: __("好的文字读起来，就像有人在身边和你说话。"), citation: __("一位写作者") },
  }),
  "core/code": () => ({
    id: id(),
    type: "core/code",
    attrs: { text: 'const greeting = "Hello";\nconsole.log(greeting);' },
  }),
  "core/separator": () => ({ id: id(), type: "core/separator" }),
  "core/buttons": () => ({
    id: id(),
    type: "core/buttons",
    children: [{ id: id(), type: "core/button", attrs: { text: __("立即行动") } }],
  }),
  "core/columns": () => ({
    id: id(),
    type: "core/columns",
    children: [
      {
        id: id(),
        type: "core/column",
        children: [paragraph(__("左边一栏的文字，可以放任何区块。"))],
      },
      {
        id: id(),
        type: "core/column",
        children: [paragraph(__("右边一栏的文字，与左边并排显示。"))],
      },
    ],
  }),
  "core/group": () => ({
    id: id(),
    type: "core/group",
    children: [paragraph(__("分组把几个区块放在一起，统一设置背景、边距与版式。"))],
  }),
};

/** 这个区块（或变体）的样例树；没有样例给 null。 */
export function blockExample(
  definition: Pick<BlockDefinition, "name">,
  variation?: Pick<BlockVariationModel, "attributes"> | undefined,
): BlockTree | null {
  const make = EXAMPLES[definition.name];
  if (!make) return null;
  const root = make();
  const preset = variation?.attributes;
  const block: Block =
    preset && Object.keys(preset).length > 0
      ? { ...root, attrs: { ...(root.attrs ?? {}), ...preset } }
      : root;
  return { v: 1, blocks: [block] };
}
