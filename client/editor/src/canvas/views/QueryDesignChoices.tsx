import { __ } from "@netpress/editor-sdk";
import { useMemo, useRef, useState } from "preact/hooks";
import { gridKeyDown } from "../../inserter/BlockTypesList";
import { PatternItem, searchPatterns, usePatternList } from "../../inserter/PatternsPanel";
import { SearchControl } from "../../inserter/SearchControl";
import { projectQueryDesign, queryDesigns } from "../../patterns/query-design";
import type { PatternInfo, PatternService } from "../../patterns/service";

export function useQueryDesigns(service: PatternService, namespace?: string) {
  const { list } = usePatternList(service);
  return useMemo(() => queryDesigns(list?.items ?? [], namespace), [list, namespace]);
}

/** 初始全屏挑选与工具栏换版式共用同一份卡片与预览。 */
export function QueryDesignChoices({
  service, patterns, postType, search, columns, width, onChoose,
}: {
  readonly service: PatternService;
  readonly patterns: readonly PatternInfo[];
  readonly postType: string;
  readonly search: boolean;
  readonly columns: number;
  readonly width: number;
  readonly onChoose: (pattern: PatternInfo) => void;
}) {
  const [keyword, setKeyword] = useState("");
  const input = useRef<HTMLInputElement>(null);
  const results = useRef<HTMLDivElement>(null);
  const previews = useMemo(() => new Map(patterns.map((pattern) => [
    pattern.name, { ...pattern, content: projectQueryDesign(pattern.content, { postType }) },
  ])), [patterns, postType]);
  const visible = searchPatterns(patterns, keyword, true);
  return (
    <div onKeyDown={(event) => gridKeyDown(event, results.current, input.current)}>
      {search && <SearchControl label={__("Common.Search")} value={keyword} onChange={setKeyword} inputRef={input} />}
      <div
        class={search ? "npe-query-starter__patterns" : "npe-query-design__patterns"}
        ref={results}
        role="listbox"
        aria-label={__("QueryStarter.Patterns")}
        data-ins-list=""
        data-columns={columns}
      >
        {visible.map((pattern, index) => (
          <PatternItem
            key={pattern.name}
            pattern={previews.get(pattern.name)!}
            service={service}
            fallback={pattern.title}
            width={width}
            showTitle={search}
            titleAsTooltip={!search}
            tabbable={index === 0}
            onInsert={() => onChoose(pattern)}
          />
        ))}
      </div>
      {visible.length === 0 && <p>{__("CommandPalette.NoResultsFound")}</p>}
    </div>
  );
}
