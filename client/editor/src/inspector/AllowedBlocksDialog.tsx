/** 允许区块仅约束后续插入；弹窗草稿不改变现有子树。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import type { Node } from "prosemirror-model";
import { Button } from "../app/components/Button";
import { Modal } from "../app/components/Modal";
import { CheckboxControl } from "../app/sidebar/controls/controls";
import { bindingsOf } from "../bindings/service";
import {
  blockIcon,
  catalogItems,
  groupCatalog,
  inInserter,
  searchCatalog,
} from "../inserter/catalog";
import { findById } from "../serialize/ids";
import { nodeName } from "../schema/schema";
import { useEditorState, type EditorStore } from "../ui/store";
import "./AllowedBlocksDialog.css";

function MixedCheckbox({
  label,
  value,
  disabled,
  onChange,
}: {
  readonly label: string;
  readonly value: boolean | null;
  readonly disabled: boolean;
  readonly onChange: (checked: boolean) => void;
}) {
  const root = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const input = root.current?.querySelector("input");
    if (input) {
      input.indeterminate = value === null;
      input.setAttribute("aria-checked", value === null ? "mixed" : String(value));
    }
  }, [value]);
  return (
    <div ref={root} class={value === null ? "is-mixed" : undefined}>
      <CheckboxControl
        label={label}
        checked={value === true}
        disabled={disabled}
        onChange={onChange}
      />
    </div>
  );
}

const namesOf = (value: unknown): string[] | null =>
  Array.isArray(value) ? value.filter((name): name is string => typeof name === "string") : null;
const same = (a: string[] | null, b: string[] | null) =>
  a === null || b === null ? a === b : a.length === b.length && a.every((name) => b.includes(name));

export function AllowedBlocksDialog({
  store,
  blockId,
  onClose,
}: {
  readonly store: EditorStore;
  readonly blockId: string;
  readonly onClose: () => void;
}) {
  const state = useEditorState(store);
  const target = findById(state.doc, blockId);
  const [draft, setDraft] = useState<Set<string> | null>(() => {
    const initial = namesOf(target?.node.attrs.allowedBlocks);
    return initial === null ? null : new Set(initial);
  });
  const [query, setQuery] = useState("");
  const search = useRef<HTMLInputElement>(null);
  const parentType = target?.node.type;
  const items = useMemo(
    () =>
      [...store.canvas.codec.definitions.values()]
        .filter(inInserter)
        .filter((definition) => {
          const child = store.canvas.codec.schema.nodes[nodeName(definition.name)];
          const summary = store.canvas.codec.schema.nodes.np_details_summary;
          const match = parentType?.name === nodeName("core/details") && summary
            ? parentType.contentMatch.matchType(summary)
            : parentType?.contentMatch;
          return child && match?.matchType(child);
        })
        .map((definition) => catalogItems(definition)[0]!),
    [store.canvas.codec, parentType],
  );
  const allNames = items.map((item) => item.definition.name);
  const groups = groupCatalog(searchCatalog(items, query));
  const disabled = !store.canvas.view.editable || !target || !!bindingsOf(target.node).allowedBlocks;
  const checked = (name: string) => draft === null || draft.has(name);
  const status = (names: readonly string[]): boolean | null => {
    const count = names.filter(checked).length;
    return count === 0 ? false : count === names.length ? true : null;
  };
  const toggle = (names: readonly string[], selected: boolean) => {
    if (disabled) return;
    const next = new Set(draft ?? allNames);
    for (const name of names) {
      if (selected) next.add(name);
      else next.delete(name);
    }
    setDraft(next);
  };
  useEffect(() => {
    search.current?.focus();
  }, []);
  const apply = () => {
    const current = findById(store.state.doc, blockId);
    if (!store.canvas.view.editable || !current || bindingsOf(current.node).allowedBlocks) return;
    // 逐项选满与全选一致：不存白名单，后续注册的新区块也可使用。
    const value =
      draft === null || (allNames.length > 0 && allNames.every((name) => draft.has(name)))
        ? null
        : [...draft];
    if (!same(namesOf(current.node.attrs.allowedBlocks), value)) {
      const view = store.canvas.view;
      view.dispatch(
        closeHistory(view.state.tr).setNodeAttribute(current.pos, "allowedBlocks", value),
      );
      view.dispatch(closeHistory(view.state.tr));
    }
    onClose();
  };
  return (
    <Modal title={__("AllowedBlocks.Manage")} class="npe-allowed-blocks" onClose={onClose}>
      <p class="npe-allowed-blocks__description">{__("AllowedBlocks.Description")}</p>
      <div class="npe-allowed-blocks__search">
        <WpIcon name="search" size={20} />
        <input
          ref={search}
          type="search"
          aria-label={__("AllowedBlocks.Search")}
          placeholder={__("AllowedBlocks.Search")}
          value={query}
          onInput={(event) => setQuery(event.currentTarget.value)}
        />
        {query && (
          <Button
            icon="close-small"
            size="compact"
            label={__("SearchControl.ResetSearch")}
            onClick={() => {
              setQuery("");
              search.current?.focus();
            }}
          />
        )}
      </div>
      <div class="npe-allowed-blocks__all">
        <MixedCheckbox
          label={__("Separator.SelectAll")}
          value={status(allNames)}
          disabled={disabled}
          onChange={(selected) => {
            if (!disabled) setDraft(selected ? null : new Set());
          }}
        />
      </div>
      <div role="region" aria-label={__("AllowedBlocks.Available")}>
        {groups.map((group) => (
          <fieldset class="npe-allowed-blocks__group" aria-label={group.label} key={group.key}>
            <div class="npe-allowed-blocks__category">
              <MixedCheckbox
                label={group.label}
                value={status(group.items.map((item) => item.definition.name))}
                disabled={disabled}
                onChange={(selected) =>
                  toggle(
                    group.items.map((item) => item.definition.name),
                    selected,
                  )
                }
              />
            </div>
            <ul>
              {group.items.map((item) => (
                <li key={item.definition.name}>
                  <MixedCheckbox
                    label={item.title}
                    value={checked(item.definition.name)}
                    disabled={disabled}
                    onChange={(selected) => toggle([item.definition.name], selected)}
                  />
                  <WpIcon name={blockIcon(item.icon)} size={24} />
                </li>
              ))}
            </ul>
          </fieldset>
        ))}
        {!groups.length && (
          <p role="status" class="npe-allowed-blocks__empty">
            {__("AllowedBlocks.NoResults")}
          </p>
        )}
      </div>
      <div class="npe-allowed-blocks__actions">
        <Button variant="tertiary" onClick={onClose}>
          {__("Common.Cancel")}
        </Button>
        <Button variant="primary" onClick={apply} disabled={disabled}>
          {__("Separator.Apply")}
        </Button>
      </div>
    </Modal>
  );
}

export function AllowedBlocksControl({
  store,
  node,
}: {
  readonly store: EditorStore;
  readonly node: Node;
}) {
  const [open, setOpen] = useState(false);
  return (
    <div class="npe-allowed-blocks-control">
      <span class="np-label">{__("AllowedBlocks.Title")}</span>
      <Button
        variant="secondary"
        disabled={!!bindingsOf(node).allowedBlocks}
        onClick={() => setOpen(true)}
      >
        {__("AllowedBlocks.Manage")}
      </Button>
      <p class="np-help">{__("AllowedBlocks.Help")}</p>
      {open && (
        <AllowedBlocksDialog
          store={store}
          blockId={String(node.attrs.id)}
          onClose={() => setOpen(false)}
        />
      )}
    </div>
  );
}
