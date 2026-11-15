/** 字段与正文共用撤销栈。步骤携带表单值，不把它写进文档或区块原文。 */
import type { Node, Schema } from "prosemirror-model";
import { Step, StepResult } from "prosemirror-transform";
import type { Transaction } from "prosemirror-state";
import type { SiteIdentityStore } from "../site-identity";
import type { PostDiscussionEditor } from "../post-discussion";
import type { PostTextEditor } from "../post-text";
import type { RelatedDiscussions } from "../related-discussions";
import type { QueryFieldDrafts } from "./query-field-drafts";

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

type TextInput = HTMLInputElement | HTMLTextAreaElement;
type FieldValue = string | null;
type FieldState = { value: FieldValue; empty: boolean };
const emptySuffix = ".binding-empty";

class BindingInputEvent extends Event {}
export class BindingSavedEvent extends BindingInputEvent {}
/** 重置媒体时先记来源字段历史，再记正文历史；画布只发布一次最终状态。 */
export const BEFORE_BODY_HISTORY = "np-before-body-field-history";
const resets = new WeakMap<TextInput, { restored?: FieldState }>();

/** null 仅表示本轮未提交，与用户显式清空的空字符串区分。 */
function currentValue(input: TextInput): FieldValue {
  return input.hasAttribute("data-np-binding-omitted") && !input.value ? null : input.value;
}

function explicitEmpty(input: TextInput): boolean {
  return currentValue(input) === "" && input.hasAttribute("data-np-binding-empty");
}

export function bindingFieldValue(form: HTMLFormElement, key: string): string | undefined {
  const input = readableTextField(form, key);
  return input ? currentValue(input) ?? undefined : undefined;
}

export function bindingFieldOmitted(form: HTMLFormElement, key: string): boolean {
  const input = readableTextField(form, key);
  return !!input && resets.has(input) && currentValue(input) === null;
}

/** 来源明确保存的空串；未填写的普通表单不据此覆盖区块回退。 */
export function bindingFieldEmpty(form: HTMLFormElement, key: string): boolean {
  const input = readableTextField(form, key);
  return !!input && explicitEmpty(input);
}

function clearOmission(event: Event) {
  if (event instanceof BindingInputEvent) return;
  const field = event.currentTarget as TextInput;
  resets.delete(field);
  field.removeAttribute("data-np-binding-omitted");
  field.removeAttribute("data-np-binding-empty");
  field.removeEventListener("input", clearOmission, true);
  field.removeEventListener("change", clearOmission, true);
}

function assignValue(input: TextInput, value: FieldValue, empty: boolean) {
  input.value = value ?? "";
  input.toggleAttribute("data-np-binding-omitted", value === null);
  input.toggleAttribute("data-np-binding-empty", empty && value === "");
  resets.delete(input);
  if (value === null) {
    resets.set(input, {});
  }
  if (value === null || empty) {
    input.addEventListener("input", clearOmission, true);
    input.addEventListener("change", clearOmission, true);
  } else {
    input.removeEventListener("input", clearOmission, true);
    input.removeEventListener("change", clearOmission, true);
  }
}

/** 保存和脏状态用相同的字段集合。暂存预览仍可单独读取输入框中的空值。 */
export function bindingFormData(form: HTMLFormElement, preview = false) {
  const data = new FormData(form);
  for (const input of form.querySelectorAll<TextInput>('[data-np-binding-text="true"]')) {
    if (input.hasAttribute("data-np-binding-empty")) {
      input.addEventListener("input", clearOmission, true);
      input.addEventListener("change", clearOmission, true);
    }
    if (!data.has(input.name)) continue;
    const omitted = currentValue(input) === null;
    if (omitted && !preview) data.delete(input.name);
    if (explicitEmpty(input) || (omitted && preview)) data.set(input.name + emptySuffix, "1");
  }
  return data;
}

/** 只对账这次提交省略、且在请求期间未再编辑的控件。返回服务器对应的整份表单基线。 */
export function reconcileOmittedFields(form: HTMLFormElement) {
  const pending = [...form.querySelectorAll<TextInput>("[data-np-binding-omitted]")]
    .filter((input) => currentValue(input) === null)
    .map((input) => ({ input, marker: resets.get(input) }));
  if (!pending.length) return;
  const data = bindingFormData(form, true);
  const names = [...form.querySelectorAll<TextInput>('[data-np-binding-text="true"]')].map((input) => input.name);
  return (fields: Readonly<Record<string, unknown>>) => {
    const refreshed: TextInput[] = [];
    for (const { input, marker } of pending) {
      const field = fields[input.name.slice("field.".length)];
      const value = typeof field === "string" ? field : "";
      data.set(input.name, value);
      data.delete(input.name + emptySuffix);
      if (field === "") data.set(input.name + emptySuffix, "1");
      if (!marker || resets.get(input) !== marker || currentValue(input) !== null) continue;
      marker.restored = { value, empty: field === "" };
      input.value = value;
      input.removeAttribute("data-np-binding-omitted");
      input.toggleAttribute("data-np-binding-empty", field === "");
      refreshed.push(input);
    }
    for (const input of refreshed) input.dispatchEvent(new BindingSavedEvent("input", { bubbles: true }));
    // 空值标记与读取表单时一致，按控件顺序放在普通字段之后。
    const markers = names.filter((name) => data.has(name + emptySuffix));
    for (const name of names) data.delete(name + emptySuffix);
    for (const name of markers) data.set(name + emptySuffix, "1");
    return [...data.entries()];
  };
}

/** 校验整个来源返回值后才准备步骤，避免部分更新表单。 */
export function fieldChanges(
  form: HTMLFormElement,
  edits: Readonly<Record<string, string | undefined>> | undefined,
  staged?: ReadonlyMap<string, FieldEdit>,
  allowOmission = false,
  richTextKey?: string,
) {
  if (!edits || typeof edits !== "object" || Array.isArray(edits)) return;
  const changes: FieldEdit[] = [];
  try {
    for (const [key, value] of Object.entries(edits)) {
      const input = textField(form, key);
      if (!input || (typeof value !== "string" && !(allowOmission && value === undefined))) return;
      if (input.dataset.npBindingRichtext === "true" && key !== richTextKey) return;
      const next = value === undefined ? null : input instanceof HTMLInputElement ? value.replace(/[\r\n]/g, "") : value;
      const stagedValue = staged?.get(key);
      const before = stagedValue ? stagedValue.after : currentValue(input);
      const beforeEmpty = stagedValue ? stagedValue.afterEmpty : explicitEmpty(input);
      if (next !== before || beforeEmpty !== (next === ""))
        changes.push(new FieldEdit(key, before, next, "field", beforeEmpty));
    }
  } catch {
    return;
  }
  return changes;
}

export class FieldEdit extends Step {
  constructor(
    readonly key: string,
    readonly before: FieldValue,
    readonly after: FieldValue,
    readonly target: "field" | "site" | "discussion" | "relatedDiscussion" | "post" | "queryField" = "field",
    readonly beforeEmpty = target === "field" && before === "",
    readonly afterEmpty = target === "field" && after === "",
  ) {
    super();
  }

  apply(doc: Node) {
    return StepResult.ok(doc);
  }

  invert() {
    return new FieldEdit(this.key, this.after, this.before, this.target, this.afterEmpty, this.beforeEmpty);
  }

  map() {
    return this;
  }

  toJSON() {
    return { stepType: "npFieldEdit", key: this.key, before: this.before, after: this.after,
      ...(this.target !== "field" ? { target: this.target } : { beforeEmpty: this.beforeEmpty, afterEmpty: this.afterEmpty }) };
  }

  static override fromJSON(_schema: Schema, data: Record<string, unknown>) {
    if (
      typeof data.key !== "string" ||
      (typeof data.before !== "string" && !(data.target !== "site" && data.before === null)) ||
      (typeof data.after !== "string" && !(data.target !== "site" && data.after === null)) ||
      (data.target !== undefined && data.target !== "field" && data.target !== "site" && data.target !== "discussion" && data.target !== "relatedDiscussion" && data.target !== "post" && data.target !== "queryField")
      || (data.target === "post" && (!/^.+:(title|excerpt)$/u.test(data.key) || typeof data.before !== "string" || typeof data.after !== "string"))
      || ((data.target === "discussion" || data.target === "relatedDiscussion") &&
        ((data.target === "discussion" && data.key !== "commentsOpen") || !["open", "closed"].includes(String(data.before)) || !["open", "closed"].includes(String(data.after))))
      || (data.beforeEmpty !== undefined && (typeof data.beforeEmpty !== "boolean" || (data.beforeEmpty && data.before !== "")))
      || (data.afterEmpty !== undefined && (typeof data.afterEmpty !== "boolean" || (data.afterEmpty && data.after !== "")))
    )
      throw new RangeError("Invalid npFieldEdit");
    return new FieldEdit(data.key, data.before, data.after, data.target === "site" || data.target === "discussion" || data.target === "relatedDiscussion" || data.target === "post" || data.target === "queryField" ? data.target : "field",
      data.beforeEmpty as boolean | undefined, data.afterEmpty as boolean | undefined);
  }

  writeSite(store: SiteIdentityStore | undefined) {
    if (this.target !== "site" || this.after === null || !store?.get().editable) return;
    if (this.key === "logoId" || this.key === "iconId") {
      if (String(store.get()[this.key]) !== this.before || !/^\d+$/.test(this.after)) return;
      store.edit(this.key, Number(this.after));
    } else if ((this.key === "name" || this.key === "description") && store.get()[this.key] === this.before) {
      store.edit(this.key, this.after);
    }
  }

  writeDiscussion(store: PostDiscussionEditor | undefined) {
    if (this.target !== "discussion" || this.key !== "commentsOpen" || !store?.get().supportsComments) return;
    if (!["open", "closed"].includes(String(this.before)) || !["open", "closed"].includes(String(this.after))) return;
    if (store.get().commentsOpen === (this.before === "open")) store.setOpen(this.after === "open");
  }

  writePost(store: PostTextEditor | undefined) {
    if (this.target !== "post" || !store || this.before === null || this.after === null) return;
    const split = this.key.lastIndexOf(":");
    const field = this.key.slice(split + 1);
    if (field === "title" || field === "excerpt")
      store.write(field, this.after, this.before, this.key.slice(0, split));
  }

  writeRelatedDiscussion(store: RelatedDiscussions | undefined) {
    if (this.target !== "relatedDiscussion" || !["open", "closed"].includes(String(this.before)) || !["open", "closed"].includes(String(this.after))) return;
    store?.write(this.key, this.before === "open", this.after === "open");
  }

  writeQueryField(store: QueryFieldDrafts | undefined) {
    if (this.target === "queryField") store?.write(this.key, this.before, this.after);
  }
}

/** 同一事务整批校验、整批写入后才通知表单，历史冲突也不能只回滚半组。 */
export function writeFieldEdits(form: HTMLFormElement, steps: readonly FieldEdit[]): boolean {
  const fields = steps.filter((step) => step.target === "field");
  if (!fields.length) return true;
  const changes = new Map<
    string,
    { input: TextInput; value: FieldValue; empty: boolean }
  >();
  for (const step of fields) {
    const input = textField(form, step.key);
    const previous = changes.get(step.key);
    // 同一个历史组可能连续修改同一键，先在暂存值上验证完整步骤链。
    if (!input) return false;
    const before = previous ? previous.value : currentValue(input);
    const beforeEmpty = previous ? previous.empty : explicitEmpty(input);
    // 保存会把省略的字段恢复成服务端值，仍可撤销该次重置；手动编辑会清除此标记。
    const restored = resets.get(input)?.restored;
    const restoredReset = !previous && step.before === null && restored?.value === before && restored.empty === beforeEmpty;
    if ((before !== step.before || beforeEmpty !== step.beforeEmpty) && !restoredReset) return false;
    changes.set(step.key, { input, value: step.after, empty: step.afterEmpty });
  }
  for (const { input, value, empty } of changes.values()) assignValue(input, value, empty);
  for (const { input } of changes.values())
    input.dispatchEvent(new BindingInputEvent("input", { bubbles: true }));
  return true;
}

/** 字段和站点资料共用撤销历史，修改这些值不改变文章正文。 */
export function isFieldEditOnly(transaction: Transaction): boolean {
  return transaction.steps.length > 0 && transaction.steps.every((step) => step instanceof FieldEdit);
}

Step.jsonID("npFieldEdit", FieldEdit);
