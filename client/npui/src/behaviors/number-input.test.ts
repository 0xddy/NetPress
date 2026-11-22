import { afterEach, expect, it } from "vitest";
import { init } from "./number-input";

afterEach(() => document.body.replaceChildren());

it("数字表单接受任意小数，加减遵守边界和只读状态，并通知表单", () => {
  init();
  init();
  document.body.innerHTML = `
    <form><input type="number" id="n" name="n" step="any" min="0" max="2.25">
      <button type="button" data-np-step="-1" aria-controls="n">−</button>
      <button type="button" data-np-step="1" aria-controls="n">+</button></form>`;
  const form = document.querySelector("form")!;
  const field = form.querySelector("input")!;
  const [minus, plus] = form.querySelectorAll("button");
  field.value = "1.5";
  expect(form.checkValidity()).toBe(true);
  expect(new FormData(form).get("n")).toBe("1.5");
  const events: string[] = [];
  form.addEventListener("input", event => events.push(event.type));
  form.addEventListener("change", event => events.push(event.type));
  minus!.click();
  expect(field.value).toBe("0.5");
  plus!.click();
  plus!.click();
  expect(field.value).toBe("2.25");
  plus!.click();
  field.readOnly = true;
  minus!.click();
  field.readOnly = false;
  field.disabled = true;
  minus!.click();
  expect(events).toEqual(["input", "change", "input", "change", "input", "change"]);
  expect(field.value).toBe("2.25");

  field.disabled = false;
  field.step = "0.25";
  minus!.dataset.npStep = "-0.25";
  field.value = "0.25";
  minus!.click();
  expect(field.value).toBe("0");
  minus!.click();
  expect(field.value).toBe("0");
  expect(events.slice(6)).toEqual(["input", "change"]);
});
