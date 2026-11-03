/** 原生共享菜单选择、经典菜单导入及新建；无站点主题权限仅保留公开预览。 */
import { __, apiFetch } from "@netpress/editor-sdk";
import { useEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Button } from "../app/components/Button";
import { navigationMenus, selectNavigationMenu, type MenuRecord } from "../navigation-menus";
import type { EditorStore } from "../ui/store";

export function SharedNavigationControl({
  store,
  node,
}: {
  readonly store: EditorStore;
  readonly node: Node;
}) {
  const context = store.context ?? store.canvas.plugins?.host;
  const [items, setItems] = useState<MenuRecord[]>([]);
  const [classic, setClassic] = useState<{ id: number; name: string }[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [, tick] = useState(0);
  const manager = context ? navigationMenus(context) : null;
  useEffect(() => manager?.subscribe(() => tick((value) => value + 1)), [manager]);
  useEffect(() => {
    if (!manager?.editable) return;
    const detach = manager.attach(store.canvas.view, store.canvas.codec);
    let active = true;
    void Promise.all([
      manager.list(),
      apiFetch<{ id: number; name: string }[]>(manager.context, `${manager.context.apiBase}/menus`),
    ]).then(
      ([menus, old]) => {
        if (active) {
          setItems(menus);
          setClassic(old);
        }
      },
      () => {
        if (active) setError(__("Navigation.MenuLoadFailed"));
      },
    );
    return () => {
      active = false;
      detach();
    };
  }, [manager, store]);
  if (!manager?.editable) return null;
  const ref = Number(node.attrs.ref);
  const current = manager.drafts.get(ref)?.record ?? items.find((item) => item.id === ref);
  const disabled = busy || !store.canvas.view.editable;
  const choose = (id: number) => {
    if (!disabled) {
      selectNavigationMenu(store.canvas.view, String(node.attrs.id), id);
      void manager.load(id).then(
        (draft) => {
          if (draft.record.status === "draft") {
            draft.publishPending = true;
            manager.notify();
          }
        },
        () => {},
      );
    }
  };
  const create = async (classicId?: number) => {
    if (disabled) return;
    setBusy(true);
    setError("");
    try {
      const menu = await manager.create(classicId);
      setItems((previous) => [...previous.filter((item) => item.id !== menu.id), menu]);
      choose(menu.id);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : __("Actions.SavingFailed"));
    } finally {
      setBusy(false);
    }
  };
  const menus = [
    ...new Map(
      [...items, ...[...manager.drafts.values()].map((draft) => draft.record)].map((item) => [
        item.id,
        item,
      ]),
    ).values(),
  ];
  return (
    <section class="npe-shared-navigation-control">
      <DropdownMenu
        icon="more-vertical"
        label={__("Navigation.SelectMenu")}
        text={current?.title ?? __("Navigation.SelectMenu")}
        toggleProps={{ disabled }}
        groups={[
          {
            label: __("Navigation.DefaultMenuTitle"),
            items: menus.map((menu) => ({
              id: `menu:${menu.id}`,
              label: menu.title + (menu.status === "draft" ? ` (${__("Format.Draft")})` : ""),
              checked: menu.id === ref,
              radio: true,
              disabled,
              onSelect: () => choose(menu.id),
            })),
          },
          {
            label: __("Navigation.ImportClassic"),
            items: classic.map((menu) => ({
              id: `classic:${menu.id}`,
              label: menu.name,
              disabled,
              onSelect: () => void create(menu.id),
            })),
          },
          {
            items: [
              {
                id: "create",
                label: __("Navigation.CreateMenu"),
                disabled,
                onSelect: () => void create(),
              },
            ],
          },
        ]}
      />
      {(error || manager.errors.get(ref)) && <p role="alert">{error || manager.errors.get(ref)}</p>}
      <Button
        variant="link"
        href={
          Number.isSafeInteger(ref) && ref > 0
            ? `/admin/site-editor/navigation/${ref}`
            : "/admin/site-editor/navigation"
        }
      >
        {__("Navigation.ManageMenus")}
      </Button>
    </section>
  );
}
