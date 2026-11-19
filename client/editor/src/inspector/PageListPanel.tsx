/** 页面列表沿用原生父级组合框与重置菜单；编辑会转换成真实导航项目。 */
import { __ } from "@netpress/editor-sdk";
import { useEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { Button } from "../app/components/Button";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Modal } from "../app/components/Modal";
import { ToolbarButton } from "../toolbar/ToolbarParts";
import type { EditorStore } from "../ui/store";
import {
  usePageList,
  pageBranches,
  pageListNavigation,
  setPageListParent,
  convertPageList,
} from "../page-list";
import { bindingsOf } from "../bindings/service";

export function PageListEdit({
  store,
  node,
  confirm = false,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly confirm?: boolean;
}) {
  const snapshot = usePageList(store.canvas.view, store.context?.apiBase);
  const [pending, setPending] = useState<Node | null>(null);
  const { view, codec } = store.canvas;
  const id = String(node.attrs.id);
  const found = (() => {
    let pos: number | null = null;
    view.state.doc.descendants((item, at) => {
      if (item === node) pos = at;
      return pos === null;
    });
    return pos;
  })();
  if (
    snapshot.status !== "ready" ||
    !snapshot.pages.length ||
    found === null ||
    pageListNavigation(view.state.doc, found) === null
  )
    return null;
  const command = convertPageList(codec, id, snapshot.pages, pending ?? node);
  const disabled = !view.editable || !command(view.state);
  const convert = () => {
    if (!view.editable || !command(view.state, view.dispatch, view)) return;
    setPending(null);
    view.focus();
  };
  return (
    <>
      {confirm ? (
        <ToolbarButton
          label={__("Common.Edit")}
          disabled={disabled}
          onClick={() => setPending(node)}
        >
          {__("Common.Edit")}
        </ToolbarButton>
      ) : (
        <>
          <p>{__("PageList.ConvertDescription")}</p>
          <Button variant="primary" disabled={disabled} onClick={convert}>
            {__("Common.Edit")}
          </Button>
        </>
      )}
      {pending && view.editable && (
        <PageListConvertModal store={store} node={pending} onClose={() => setPending(null)} />
      )}
    </>
  );
}

/** 工具栏与动态概览行共用确认，取消不切换真实区块选区。 */
export function PageListConvertModal({
  store,
  node,
  onClose,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly onClose: () => void;
}) {
  const snapshot = usePageList(store.canvas.view, store.context?.apiBase);
  const { view, codec } = store.canvas;
  const command = convertPageList(codec, String(node.attrs.id), snapshot.pages, node);
  const disabled = !view.editable || snapshot.status !== "ready" || !command(view.state);
  return (
    <Modal
      title={__("PageList.EditTitle")}
      size="small"
      class="npe-page-list-modal"
      onClose={onClose}
    >
      <p>{__("PageList.ConvertDescription")}</p>
      <div class="npe-page-list-modal__buttons">
        <Button variant="tertiary" onClick={onClose}>
          {__("Common.Cancel")}
        </Button>
        <Button
          variant="primary"
          disabled={disabled}
          onClick={() => {
            if (disabled || !view.editable || !command(view.state, view.dispatch, view)) return;
            onClose();
            view.focus();
          }}
        >
          {__("Common.Edit")}
        </Button>
      </div>
    </Modal>
  );
}

export function PageListPanel({
  store,
  node,
  prefix,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
}) {
  const snapshot = usePageList(store.canvas.view, store.context?.apiBase);
  const [query, setQuery] = useState("");
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const parent = Number(node.attrs.parentPageID ?? 0);
  const selected = snapshot.pages.find((page) => page.id === parent);
  const label = selected ? (selected.title.trim() ? selected.title : __("PageList.NoTitle")) : "";
  useEffect(() => {
    setQuery(label);
    setOpen(false);
  }, [label, parent]);
  const disabled = !store.canvas.view.editable || !!bindingsOf(node).parentPageID;
  const choose = (value: number) => {
    const { view } = store.canvas;
    if (disabled || !view.editable) return;
    setPageListParent(String(node.attrs.id), value)(view.state, view.dispatch, view);
    setOpen(false);
  };
  const levels = new Map<number, number>();
  const ordered: (typeof snapshot.pages)[number][] = [];
  const visit = (branches: ReturnType<typeof pageBranches>, level: number) => {
    for (const branch of branches) {
      levels.set(branch.page.id, level);
      ordered.push(branch.page);
      visit(branch.children, level + 1);
    }
  };
  visit(pageBranches(snapshot.pages, 0), 0);
  for (const page of snapshot.pages) if (!levels.has(page.id)) ordered.push(page);
  const options = ordered.filter(
    (page) => !query || page.title.toLocaleLowerCase().includes(query.toLocaleLowerCase()),
  );
  const listId = `${prefix}-parent-options`;
  if (!snapshot.pages.length)
    return snapshot.status === "error" ? <p role="alert">{__("PageList.Empty")}</p> : null;
  return (
    <section class="npe-page-list-settings" aria-label={__("Navigation.Settings")}>
      <div class="npe-page-list-settings__heading">
        <h2>{__("Navigation.Settings")}</h2>
        <DropdownMenu
          label={__("GallerySettings.Options")}
          icon="more-vertical"
          toggleProps={{ size: "small", disabled }}
          groups={[
            {
              items: [
                {
                  id: "parent",
                  label: __("PageList.Parent"),
                  disabled: disabled || parent === 0,
                  shortcut: parent !== 0 ? __("Common.Reset") : undefined,
                  onSelect: () => choose(0),
                },
              ],
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("GallerySettings.ResetAll"),
                  disabled: disabled || parent === 0,
                  onSelect: () => choose(0),
                },
              ],
            },
          ]}
        />
      </div>
      <label for={`${prefix}-parent`}>{__("PageList.Parent")}</label>
      <div class="npe-page-list-settings__parent">
        <input
          id={`${prefix}-parent`}
          class="np-input"
          role="combobox"
          value={query}
          disabled={disabled}
          aria-expanded={open}
          aria-controls={listId}
          aria-autocomplete="list"
          aria-activedescendant={open && options[active] ? `${listId}-${active}` : undefined}
          aria-describedby={`${prefix}-parent-help`}
          onFocus={() => {
            setOpen(true);
            setActive(0);
          }}
          onInput={(event) => {
            setQuery(event.currentTarget.value);
            setOpen(true);
            setActive(0);
          }}
          onBlur={() => {
            setOpen(false);
            setQuery(label);
          }}
          onKeyDown={(event) => {
            if (event.key === "ArrowDown" || event.key === "ArrowUp") {
              event.preventDefault();
              setOpen(true);
              setActive((index) =>
                Math.max(
                  0,
                  Math.min(options.length - 1, index + (event.key === "ArrowDown" ? 1 : -1)),
                ),
              );
            } else if (event.key === "Enter" && open && options[active]) {
              event.preventDefault();
              choose(options[active]!.id);
            } else if (event.key === "Escape") {
              event.preventDefault();
              setOpen(false);
              setQuery(label);
            }
          }}
        />
        {parent !== 0 && (
          <Button
            size="small"
            icon="close"
            label={__("Common.Reset")}
            disabled={disabled}
            onClick={() => choose(0)}
          />
        )}
      </div>
      {open && (
        <ul id={listId} role="listbox" aria-label={__("PageList.Parent")}>
          {options.map((page, index) => (
            <li
              id={`${listId}-${index}`}
              role="option"
              aria-selected={index === active}
              key={page.id}
              onMouseDown={(event) => {
                event.preventDefault();
                choose(page.id);
              }}
            >
              {"— ".repeat(levels.get(page.id) ?? 0)}
              {page.title.trim() ? page.title : __("PageList.NoTitle")}
            </li>
          ))}
        </ul>
      )}
      <p class="np-help" id={`${prefix}-parent-help`}>
        {__("PageList.ParentHelp")}
      </p>
      <PageListEdit store={store} node={node} />
    </section>
  );
}
