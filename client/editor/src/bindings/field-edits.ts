/** 字段与正文共用撤销栈。步骤携带表单值，不把它写进文档或区块原文。 */
import type { Node, Schema } from "prosemirror-model";
import { Step, StepResult } from "prosemirror-transform";
import type { Transaction } from "prosemirror-state";
import type { SiteIdentityStore } from "../site-identity";

export function readableTextField(form: HTMLFormElement | null | undefined, key: string) {
  const input = form?.elements.namedItem("field." + key);
  if (
    (input instanceof HTMLInputElement || input instanceof HTMLTextAreaElement) &&
    input.dataset.npBindingText === "true"
  )
    return input;
  return null;
}

export function textField(form: HTMLFormElement | null | undefined, key: string) {
  const input = readableTextField(form, key);
  return input && !input.matches(":disabled") && !input.readOnly ? input : null;
}

export class FieldEdit extends Step {
  constructor(
    readonly key: string,
    readonly before: string,
    readonly after: string,
    readonly target: "field" | "site" = "field",
  ) {
    super();
  }

  apply(doc: Node) {
    return StepResult.ok(doc);
  }

  invert() {
    return new FieldEdit(this.key, this.after, this.before, this.target);
  }

  map() {
    return this;
  }

  toJSON() {
    return { stepType: "npFieldEdit", key: this.key, before: this.before, after: this.after,
      ...(this.target === "site" ? { target: "site" } : {}) };
  }

  static override fromJSON(_schema: Schema, data: Record<string, unknown>) {
    if (
      typeof data.key !== "string" ||
      typeof data.before !== "string" ||
      typeof data.after !== "string" ||
      (data.target !== undefined && data.target !== "field" && data.target !== "site")
    )
      throw new RangeError("Invalid npFieldEdit");
    return new FieldEdit(data.key, data.before, data.after, data.target === "site" ? "site" : "field");
  }

  write(form: HTMLFormElement) {
    if (this.target !== "field") return;
    const input = textField(form, this.key);
    // 其它表单操作或插件已经改过同一字段时，不用陈旧的撤销值覆盖它。
    if (!input || input.value !== this.before) return;
    input.value = this.after;
    input.dispatchEvent(new Event("input", { bubbles: true }));
  }

  writeSite(store: SiteIdentityStore | undefined) {
    if (this.target !== "site" || !store?.get().editable) return;
    if (this.key === "logoId" || this.key === "iconId") {
      if (String(store.get()[this.key]) !== this.before || !/^\d+$/.test(this.after)) return;
      store.edit(this.key, Number(this.after));
    } else if ((this.key === "name" || this.key === "description") && store.get()[this.key] === this.before) {
      store.edit(this.key, this.after);
    }
  }
}

/** 同一事务整批校验、整批写入后才通知表单，历史冲突也不能只回滚半组。 */
export function writeFieldEdits(form: HTMLFormElement, steps: readonly FieldEdit[]): boolean {
  const fields = steps.filter((step) => step.target === "field");
  if (new Set(fields.map((step) => step.key)).size < 2) {
    for (const step of fields) step.write(form);
    return true;
  }
  const changes = new Map<
    string,
    { input: HTMLInputElement | HTMLTextAreaElement; value: string }
  >();
  for (const step of fields) {
    const input = textField(form, step.key);
    const previous = changes.get(step.key);
    // 同一个历史组可能连续修改同一键，先在暂存值上验证完整步骤链。
    if (!input || (previous ? previous.value : input.value) !== step.before) return false;
    changes.set(step.key, { input, value: step.after });
  }
  for (const { input, value } of changes.values()) input.value = value;
  for (const { input } of changes.values())
    input.dispatchEvent(new Event("input", { bubbles: true }));
  return true;
}

/** 字段和站点资料共用撤销历史，修改这些值不改变文章正文。 */
export function isFieldEditOnly(transaction: Transaction): boolean {
  return transaction.steps.length > 0 && transaction.steps.every((step) => step instanceof FieldEdit);
}

Step.jsonID("npFieldEdit", FieldEdit);
