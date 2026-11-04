import { EditorState, type Transaction } from "prosemirror-state";
import { expect, it } from "vitest";
import { buildSchema } from "../schema/schema";
import { CORE_BLOCKS } from "../schema/definitions";
import { stageBindingValue } from "./control";
import { FieldEdit, bindingFieldValue, bindingFormData, reconcileOmittedFields, writeFieldEdits } from "./field-edits";
import { history, closeHistory, undo, redo } from "prosemirror-history";
import type { BoundTextSource } from "./field-text";

it("来源重置单步撤销未保存值，空串与省略分开，冲突整组拒绝且普通setter不能返回undefined", () => {
  const form = document.createElement("form");
  form.innerHTML =
    '<input name="field.url" data-np-binding-text="true" value="/saved"><input name="field.other" data-np-binding-text="true" value="Other">';
  const field = (key: string) => form.elements.namedItem("field." + key) as HTMLInputElement;
  const source: BoundTextSource = {
    read: () => bindingFieldValue(form, "url"),
    editable: () => true,
    edits: (value) => ({ url: value }),
    resetEdits: () => ({ url: undefined }),
  };
  let state = EditorState.create({ schema: buildSchema(CORE_BLOCKS), plugins: [history()] });
  const dispatch = (tr: Transaction) => {
    state = state.apply(tr);
    return writeFieldEdits(
      form,
      tr.steps.filter((step): step is FieldEdit => step instanceof FieldEdit),
    );
  };
  const stage = (value: string | undefined) => {
    const tr = closeHistory(state.tr);
    expect(stageBindingValue(tr, form, source, value)).toBe(true);
    expect(dispatch(tr)).toBe(true);
  };
  stage("/unsaved");
  stage(undefined);
  expect(source.read()).toBeUndefined();
  expect(bindingFormData(form).has("field.url")).toBe(false);
  expect(bindingFormData(form).get("field.other")).toBe("Other");
  expect(undo(state, dispatch)).toBe(true);
  expect(source.read()).toBe("/unsaved");
  expect(redo(state, dispatch)).toBe(true);
  expect(source.read()).toBeUndefined();
  reconcileOmittedFields(form)!({ url: "/saved" });
  expect(source.read()).toBe("/saved");
  expect(undo(state, dispatch)).toBe(true);
  expect(source.read()).toBe("/unsaved");
  expect(redo(state, dispatch)).toBe(true);
  expect(source.read()).toBeUndefined();
  stage("");
  expect(bindingFormData(form).get("field.url")).toBe("");
  const invalid = {
    ...source,
    edits: () => ({ url: undefined }),
    resetEdits: undefined,
  } as unknown as BoundTextSource;
  const rejected = state.tr;
  expect(stageBindingValue(rejected, form, invalid, "ordinary")).toBe(false);
  expect(rejected.steps).toHaveLength(0);
  const batch: BoundTextSource = {
    ...source,
    resetEdits: () => ({ url: undefined, other: undefined }),
  };
  const tr = closeHistory(state.tr);
  expect(stageBindingValue(tr, form, batch, undefined)).toBe(true);
  expect(dispatch(tr)).toBe(true);
  field("other").value = "Manual";
  expect(
    writeFieldEdits(
      form,
      tr.steps
        .slice()
        .reverse()
        .map((step) => (step as FieldEdit).invert()),
    ),
  ).toBe(false);
  expect(source.read()).toBeUndefined();
  expect(field("other").value).toBe("Manual");
  expect(bindingFormData(form).has("field.url")).toBe(false);

});

it("一次操作的两个属性可写同一来源，监听器只看到最后的值，撤销还原原值", () => {
  const form = document.createElement("form");
  form.innerHTML = '<input name="field.shared" data-np-binding-text="true" value="初始">';
  const input = form.elements.namedItem("field.shared") as HTMLInputElement;
  const seen: string[] = [];
  form.addEventListener("input", () => seen.push(input.value));
  const source = {
    read: () => input.value,
    editable: () => true,
    edits: (value: string) => ({ shared: value }),
  };
  const tr = EditorState.create({ schema: buildSchema(CORE_BLOCKS) }).tr;
  expect(stageBindingValue(tr, form, source, "第一项")).toBe(true);
  expect(stageBindingValue(tr, form, source, "第二项")).toBe(true);
  expect(input.value).toBe("初始");
  const steps = tr.steps.filter((step): step is FieldEdit => step instanceof FieldEdit);
  expect(writeFieldEdits(form, steps)).toBe(true);
  expect(seen).toEqual(["第二项"]);
  expect(
    writeFieldEdits(
      form,
      steps.reverse().map((step) => step.invert()),
    ),
  ).toBe(true);
  expect(seen).toEqual(["第二项", "初始"]);
});
