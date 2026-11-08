/** 原生四页偏好；所有开关由现有用户范围状态源保存。 */
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { __ } from "@netpress/editor-sdk";
import { Modal } from "../components/Modal";
import { Button } from "../components/Button";
import { useViewportMatch } from "../components/useViewportMatch";
import { useApp } from "../services";
import { useUi, type UiState } from "../ui";
import { ToggleControl } from "../sidebar/controls/controls";
import "./preferences.css";

type Page = "General" | "Appearance" | "Accessibility" | "Blocks";
const PAGES: readonly Page[] = ["General", "Appearance", "Accessibility", "Blocks"];

/** 偏好设置对话框。 */
export function PreferencesModal({ onClose }: { readonly onClose: () => void }) {
  const app = useApp();
  const ui = useUi(app.ui);
  const compact = useViewportMatch("(width < 782px)");
  const [page, setPage] = useState<Page>("General");
  const [compactPageOpen, setCompactPageOpen] = useState(!compact);
  const [custom, setCustom] = useState(ui.customFieldsEnabled);
  const [search, setSearch] = useState("");
  const layout = useRef<HTMLDivElement>(null);
  const previousCompact = useRef(compact);
  const pendingFocus = useRef<Page | "back" | null>(null);
  const id = useId();
  const showPage = !compact || compactPageOpen;
  const entryId = (name: Page) => `${id}-entry-${name}`;
  const panelId = (name: Page) => `${id}-panel-${name}`;
  const backId = `${id}-back`;
  const focus = (targetId: string) => layout.current?.ownerDocument.getElementById(targetId)?.focus();
  // 断点切换前记录焦点是否在内容区，提交后仅在原控件消失时补回焦点。
  const focusedBeforeResize =
    previousCompact.current !== compact &&
    layout.current?.contains(layout.current.ownerDocument.activeElement);
  useLayoutEffect(() => {
    previousCompact.current = compact;
    const target = pendingFocus.current;
    pendingFocus.current = null;
    const owner = layout.current?.ownerDocument;
    if (target === "back") focus(compact ? backId : entryId(page));
    else if (target !== null) focus(entryId(target));
    else if (focusedBeforeResize && owner?.activeElement === owner?.body) {
      focus(compact && showPage ? backId : entryId(page));
    }
  }, [compact, page, showPage]);
  const selectPage = (name: Page) => {
    if (compact) pendingFocus.current = "back";
    else if (name !== page) pendingFocus.current = name;
    else focus(entryId(name));
    setPage(name);
    setCompactPageOpen(true);
  };
  const moveTab = (event: KeyboardEvent, name: Page) => {
    const index = PAGES.indexOf(name);
    let next: number;
    if (event.key === "ArrowUp") next = (index - 1 + PAGES.length) % PAGES.length;
    else if (event.key === "ArrowDown") next = (index + 1) % PAGES.length;
    else if (event.key === "Home") next = 0;
    else if (event.key === "End") next = PAGES.length - 1;
    else return;
    event.preventDefault();
    const nextPage = PAGES[next];
    if (nextPage) selectPage(nextPage);
  };
  const title = (name: Page) =>
    name === "General"
      ? __("Preferences.General")
      : name === "Appearance"
        ? __("Preferences.Appearance")
        : name === "Accessibility"
          ? __("Preferences.Accessibility")
          : __("Preferences.Blocks");
  const toggle = (key: keyof UiState, label: string, help?: string) => (
    <ToggleControl
      label={label}
      help={help}
      checked={Boolean(ui[key])}
      onChange={(checked) => app.ui.set({ [key]: checked })}
    />
  );
  const panel = (name: string, label: string) => (
    <ToggleControl
      key={name}
      label={label}
      checked={!ui.inactivePanels.includes(name)}
      onChange={(checked) =>
        app.ui.set({
          inactivePanels: checked
            ? ui.inactivePanels.filter((item) => item !== name)
            : [...ui.inactivePanels, name],
        })
      }
    />
  );
  const supports = app.data.type.supports;
  const definitions = [...app.store.canvas.codec.definitions.values()].filter(
    (definition) =>
      definition.supports?.inserter !== false &&
      (!search || definition.title.toLocaleLowerCase().includes(search.toLocaleLowerCase())),
  );
  return (
    <Modal title={__("Preferences.Title")} class="npe-preferences" onClose={onClose}>
      <div ref={layout} class="npe-preferences__layout">
        {(!compact || !showPage) && (
          <nav
            class="npe-preferences__nav"
            aria-label={__("Preferences.Title")}
            role={compact ? undefined : "tablist"}
            aria-orientation={compact ? undefined : "vertical"}
          >
            {PAGES.map((name) => (
              <Button
                key={name}
                id={entryId(name)}
                role={compact ? undefined : "tab"}
                aria-selected={compact ? undefined : page === name}
                aria-controls={compact ? undefined : panelId(name)}
                tabIndex={compact ? undefined : page === name ? 0 : -1}
                class={!compact && page === name ? "is-pressed" : undefined}
                onClick={() => selectPage(name)}
                onKeyDown={compact ? undefined : (event) => moveTab(event, name)}
              >
                {title(name)}
              </Button>
            ))}
          </nav>
        )}
        {!compact &&
          PAGES.filter((name) => name !== page).map((name) => (
            <div key={name} id={panelId(name)} role="tabpanel" aria-labelledby={entryId(name)} hidden />
          ))}
        {showPage && (
          <div
            class="npe-preferences__page"
            id={compact ? undefined : panelId(page)}
            role={compact ? undefined : "tabpanel"}
            aria-labelledby={compact ? undefined : entryId(page)}
            tabIndex={compact ? undefined : 0}
          >
            {compact && (
              <Button
                id={backId}
                icon="chevron-left"
                label={__("Navigation.Back")}
                onClick={() => {
                  pendingFocus.current = page;
                  setCompactPageOpen(false);
                }}
              />
            )}
            <h2>{title(page)}</h2>
            {page === "General" && (
              <>
                <section>
                  <h3>{__("Preferences.Editor")}</h3>
                  {toggle(
                    "showListViewByDefault",
                    __("Preferences.AlwaysListView"),
                    __("Preferences.AlwaysListViewHelp"),
                  )}
                  {!compact &&
                    toggle(
                      "showBlockBreadcrumbs",
                      __("Preferences.Breadcrumbs"),
                      __("Preferences.BreadcrumbsHelp"),
                    )}
                  {toggle(
                    "allowRightClickOverrides",
                    __("Preferences.RightClick"),
                    __("Preferences.RightClickHelp"),
                  )}
                  {toggle(
                    "enableChoosePatternModal",
                    __("Preferences.StarterPatterns"),
                    __("Preferences.StarterPatternsHelp"),
                  )}
                </section>
                <section>
                  <h3>{__("Preferences.DocumentSettings")}</h3>
                  <p>{__("Preferences.DocumentSettingsHelp")}</p>
                  {app.data.taxonomies.map((taxonomy) =>
                    panel(`taxonomy-panel-${taxonomy.name}`, taxonomy.label),
                  )}
                  {supports.includes("featuredImage") &&
                    panel("featured-image", __("PostSummary.FeaturedImage"))}
                  {supports.includes("excerpt") && panel("post-excerpt", __("PostSummary.Excerpt"))}
                  {supports.includes("comments") &&
                    panel("discussion-panel", __("Preferences.Discussion"))}
                </section>
                {!compact && (
                  <section>
                    <h3>{__("Preferences.Publishing")}</h3>
                    {toggle(
                      "isPublishSidebarEnabled",
                      __("Preferences.PublishChecks"),
                      __("Preferences.PublishChecksHelp"),
                    )}
                  </section>
                )}
                {supports.includes("customFields") && app.post.saveCustomFields && (
                  <section>
                    <h3>{__("Preferences.Advanced")}</h3>
                    <ToggleControl
                      label={__("CustomFields.Title")}
                      checked={custom}
                      onChange={setCustom}
                    />
                    {custom !== ui.customFieldsEnabled && (
                      <>
                        <p>{__("Preferences.ReloadHelp")}</p>
                        <Button
                          variant="secondary"
                          onClick={() => {
                            app.ui.set({ customFieldsEnabled: custom });
                            window.location.reload();
                          }}
                        >
                          {custom ? __("Preferences.ShowReload") : __("Preferences.HideReload")}
                        </Button>
                      </>
                    )}
                  </section>
                )}
              </>
            )}
            {page === "Appearance" && (
              <section>
                <p>{__("Preferences.AppearanceHelp")}</p>
                <ToggleControl
                  label={__("CommandPalette.TopToolbar")}
                  checked={ui.fixedToolbar}
                  onChange={(checked) =>
                    app.ui.set({ fixedToolbar: checked, distractionFree: false })
                  }
                />
                <ToggleControl
                  label={__("CommandPalette.DistractionFree")}
                  checked={ui.distractionFree}
                  onChange={(checked) =>
                    app.ui.set({
                      distractionFree: checked,
                      ...(checked ? { fixedToolbar: true, secondary: null } : {}),
                    })
                  }
                />
                {toggle("spotlight", __("CommandPalette.SpotlightMode"))}
                {toggle(
                  "themeStyles",
                  __("Preferences.ThemeStyles"),
                  __("Preferences.ThemeStylesHelp"),
                )}
              </section>
            )}
            {page === "Accessibility" && (
              <>
                <section>
                  <h3>{__("Preferences.Navigation")}</h3>
                  {toggle(
                    "keepCaretInsideBlock",
                    __("Preferences.ContainCaret"),
                    __("Preferences.ContainCaretHelp"),
                  )}
                </section>
                <section>
                  <h3>{__("Preferences.Interface")}</h3>
                  {toggle(
                    "showIconLabels",
                    __("Preferences.IconLabels"),
                    __("Preferences.IconLabelsHelp"),
                  )}
                </section>
              </>
            )}
            {page === "Blocks" && (
              <>
                <section>
                  <h3>{__("Preferences.Inserter")}</h3>
                  {toggle(
                    "mostUsedBlocks",
                    __("Preferences.MostUsed"),
                    __("Preferences.MostUsedHelp"),
                  )}
                </section>
                <section>
                  <h3>{__("Preferences.BlockVisibility")}</h3>
                  <p>{__("Preferences.BlockVisibilityHelp")}</p>
                  <label class="npe-preferences__search">
                    {__("Preferences.SearchBlocks")}
                    <input
                      type="search"
                      value={search}
                      onInput={(event) => setSearch(event.currentTarget.value)}
                    />
                  </label>
                  {definitions.map((definition) => (
                    <ToggleControl
                      key={definition.name}
                      label={definition.title}
                      checked={!ui.hiddenBlockTypes.includes(definition.name)}
                      onChange={(checked) =>
                        app.ui.set({
                          hiddenBlockTypes: checked
                            ? ui.hiddenBlockTypes.filter((name) => name !== definition.name)
                            : [...ui.hiddenBlockTypes, definition.name],
                        })
                      }
                    />
                  ))}
                  {!definitions.length && <p>{__("Preferences.NoBlocks")}</p>}
                </section>
              </>
            )}
          </div>
        )}
      </div>
    </Modal>
  );
}
