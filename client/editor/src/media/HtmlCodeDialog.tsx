import { __ } from "@netpress/editor-sdk";
import { useId, useState } from "preact/hooks";
import { Modal } from "../app/components/Modal";
import { Button } from "../app/components/Button";
import { useViewportMatch } from "../app/components/useViewportMatch";
import { HtmlSandbox } from "./HtmlSandbox";
import { parseContent, serializeContent, type HtmlCode } from "./html-code";
import "./HtmlCodeDialog.css";

export function HtmlCodeDialog({
  content,
  unfiltered,
  onClose,
  onSave,
}: {
  readonly content: string;
  readonly unfiltered: boolean;
  readonly onClose: () => void;
  readonly onSave: (content: string) => boolean;
}) {
  const [code, setCode] = useState(() => parseContent(content));
  const [tab, setTab] = useState<keyof HtmlCode>("html");
  const [full, setFull] = useState(false);
  const [conflict, setConflict] = useState(false);
  const mobile = useViewportMatch("(max-width: 599px)");
  const id = useId();
  const tabs = unfiltered ? (["html", "css", "js"] as const) : (["html"] as const);
  const labels = { html: "HTML", css: "CSS", js: "JavaScript" };
  const placeholders = {
    html: __("Html.WriteHTML"),
    css: __("Html.WriteCSS"),
    js: __("Html.WriteJavaScript"),
  };
  return (
    <Modal
      title={__("Html.Editor")}
      onClose={onClose}
      showHeader={false}
      size={full ? "fill" : "large"}
      dismissOnEscape={false}
      dismissOnBackdrop={false}
      initialFocus="textarea"
      class="npe-html-dialog"
    >
      <div class="npe-html-dialog__header">
        <div role="tablist" aria-label={__("Html.Editor")}>
          {tabs.map((item, index) => (
            <button
              key={item}
              type="button"
              role="tab"
              id={`${id}-${item}`}
              aria-controls={`${id}-panel`}
              aria-selected={tab === item}
              tabIndex={tab === item ? 0 : -1}
              onClick={() => setTab(item)}
              onKeyDown={(event) => {
                const offset = event.key === "ArrowRight" ? 1 : event.key === "ArrowLeft" ? -1 : 0;
                if (!offset && event.key !== "Home" && event.key !== "End") return;
                event.preventDefault();
                const next =
                  event.key === "Home"
                    ? tabs[0]!
                    : event.key === "End"
                      ? tabs[tabs.length - 1]!
                      : tabs[(index + offset + tabs.length) % tabs.length]!;
                setTab(next);
                document.getElementById(`${id}-${next}`)?.focus();
              }}
            >
              {labels[item]}
            </button>
          ))}
        </div>
        {!mobile && (
          <Button
            icon={full ? "square" : "fullscreen"}
            label={__("Html.ToggleFullscreen")}
            onClick={() => setFull(!full)}
          />
        )}
      </div>
      {!unfiltered && (code.css.trim() || code.js.trim()) && (
        <p class="npe-html-dialog__notice" role="status">
          {__("Html.RestrictedContent")}
        </p>
      )}
      <div class="npe-html-dialog__body">
        <div role="tabpanel" id={`${id}-panel`} aria-labelledby={`${id}-${tab}`}>
          {tabs.map((item) => (
            <textarea
              key={item}
              hidden={tab !== item}
              tabIndex={tab === item ? 0 : -1}
              aria-label={labels[item]}
              spellcheck={false}
              placeholder={placeholders[item]}
              value={code[item]}
              onInput={(event) => setCode({ ...code, [item]: event.currentTarget.value })}
            />
          ))}
        </div>
        <div class="npe-html-dialog__preview">
          <HtmlSandbox content={serializeContent(code)} title={__("Html.Preview")} />
        </div>
      </div>
      <div class="npe-html-dialog__footer">
        {conflict && <p role="alert">{__("Html.ContentChanged")}</p>}
        <Button variant="tertiary" onClick={onClose}>
          {__("Common.Cancel")}
        </Button>
        <Button
          variant="primary"
          onClick={() => {
            if (!onSave(serializeContent(unfiltered ? code : { ...code, css: "", js: "" })))
              setConflict(true);
          }}
        >
          {__("Html.Update")}
        </Button>
      </div>
    </Modal>
  );
}
