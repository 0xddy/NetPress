import { __ } from "@netpress/editor-sdk";

/** 文章属性与查询筛选共用的形式标签。 */
export function postFormats() {
  return [
    { value: "gallery", label: __("PostFormat.Gallery") },
    { value: "image", label: __("PostFormat.Image") },
    { value: "quote", label: __("PostFormat.Quote") },
    { value: "aside", label: __("PostFormat.Aside") },
    { value: "standard", label: __("PostFormat.Standard") },
    { value: "status", label: __("PostFormat.Status") },
    { value: "chat", label: __("PostFormat.Chat") },
    { value: "video", label: __("PostFormat.Video") },
    { value: "link", label: __("PostFormat.Link") },
    { value: "audio", label: __("PostFormat.Audio") },
  ];
}
