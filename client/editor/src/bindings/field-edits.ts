/** 字段与正文共用撤销栈。步骤携带表单值，不把它写进文档或区块原文。 */
import type { Node, Schema } from "prosemirror-model";
import { Step, StepResult } from "prosemirror-transform";

export function textField(form: HTMLFormElement | null | undefined, key: string) {
  const input = form?.elements.namedItem("field." + key);
  if (
    (input instanceof HTMLInputElement || input instanceof HTMLTextAreaElement) &&
    input.dataset.npBindingText === "true" &&
    !input.matches(":disabled") &&
    !input.readOnly
  )
    return input;
  return null;
}

export class FieldEdit extends Step {
  constructor(
    readonly key: string,
    readonly before: string,
    readonly after: string,
  ) {
    super();
  }

  apply(doc: Node) {
    return StepResult.ok(doc);
  }

  invert() {
    return new FieldEdit(this.key, this.after, this.before);
  }

  map() {
    return this;
  }

  toJSON() {
    return { stepType: "npFieldEdit", key: this.key, before: this.before, after: this.after };
  }

  static override fromJSON(_schema: Schema, data: Record<string, unknown>) {
    if (
      typeof data.key !== "string" ||
      typeof data.before !== "string" ||
      typeof data.after !== "string"
    )
      throw new RangeError("Invalid npFieldEdit");
    return new FieldEdit(data.key, data.before, data.after);
  }

  write(form: HTMLFormElement) {
    const input = textField(form, this.key);
    // 其它表单操作或插件已经改过同一字段时，不用陈旧的撤销值覆盖它。
    if (!input || input.value !== this.before) return;
    input.value = this.after;
    input.dispatchEvent(new Event("input", { bubbles: true }));
  }
}

Step.jsonID("npFieldEdit", FieldEdit);
