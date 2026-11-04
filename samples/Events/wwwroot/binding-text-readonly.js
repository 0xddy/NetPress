import { defineBindingEditor } from "@netpress/editor-sdk";

// Same staged value, deliberately no setter.
export default defineBindingEditor({
  getValues(ctx) {
    const key = ctx.binding.args?.key;
    return ctx.contentType === "event" &&
      ["binding_text", "binding_url", "binding_alt"].includes(key)
      ? ctx.getField(key)
      : undefined;
  },
  canUserEditValue() {
    return false;
  },
});
