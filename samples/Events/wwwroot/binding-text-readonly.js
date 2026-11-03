import { defineBindingEditor } from "@netpress/editor-sdk";

// Same staged value, deliberately no setter.
export default defineBindingEditor({
  getValues(ctx) {
    return ctx.contentType === "event" && ctx.binding.args?.key === "binding_text" ? ctx.getField("binding_text") : undefined;
  },
  canUserEditValue() { return false; },
});
