import type { Node } from "prosemirror-model";
import { NodeSelection, Selection, type SelectionBookmark } from "prosemirror-state";
import type { Mappable } from "prosemirror-transform";

/** 记录同一父级中的整块边界及选择方向。历史恢复和粘贴都以这些边界为准。 */
class BlockBookmark implements SelectionBookmark {
  constructor(
    readonly anchor: number,
    readonly head: number,
  ) {}

  map(mapping: Mappable): BlockBookmark {
    const direction = this.anchor <= this.head ? 1 : -1;
    const anchor = mapping.map(this.anchor, direction);
    const head = mapping.map(this.head, -direction);
    // 整段被替换后两个边界可能交叉；不要反向选中新插入的内容。
    return new BlockBookmark((head - anchor) * direction < 0 ? head : anchor, head);
  }

  resolve(doc: Node): Selection {
    const $anchor = doc.resolve(this.anchor);
    const $head = doc.resolve(this.head);
    if (this.anchor !== this.head && $anchor.sameParent($head) && !$anchor.parent.inlineContent) {
      const $first = this.anchor < this.head ? $anchor : $head;
      const node = $first.nodeAfter;
      if (
        node &&
        node.nodeSize === Math.abs(this.anchor - this.head) &&
        NodeSelection.isSelectable(node)
      )
        return NodeSelection.create(doc, $first.pos);
      return new SiblingSelection($anchor, $head);
    }
    return Selection.near($head);
  }
}

export class SiblingSelection extends Selection {
  override visible = false;

  override eq(other: Selection): boolean {
    return (
      other instanceof SiblingSelection && this.anchor === other.anchor && this.head === other.head
    );
  }

  override map(doc: Node, mapping: Mappable): Selection {
    return this.getBookmark().map(mapping).resolve(doc);
  }

  override content() {
    return this.$from.doc.slice(this.from, this.to);
  }

  override getBookmark(): BlockBookmark {
    return new BlockBookmark(this.anchor, this.head);
  }

  override toJSON() {
    return { type: "netpress-siblings", anchor: this.anchor, head: this.head };
  }

  static override fromJSON(doc: Node, value: { anchor: number; head: number }): Selection {
    return new BlockBookmark(value.anchor, value.head).resolve(doc);
  }

  /** 以两个区块的位置建立有方向的范围。同一行回到节点单选。 */
  static betweenBlocks(doc: Node, start: number, end: number): Selection {
    if (start === end) return NodeSelection.create(doc, start);
    const from = Math.min(start, end);
    const last = Math.max(start, end);
    const to = last + doc.nodeAt(last)!.nodeSize;
    return new BlockBookmark(start < end ? from : to, start < end ? to : from).resolve(doc);
  }
}

Selection.jsonID("netpress-siblings", SiblingSelection);
