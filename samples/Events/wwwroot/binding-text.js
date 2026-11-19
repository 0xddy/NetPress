import { defineBindingEditor } from "@netpress/editor-sdk";

// Only these declared string fields are writable. The normal post save persists them.
function key(ctx) {
  const name = ctx.binding.args?.key;
  return ctx.contentType === "event" &&
    ["binding_text", "binding_url", "binding_alt"].includes(name)
    ? name
    : undefined;
}
export default defineBindingEditor({
  getValues(ctx) {
    const field = key(ctx);
    return field ? ctx.getField(field) : undefined;
  },
  canUserEditValue(ctx) {
    return key(ctx) !== undefined;
  },
  setValues(ctx, value) {
    const field = key(ctx);
    return field ? { [field]: value } : {};
  },
  resetValues(ctx) {
    const field = key(ctx);
    return field ? { [field]: undefined } : {};
  },
});
