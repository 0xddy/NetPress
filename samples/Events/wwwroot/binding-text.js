import { defineBindingEditor } from "@netpress/editor-sdk";

// Only this declared plain text field is writable. The normal post save persists it.
function key(ctx) {
  return ctx.contentType === "event" && ctx.binding.args?.key === "binding_text" ? "binding_text" : undefined;
}
export default defineBindingEditor({
  getValues(ctx) { const field = key(ctx); return field ? ctx.getField(field) : undefined; },
  canUserEditValue(ctx) { return key(ctx) !== undefined; },
  setValues(ctx, value) { const field = key(ctx); return field ? { [field]: value } : {}; },
});
