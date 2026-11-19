import { __, newBlockId, WpIcon, type Block } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useState } from "preact/hooks";
import { Button } from "../../app/components/Button";
import { Modal } from "../../app/components/Modal";
import { useViewportMatch } from "../../app/components/useViewportMatch";
import { nullPatternService, type PatternInfo, type PatternService } from "../../patterns/service";
import { QueryDesignChoices, useQueryDesigns } from "./QueryDesignChoices";
import "./query-starter.css";

// 图标沿用 WordPress core/query/variations（GPL-2.0-or-later），与 wp-icons 同源。
const VARIATIONS = [
  {
    get title() {
      return __("QueryStarter.TitleDate");
    },
    types: ["core/post-title", "core/post-date"],
    path: "M41 9H7v3h34V9zm-22 5H7v1h12v-1zM7 26h12v1H7v-1zm34-5H7v3h34v-3zM7 38h12v1H7v-1zm34-5H7v3h34v-3z",
  },
  {
    get title() {
      return __("QueryStarter.TitleExcerpt");
    },
    types: ["core/post-title", "core/post-excerpt"],
    path: "M41 9H7v3h34V9zm-4 5H7v1h30v-1zm4 3H7v1h34v-1zM7 20h30v1H7v-1zm0 12h30v1H7v-1zm34 3H7v1h34v-1zM7 38h30v1H7v-1zm34-11H7v3h34v-3z",
  },
  {
    get title() {
      return __("QueryStarter.TitleDateExcerpt");
    },
    types: ["core/post-title", "core/post-date", "core/post-excerpt"],
    path: "M41 9H7v3h34V9zm-22 5H7v1h12v-1zm22 3H7v1h34v-1zM7 20h34v1H7v-1zm0 12h12v1H7v-1zm34 3H7v1h34v-1zM7 38h34v1H7v-1zm34-11H7v3h34v-3z",
  },
  {
    get title() {
      return __("QueryStarter.ImageDateTitle");
    },
    types: ["core/post-featured-image", "core/post-date", "core/post-title"],
    path: "M7 9h34v6H7V9zm12 8H7v1h12v-1zm18 3H7v1h30v-1zm0 18H7v1h30v-1zM7 35h12v1H7v-1zm34-8H7v6h34v-6z",
  },
];

/** 循环查询首次插入的叶子界面，交由调用方把子区块写入画布。 */
export function QueryStarter({
  onChoose, onPattern, patterns, postType = "post", namespace,
}: {
  readonly onChoose: (children: readonly Block[]) => void;
  readonly onPattern?: ((pattern: PatternInfo) => boolean) | undefined;
  readonly patterns?: PatternService | undefined;
  readonly postType?: string | undefined;
  readonly namespace?: string | undefined;
}): ComponentChildren {
  const [blank, setBlank] = useState(false);
  const [choosing, setChoosing] = useState(false);
  const service = patterns ?? nullPatternService;
  const large = useViewportMatch("(min-width: 1280px)");
  const queryPatterns = useQueryDesigns(onPattern ? service : nullPatternService, namespace);

  return (
    <div class="npe-query-starter">
      <h2 class="npe-query-starter__title">
        <WpIcon name="loop" />
        {__("QueryStarter.QueryLoop")}
      </h2>
      {blank ? (
        <>
          <p class="npe-query-starter__description">
            {__("QueryStarter.ChooseAVariationToStartWith")}
          </p>
          <ul class="npe-query-starter__variations" aria-label={__("QueryStarter.BlockVariations")}>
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
                          ...(type === "core/post-date" && {
                            bindings: {
                              datetime: { source: "core/content", args: { key: "date" } },
                            },
                          }),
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
                              placeholder: __(
                                "QueryStarter.AddTextOrBlocksThatWillDisplayWhenAQuery",
                              ),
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
          <p class="npe-query-starter__description">
            {__("QueryStarter.ChooseAPatternForTheQueryLoopOrStartBlank")}
          </p>
          <div class="npe-query-starter__actions">
            {queryPatterns.length > 0 && (
              <Button variant="primary" onClick={() => setChoosing(true)}>
                {__("QueryStarter.Choose")}
              </Button>
            )}
            <Button variant="secondary" onClick={() => setBlank(true)}>
              {__("QueryStarter.StartBlank")}
            </Button>
          </div>
        </>
      )}
      {choosing && queryPatterns.length > 0 && (
        <Modal
          title={__("QueryStarter.ChooseAPattern")}
          onClose={() => setChoosing(false)}
          size="fill"
          class="npe-query-patterns"
          initialFocus='input[type="search"]'
        >
          <QueryDesignChoices
            service={service} patterns={queryPatterns} postType={postType} search columns={large ? 3 : 2} width={400}
            onChoose={(pattern) => { if (onPattern?.(pattern)) setChoosing(false); }}
          />
        </Modal>
      )}
    </div>
  );
}
