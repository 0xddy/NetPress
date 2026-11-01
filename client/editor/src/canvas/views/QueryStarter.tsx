import { __, newBlockId, WpIcon, type Block } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useRef, useState } from "preact/hooks";
import { Button } from "../../app/components/Button";
import { Modal } from "../../app/components/Modal";
import { PatternItem, searchPatterns, usePatternList } from "../../inserter/PatternsPanel";
import { SearchControl } from "../../inserter/SearchControl";
import { gridKeyDown } from "../../inserter/BlockTypesList";
import { nullPatternService, type PatternService } from "../../patterns/service";
import "./query-starter.css";

// 图标沿用 WordPress core/query/variations（GPL-2.0-or-later），与 wp-icons 同源。
const VARIATIONS = [
  {
    get title() {
      return __("标题和日期");
    },
    types: ["core/post-title", "core/post-date"],
    path: "M41 9H7v3h34V9zm-22 5H7v1h12v-1zM7 26h12v1H7v-1zm34-5H7v3h34v-3zM7 38h12v1H7v-1zm34-5H7v3h34v-3z",
  },
  {
    get title() {
      return __("标题和摘要");
    },
    types: ["core/post-title", "core/post-excerpt"],
    path: "M41 9H7v3h34V9zm-4 5H7v1h30v-1zm4 3H7v1h34v-1zM7 20h30v1H7v-1zm0 12h30v1H7v-1zm34 3H7v1h34v-1zM7 38h30v1H7v-1zm34-11H7v3h34v-3z",
  },
  {
    get title() {
      return __("标题、日期和摘要");
    },
    types: ["core/post-title", "core/post-date", "core/post-excerpt"],
    path: "M41 9H7v3h34V9zm-22 5H7v1h12v-1zm22 3H7v1h34v-1zM7 20h34v1H7v-1zm0 12h12v1H7v-1zm34 3H7v1h34v-1zM7 38h34v1H7v-1zm34-11H7v3h34v-3z",
  },
  {
    get title() {
      return __("图片、日期和标题");
    },
    types: ["core/post-featured-image", "core/post-date", "core/post-title"],
    path: "M7 9h34v6H7V9zm12 8H7v1h12v-1zm18 3H7v1h30v-1zm0 18H7v1h30v-1zM7 35h12v1H7v-1zm34-8H7v6h34v-6z",
  },
];

/** 复制样板的完整属性与扩展字段，只给每个区块重新分配 ID。 */
function copyChildren(blocks: readonly Block[]): Block[] {
  return blocks.map(({ children, ...block }) => ({
    ...structuredClone(block),
    id: newBlockId(),
    ...(children ? { children: copyChildren(children) } : {}),
  }));
}

/** 循环查询首次插入的叶子界面，交由调用方把子区块写入画布。 */
export function QueryStarter({
  onChoose,
  patterns,
}: {
  readonly onChoose: (children: readonly Block[], attrs?: Block["attrs"]) => void;
  readonly patterns?: PatternService | undefined;
}): ComponentChildren {
  const [blank, setBlank] = useState(false);
  const [choosing, setChoosing] = useState(false);
  const [search, setSearch] = useState("");
  const searchInput = useRef<HTMLInputElement>(null);
  const results = useRef<HTMLDivElement>(null);
  const service = patterns ?? nullPatternService;
  const { list } = usePatternList(service);
  const queryPatterns = service.available
    ? (list?.items.flatMap((pattern) => {
        const query = pattern.content.blocks.find((block) => block.type === "core/query");
        return !pattern.synced && query ? [{ pattern, query }] : [];
      }) ?? [])
    : [];
  const matchingPatterns = searchPatterns(
    queryPatterns.map(({ pattern }) => pattern),
    search,
    "",
  );

  return (
    <div class="npe-query-starter">
      <h2 class="npe-query-starter__title">
        <WpIcon name="loop" />
        {__("循环查询")}
      </h2>
      {blank ? (
        <>
          <p class="npe-query-starter__description">{__("选择样式变化以开始：")}</p>
          <ul class="npe-query-starter__variations" aria-label={__("区块变体")}>
            {VARIATIONS.map((variation, index) => (
              <li key={variation.title}>
                <Button
                  variant="tertiary"
                  class="npe-query-starter__variation"
                  label={variation.title}
                  autoFocus={index === 0}
                  onClick={() =>
                    onChoose([
                      {
                        id: newBlockId(),
                        type: "core/post-template",
                        children: variation.types.map((type) => ({
                          id: newBlockId(),
                          type,
                        })),
                      },
                      {
                        id: newBlockId(),
                        type: "core/query-pagination",
                        children: [
                          "core/query-pagination-previous",
                          "core/query-pagination-numbers",
                          "core/query-pagination-next",
                        ].map((type) => ({ id: newBlockId(), type })),
                      },
                      {
                        id: newBlockId(),
                        type: "core/query-no-results",
                        children: [
                          {
                            id: newBlockId(),
                            type: "core/paragraph",
                            attrs: {
                              placeholder: __("添加当查询返回无结果时所要显示的文本或区块。"),
                            },
                          },
                        ],
                      },
                    ])
                  }
                >
                  <svg
                    viewBox="0 0 48 48"
                    width="48"
                    height="48"
                    fill="currentColor"
                    aria-hidden="true"
                    focusable="false"
                  >
                    <path d={variation.path} />
                  </svg>
                </Button>
                <span>{variation.title}</span>
              </li>
            ))}
          </ul>
        </>
      ) : (
        <>
          <p class="npe-query-starter__description">{__("为查询循环选择一个样板或以空白开始。")}</p>
          <div class="npe-query-starter__actions">
            {queryPatterns.length > 0 && (
              <Button variant="primary" onClick={() => setChoosing(true)}>
                {__("选择")}
              </Button>
            )}
            <Button variant="secondary" onClick={() => setBlank(true)}>
              {__("开始空白")}
            </Button>
          </div>
        </>
      )}
      {choosing && queryPatterns.length > 0 && (
        <Modal
          title={__("选择一个样板")}
          onClose={() => setChoosing(false)}
          size="fill"
          class="npe-query-patterns"
        >
          <div onKeyDown={(event) => gridKeyDown(event, results.current, searchInput.current)}>
            <SearchControl
              label={__("搜索")}
              value={search}
              onChange={setSearch}
              inputRef={searchInput}
            />
            <div
              class="npe-query-starter__patterns"
              ref={results}
              role="listbox"
              aria-label={__("区块样板")}
              data-ins-list=""
              data-columns="3"
            >
              {matchingPatterns.map((pattern, index) => (
                <PatternItem
                  key={pattern.name}
                  pattern={pattern}
                  service={service}
                  fallback={__(pattern.title)}
                  width={400}
                  showTitle
                  tabbable={index === 0}
                  onInsert={() => {
                    const query = queryPatterns.find(
                      (entry) => entry.pattern.name === pattern.name,
                    )!.query;
                    setChoosing(false);
                    onChoose(copyChildren(query.children ?? []), structuredClone(query.attrs));
                  }}
                />
              ))}
            </div>
            {matchingPatterns.length === 0 && <p>{__("未找到结果。")}</p>}
          </div>
        </Modal>
      )}
    </div>
  );
}
