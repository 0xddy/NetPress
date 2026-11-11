import { __ } from "@netpress/editor-sdk";
import { useEffect, useRef, useState } from "preact/hooks";
import { gridKeyDown } from "../../../inserter/BlockTypesList";
import { PatternGrid, searchPatterns } from "../../../inserter/PatternsPanel";
import { SearchControl } from "../../../inserter/SearchControl";
import type { PatternInfo } from "../../../patterns/service";
import { Modal } from "../../components/Modal";
import { useViewportMatch } from "../../components/useViewportMatch";
import { loadContentTemplate } from "../../content-templates";
import { useApp } from "../../services";
import "../../header/starter-patterns.css";

export function TemplateAssignmentDialog({ id, template, onClose, onSelect }: {
  readonly id: number;
  readonly template: string | null;
  readonly onClose: () => void;
  readonly onSelect: (value: string) => void;
}) {
  const app = useApp();
  const [query, setQuery] = useState("");
  const [options, setOptions] = useState<readonly PatternInfo[] | null>();
  const content = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const compact = useViewportMatch("(max-width: 782px)");
  useEffect(() => {
    const request = new AbortController();
    const finish = (items: readonly PatternInfo[] | null) => {
      if (!request.signal.aborted) setOptions(items);
    };
    void loadContentTemplate(app, id, template, request.signal, true).then(
      snapshot => finish(snapshot?.choices?.filter(choice => choice.value !== (template ?? "default")).map(choice => ({
        name: choice.value, title: choice.title, description: null, categories: [],
        keywords: [], source: "theme", synced: false, id: null, content: choice.body,
      })) ?? null),
      () => finish(null),
    );
    return () => request.abort();
  }, [app, id, template]);
  const title = __("Rows.ChooseATemplate");
  const shown = options && searchPatterns(options, query, true);
  const { patterns, codec } = app.store.canvas;
  return <Modal title={title} onClose={onClose} size="fill" class="npe-starter-patterns" initialFocus="input[type=search]">
    <div class="npe-starter-patterns__list" ref={content}
      onKeyDown={event => gridKeyDown(event, content.current, input.current)}>
      <SearchControl label={__("Common.Search")} value={query} onChange={setQuery} inputRef={input} clearOnEscape={false} />
      {shown?.length ? <PatternGrid patterns={shown} service={patterns} codec={codec} label={title} columns={compact ? 1 : 2}
        showTitles onInsert={pattern => onSelect(pattern.name)} /> :
        <p role="status">{options === undefined ? __("ThemeDesign.PreviewLoading") :
          options === null ? __("ThemeDesign.PreviewUnavailable") : __("CommandPalette.NoResultsFound")}</p>}
    </div>
  </Modal>;
}
