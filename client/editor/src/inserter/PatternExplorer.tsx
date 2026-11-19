import { __, sprintf } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { Modal } from "../app/components/Modal";
import type { PatternInfo, PatternService } from "../patterns/service";
import type { Codec } from "../serialize/json";
import { gridKeyDown } from "./BlockTypesList";
import {
  ALL_PATTERNS,
  PatternGrid,
  PatternListStatus,
  patternTabs,
  patternsInCategory,
  searchPatterns,
  type PatternListState,
} from "./PatternsPanel";
import { SearchControl } from "./SearchControl";

const PAGE_SIZE = 20;

interface PatternExplorerProps {
  readonly service: PatternService;
  readonly state: PatternListState;
  readonly codec: Codec;
  readonly initialCategory: string;
  /** 返回拒绝插入的原因；成功后由调用方关闭浏览器。 */
  readonly onInsert: (pattern: PatternInfo) => string | null;
  readonly onClose: () => void;
}

/** 插入器的全屏样板浏览。 */
export function PatternExplorer({ service, state, codec, initialCategory, onInsert, onClose }: PatternExplorerProps) {
  const [query, setQuery] = useState("");
  const [category, setCategory] = useState(initialCategory);
  const [requestedPage, setPage] = useState(1);
  const [error, setError] = useState<string | null>(null);
  const search = useRef<HTMLInputElement>(null);
  const results = useRef<HTMLDivElement>(null);
  const title = __("QueryStarter.Patterns");
  const searching = query.trim() !== "";
  const categories = state.list ? patternTabs(state.list) : [];
  const selected = categories.some((item) => item.key === category) ? category : ALL_PATTERNS;
  const matches = state.list
    ? searchPatterns(patternsInCategory(state.list, searching ? ALL_PATTERNS : selected), query)
    : [];
  const pages = Math.max(1, Math.ceil(matches.length / PAGE_SIZE));
  const page = Math.min(requestedPage, pages);
  const visible = matches.slice((page - 1) * PAGE_SIZE, page * PAGE_SIZE);

  useLayoutEffect(() => {
    if (results.current) results.current.scrollTop = 0;
  }, [page, searching, query, selected]);

  const resetResults = () => {
    setPage(1);
    setError(null);
  };
  const onKeyDown = (event: KeyboardEvent) => {
    const grid = results.current?.querySelector<HTMLElement>(".is-columns-auto");
    if (grid && (event.key === "ArrowUp" || event.key === "ArrowDown")) {
      // 与 CSS 实际列数同步，缩放窗口后仍沿同一列上下移动。
      grid.dataset.columns = getComputedStyle(grid).getPropertyValue("--npe-pattern-columns").trim() || "1";
    }
    gridKeyDown(event, results.current, search.current);
  };

  return (
    <Modal title={title} size="fill" class="npe-pattern-explorer" onClose={onClose} initialFocus=".npe-ins-search__input">
      <div class="npe-pattern-explorer__body" onKeyDown={onKeyDown}>
        <div class="npe-pattern-explorer__sidebar">
          <SearchControl
            value={query}
            onChange={(value) => {
              setQuery(value);
              resetResults();
            }}
            label={__("Common.Search")}
            inputRef={search}
            clearOnEscape={false}
          />
          {!searching && categories.length > 0 && (
            <div class="npe-pattern-explorer__categories" role="group" aria-label={__("InserterLibrary.BlockPatternCategories")}>
              {categories.map((item) => (
                <Button
                  key={item.key}
                  pressed={item.key === selected}
                  onClick={() => {
                    setCategory(item.key);
                    resetResults();
                  }}
                >
                  {item.label}
                </Button>
              ))}
            </div>
          )}
        </div>
        <div ref={results} class="npe-pattern-explorer__results">
          <PatternListStatus service={service} state={state} />
          {state.list && state.list.items.length > 0 && (
            <>
              {searching && (
                <h2 class="npe-pattern-explorer__search-title" aria-live="polite">
                  {sprintf(__("PatternExplorer.PatternsFound"), matches.length)}
                </h2>
              )}
              {visible.length > 0 && (
                <PatternGrid
                  patterns={visible}
                  service={service}
                  codec={codec}
                  onInsert={(pattern) => setError(onInsert(pattern))}
                  label={title}
                  columns="auto"
                />
              )}
              {matches.length > 0 && (
                <div class="npe-pattern-explorer__pagination">
                  <span>{sprintf(__("PatternsPanel.Items"), matches.length)}</span>
                  {pages > 1 && (
                    <nav aria-label={__("Querypagination.Pagination")}>
                      <Button size="compact" label={__("PatternExplorer.FirstPage")} disabled={page === 1}
                        accessibleWhenDisabled onClick={() => setPage(1)}>«</Button>
                      <Button size="compact" label={__("Querypagination.PreviousPage")} disabled={page === 1}
                        accessibleWhenDisabled onClick={() => setPage(page - 1)}>‹</Button>
                      <span aria-live="polite">{sprintf(__("PatternExplorer.PageOf"), page, pages)}</span>
                      <Button size="compact" label={__("Querypagination.NextPage")} disabled={page === pages}
                        accessibleWhenDisabled onClick={() => setPage(page + 1)}>›</Button>
                      <Button size="compact" label={__("PatternExplorer.LastPage")} disabled={page === pages}
                        accessibleWhenDisabled onClick={() => setPage(pages)}>»</Button>
                    </nav>
                  )}
                </div>
              )}
            </>
          )}
        </div>
      </div>
      {error && <p class="npe-pattern-explorer__error" role="alert">{error}</p>}
    </Modal>
  );
}
