import { bindingsOf } from "../bindings/service";
import { SearchControl } from "../inserter/SearchControl";
import "../inserter/inserter.css";
import { __ } from "@netpress/editor-sdk";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { Modal } from "../app/components/Modal";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { iconLibrary, iconSvg, type IconCollection, type LibraryIcon } from "../icon-library";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { ToolbarButton } from "./ToolbarParts";
import "./IconToolbar.css";

/** 控件状态与提交共用实时选区、身份和绑定检查。 */
export function canChangeIcon(
  store: EditorStore,
  node: Node,
  patch: Readonly<Record<string, unknown>>,
): boolean {
  const view = store.canvas.view;
  if (view.isDestroyed || !view.editable) return false;
  const found = findById(view.state.doc, String(node.attrs.id));
  return (
    found?.node.type === node.type &&
    blockTarget(view.state)?.node.attrs.id === node.attrs.id &&
    Object.keys(patch).every((key) => key in found.node.attrs && !bindingsOf(found.node)[key])
  );
}

/** 按稳定身份和当前选区写入，过期弹窗无法修改另一个区块。 */
export function changeIcon(
  store: EditorStore,
  node: Node,
  patch: Readonly<Record<string, unknown>>,
) {
  if (!canChangeIcon(store, node, patch)) return;
  const view = store.canvas.view;
  setBlockAttrs(patch)(view.state, (tr) => view.dispatch(closeHistory(tr)));
  view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
}
export function IconToolbar({ store, node }: { readonly store: EditorStore; readonly node: Node }) {
  const [open, setOpen] = useState(false);
  useEffect(() => {
    setOpen(false);
  }, [node.attrs.id]);
  const can = (field: string) => canChangeIcon(store, node, { [field]: node.attrs[field] });
  return (
    <>
      {node.attrs.icon && (
        <>
          <ToolbarButton
            icon="flip-horizontal"
            label={__("IconBlock.FlipHorizontal")}
            pressed={!!node.attrs.flipHorizontal}
            disabled={!can("flipHorizontal")}
            onClick={() => changeIcon(store, node, { flipHorizontal: !node.attrs.flipHorizontal })}
          />
          <ToolbarButton
            icon="flip-vertical"
            label={__("IconBlock.FlipVertical")}
            pressed={!!node.attrs.flipVertical}
            disabled={!can("flipVertical")}
            onClick={() => changeIcon(store, node, { flipVertical: !node.attrs.flipVertical })}
          />
          <ToolbarButton
            icon="rotate-right"
            label={__("IconBlock.Rotate")}
            disabled={!can("rotation")}
            onClick={() =>
              changeIcon(store, node, { rotation: ((Number(node.attrs.rotation) || 0) + 90) % 360 })
            }
          />
        </>
      )}
      <ToolbarButton
        label={(node.attrs.icon ? __("IconBlock.Replace") : __("IconBlock.Choose"))}
        disabled={!can("icon")}
        onClick={() => {
          if (can("icon")) setOpen(true);
        }}
      >
        {(node.attrs.icon ? __("IconBlock.Replace") : __("IconBlock.Choose"))}
      </ToolbarButton>
      {open && (
        <IconChooser
          key={String(node.attrs.id)}
          store={store}
          node={node}
          onClose={() => setOpen(false)}
        />
      )}
    </>
  );
}
function IconPreview({ content }: { readonly content: string }) {
  const ref = useRef<HTMLSpanElement>(null);
  useLayoutEffect(() => {
    const svg = iconSvg(content);
    ref.current?.replaceChildren(...(svg ? [svg] : []));
  }, [content]);
  return <span ref={ref} class="npe-icon-library__icon" aria-hidden="true" />;
}
const normalize = (value: string) =>
  value
    .normalize("NFD")
    .replace(/[\u0300-\u036f]/g, "")
    .trim()
    .toLowerCase();
function IconChooser({
  store,
  node,
  onClose,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly onClose: () => void;
}) {
  const library = iconLibrary(
    store.canvas.view,
    store.canvas.plugins?.host ?? store.context ?? undefined,
  );
  const [collections, setCollections] = useState<readonly IconCollection[]>([]);
  const [collection, setCollection] = useState<string | null>(null);
  const [icons, setIcons] = useState<readonly LibraryIcon[]>([]);
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState("");
  const [loading, setLoading] = useState(true);
  const [failed, setFailed] = useState(false);
  const [limit, setLimit] = useState(20);
  const grid = useRef<HTMLDivElement>(null);
  useEffect(() => {
    let live = true;
    void library
      .collections()
      .then((items) => {
        if (!live) return;
        setCollections(items);
        const selected = String(node.attrs.icon ?? "").split("/")[0];
        setCollection(items.find((item) => item.slug === selected)?.slug ?? items[0]?.slug ?? "");
      })
      .catch(() => {
        if (live) {
          setFailed(true);
          setLoading(false);
        }
      });
    return () => {
      live = false;
    };
  }, [library]);
  useEffect(() => {
    if (collection === null) return;
    let live = true;
    setLoading(true);
    setFailed(false);
    void library
      .icons(collection)
      .then((items) => {
        if (live) {
          setIcons(items);
          setLoading(false);
        }
      })
      .catch(() => {
        if (live) {
          setFailed(true);
          setLoading(false);
        }
      });
    return () => {
      live = false;
    };
  }, [library, collection]);
  useEffect(() => {
    const timer = window.setTimeout(() => setQuery(normalize(search)), 300);
    return () => window.clearTimeout(timer);
  }, [search]);
  const filtered = icons.filter(
    (icon) => normalize(icon.name).includes(query) || normalize(icon.label).includes(query),
  );
  useEffect(() => {
    setLimit(20);
  }, [icons, query]);
  useEffect(() => {
    if (limit >= filtered.length) return;
    const timer = window.setTimeout(() => setLimit((value) => value + 20), 16);
    return () => window.clearTimeout(timer);
  }, [limit, filtered.length]);
  useLayoutEffect(() => {
    grid.current
      ?.querySelector<HTMLElement>('[aria-pressed="true"]')
      ?.scrollIntoView?.({ block: "center" });
  }, [limit, loading]);
  return (
    <Modal
      title={__("IconBlock.ChooseTitle")}
      size="fill"
      class="npe-icon-library"
      initialFocus="input"
      onClose={onClose}
    >
      <div class="npe-icon-library__sidebar">
        <SearchControl
          value={search}
          label={__("IconBlock.Search")}
          onChange={setSearch}
          clearOnEscape={false}
        />
        <div
          role="tablist"
          aria-orientation="vertical"
          aria-label={__("IconBlock.ChooseTitle")}
          onKeyDown={(event) => {
            const tabs = [
              ...event.currentTarget.querySelectorAll<HTMLButtonElement>('[role="tab"]'),
            ];
            const index = tabs.indexOf(document.activeElement as HTMLButtonElement);
            const next =
              event.key === "ArrowDown"
                ? (index + 1) % tabs.length
                : event.key === "ArrowUp"
                  ? (index + tabs.length - 1) % tabs.length
                  : event.key === "Home"
                    ? 0
                    : event.key === "End"
                      ? tabs.length - 1
                      : -1;
            if (next >= 0) {
              event.preventDefault();
              tabs[next]?.focus();
              tabs[next]?.click();
            }
          }}
        >
          {[{ slug: "", label: __("PatternsPanel.All") }, ...collections].map((item) => (
            <button
              type="button"
              role="tab"
              aria-selected={collection === item.slug}
              tabIndex={collection === item.slug ? 0 : -1}
              onClick={() => setCollection(item.slug)}
            >
              {item.label}
            </button>
          ))}
        </div>
      </div>
      <div class="npe-icon-library__panel" role="tabpanel">
        {loading ? (
          <div role="status" aria-label={__("IconBlock.Loading")}>
            <span class="npe-icon-library__spinner" aria-hidden="true" />
          </div>
        ) : failed ? (
          <div role="alert">{__("IconBlock.LoadFailed")}</div>
        ) : !filtered.length ? (
          <p>{__("IconBlock.NoResults")}</p>
        ) : (
          <div
            class="npe-icon-library__grid"
            ref={grid}
            aria-label={__("IconBlock.ChooseTitle")}
            onKeyDown={(event) => {
              const buttons = [
                ...event.currentTarget.querySelectorAll<HTMLButtonElement>("button"),
              ];
              const index = buttons.indexOf(document.activeElement as HTMLButtonElement);
              const columns = Math.max(1, Math.floor(event.currentTarget.clientWidth / 150));
              const next =
                event.key === "ArrowRight"
                  ? index + 1
                  : event.key === "ArrowLeft"
                    ? index - 1
                    : event.key === "ArrowDown"
                      ? index + columns
                      : event.key === "ArrowUp"
                        ? index - columns
                        : event.key === "Home"
                          ? 0
                          : event.key === "End"
                            ? buttons.length - 1
                            : -1;
              if (next >= 0 && next < buttons.length) {
                event.preventDefault();
                buttons[next]?.focus();
              }
            }}
          >
            {filtered.slice(0, limit).map((icon) => (
              <button
                key={icon.name}
                type="button"
                aria-pressed={node.attrs.icon === icon.name}
                disabled={!canChangeIcon(store, node, { icon: icon.name })}
                onClick={() => {
                  changeIcon(store, node, { icon: icon.name });
                  onClose();
                }}
              >
                <IconPreview content={icon.content} />
                <span>{icon.label}</span>
              </button>
            ))}
          </div>
        )}
      </div>
    </Modal>
  );
}
