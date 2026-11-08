import { __, currentLocale, sprintf } from "@netpress/editor-sdk";
import { useId, useRef, useState } from "preact/hooks";
import { gridKeyDown } from "../inserter/BlockTypesList";
import { SearchControl } from "../inserter/SearchControl";
import { Modal } from "./components/Modal";
import { useViewportMatch } from "./components/useViewportMatch";
import type { TemplatePartPickerRequest } from "./template-part-actions";
import "./template-part-picker.css";

const COMPACT = "(max-width: 781px)";

function previewSource(value?: string): string | undefined {
  if (!value) return undefined;
  try {
    const url = new URL(value, document.baseURI);
    if (url.origin === window.location.origin && (url.protocol === "http:" || url.protocol === "https:"))
      return url.href;
  } catch {
    // 旧宿主或无效地址只显示部件名称。
  }
  return undefined;
}

export function TemplatePartPicker({ request, onClose, onChosen }: {
  readonly request: TemplatePartPickerRequest;
  readonly onClose: () => void;
  readonly onChosen: () => void;
}) {
  const [query, setQuery] = useState("");
  const [focused, setFocused] = useState<string | null>(null);
  const [error, setError] = useState("");
  const controls = useRef<HTMLDivElement>(null);
  const search = useRef<HTMLInputElement>(null);
  const headingId = useId();
  const compact = useViewportMatch(COMPACT);
  const locale = currentLocale();
  const term = query.trim().toLocaleLowerCase(locale);
  const results = request.parts.filter((part) =>
    part.label.toLocaleLowerCase(locale).includes(term) || part.name.toLowerCase().includes(term),
  );
  const tabbable = results.some((part) => part.name === focused) ? focused : results[0]?.name;
  return (
    <Modal title={request.title} class="npe-template-part-picker" onClose={onClose}
      initialFocus="input[type=search]">
      <div class="npe-template-part-picker__body" ref={controls}
        onKeyDown={(event) => gridKeyDown(event, controls.current, search.current)}>
        <SearchControl label={__("Common.Search")} value={query} onChange={setQuery}
          inputRef={search} clearOnEscape={false} />
        <h2 id={headingId}>{__("TemplatePartPicker.ExistingTemplateParts")}</h2>
        {error && <p role="alert">{error}</p>}
        {!results.length && <p role="status">{__("CommandPalette.NoResultsFound")}</p>}
        {!!results.length && (
          <div class="npe-template-part-picker__grid" role="listbox" aria-labelledby={headingId}
            data-ins-list="" data-columns={compact ? 2 : 3}>
            {results.map((part) => {
              const src = previewSource(part.previewUrl);
              return (
                <div key={part.name} role="presentation" class="npe-template-part-picker__card">
                  {src && <span class="npe-template-part-picker__preview" aria-hidden="true">
                    <iframe src={src} title={part.label} loading="lazy" sandbox="allow-same-origin"
                      tabIndex={-1} inert />
                  </span>}
                  <button type="button" role="option" aria-selected={false}
                    class="npe-template-part-picker__option" data-ins-item=""
                    tabIndex={part.name === tabbable ? 0 : -1} onFocus={() => setFocused(part.name)}
                    onClick={() => {
                      if (request.choose(part)) onChosen();
                      else setError(sprintf(__("InserterLibrary.CannotBeInsertedHere"), part.label));
                    }}>
                    {part.label}
                  </button>
                </div>
              );
            })}
          </div>
        )}
      </div>
    </Modal>
  );
}
