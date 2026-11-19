import { __ } from "@netpress/editor-sdk";
import { Button } from "../app/components/Button";
import { type HtmlControlsProps, htmlControlDisabled, openHtmlCode } from "../toolbar/HtmlControls";

/** 原生 HTML 侧栏只保留有效的编辑代码入口。 */
export function HtmlSettingsPanel(props: HtmlControlsProps) {
  return (
    <div class="npe-sb-field">
      <Button
        variant="secondary"
        disabled={htmlControlDisabled(props)}
        onClick={(event) => openHtmlCode(props, event.currentTarget)}
      >
        {__("Html.EditCode")}
      </Button>
    </div>
  );
}
