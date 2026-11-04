import { __ } from "@netpress/editor-sdk";
import { ToolbarButton } from "./ToolbarParts";

/** 图片和视频使用同一个说明文字按钮。 */
export function CaptionButton({
  visible,
  disabled,
  onClick,
}: {
  readonly visible: boolean;
  readonly disabled: boolean;
  readonly onClick: () => void;
}) {
  return (
    <ToolbarButton
      class="has-icon"
      showTooltip
      label={visible ? __("VideoControls.RemoveCaption") : __("VideoControls.AddCaption")}
      pressed={visible}
      disabled={disabled}
      onClick={onClick}
    >
      <svg
        class="npe-wp-icon"
        width="24"
        height="24"
        viewBox="0 0 24 24"
        fill="currentColor"
        aria-hidden="true"
        focusable="false"
      >
        <path d="M5 4h14a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2Zm0 1.5a.5.5 0 0 0-.5.5v12a.5.5 0 0 0 .5.5h14a.5.5 0 0 0 .5-.5V6a.5.5 0 0 0-.5-.5H5ZM6 14h3v2H6Zm4.5 0h3v2h-3Zm4.5 0h3v2h-3Z" />
      </svg>
    </ToolbarButton>
  );
}
