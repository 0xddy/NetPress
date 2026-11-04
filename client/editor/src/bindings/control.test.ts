import { EditorState } from "prosemirror-state";
import { expect, it } from "vitest";
import { buildSchema } from "../schema/schema";
import { CORE_BLOCKS } from "../schema/definitions";
import { stageBindingValue } from "./control";
import { FieldEdit, writeFieldEdits } from "./field-edits";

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
