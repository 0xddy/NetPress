import { ListView } from "../list-view/ListView";
/** 导航项目的 WordPress 设置：文本、链接选择、新窗口、描述和链接关系。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useContext, useLayoutEffect, useRef, useState } from "preact/hooks";
import { Popover } from "../app/components/Popover";
import { Button } from "../app/components/Button";
import { RelatedEditorContext, relatedEditorUrl } from "../app/related-editor";
import { ToggleGroupControl } from "../app/sidebar/controls/controls";
import { bindingsOf } from "../bindings/service";
import { normalizeHref } from "../canvas/marks";
import { useContentSearch } from "../content-search";
import type { EditorStore } from "../ui/store";
import { FieldFrame, RichTextControl, TextControl, ToggleControl } from "./controls";
import { Box } from "./supports";
import { useNavigationDestination } from "./navigation-destination";
import { navigationLabel, navigationSettingsCommand } from "./navigation-settings";
import "./NavigationSettingsPanel.css";
import { LayoutPanel } from "./layout/LayoutPanel";
import { SharedNavigationControl } from "./SharedNavigationControl";
import { NavigationOverlayControl } from "./NavigationOverlayControl";
import { layoutRecord } from "./layout/group-layout";
import { navigationSubmenuVisibility } from "../canvas/navigation-menu";

export function NavigationSettingsPanel({
  store,
  node,
  prefix,
  sidebar,
  announce = () => {},
  contentOnly = false,
}: {
  readonly contentOnly?: boolean;
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
  readonly sidebar: boolean;
  readonly announce?: (text: string) => void;
}) {
  const anchor = useRef<HTMLButtonElement>(null);
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState("");
  const [bad, setBad] = useState(false);
  const [active, setActive] = useState(-1);
  const hits = useContentSearch(store.context, editing ? draft.trim() : "");
  const bindings = bindingsOf(node);
  const disabled = !store.canvas.view.editable;
  const home = node.type.name === "core_home_link";
  const canEditUrl = !home && !bindings.url;
  useLayoutEffect(() => {
    if (!canEditUrl || disabled) setEditing(false);
  }, [canEditUrl, disabled]);
  const url = typeof node.attrs.url === "string" ? node.attrs.url : "";
  const safeURL = normalizeHref(url);
  const isParent = node.type.name === "core_navigation";
  const inOverlay = store.canvas.plugins?.host.contentType === "navigation-overlay";
  const vertical = layoutRecord(node.attrs.layout).orientation === "vertical";
  const submenuVisibility = navigationSubmenuVisibility(node.attrs);
  const submenuBound = !!bindings.openSubmenusOnClick || !!bindings.submenuVisibility;
  const hasSubmenus = node.content.content.some((child) =>
    child.type.name === "core_navigation_submenu" || child.type.name === "core_page_list");
  const openRelatedEditor = useContext(RelatedEditorContext);
  const { kind, targetId, entityType } = node.attrs;
  const type = typeof entityType === "string" ? entityType.trim() : "";
  const isContentLink = node.type.name === "core_navigation_link" || node.type.name === "core_navigation_submenu";
  const canResolveContent = openRelatedEditor && isContentLink && canEditUrl && safeURL &&
    kind === "post-type" && type && typeof targetId === "number" && Number.isSafeInteger(targetId) && targetId > 0;
  const destinationQuery = home
    ? ""
    : canResolveContent
      ? `?${new URLSearchParams({ type, id: String(targetId) })}`
      : undefined;
  const destination = useNavigationDestination(store.context, destinationQuery);
  const editURL = openRelatedEditor && relatedEditorUrl(destination?.editUrl);
  const viewURL = home ? normalizeHref(destination?.viewUrl ?? "") : canEditUrl && safeURL;
  const change = (patch: Readonly<Record<string, unknown>>, label?: string) => {
    const { view } = store.canvas;
    if (view.editable)
      navigationSettingsCommand(String(node.attrs.id), patch, label)(view.state, view.dispatch);
  };
  const submenuPatch = (visibility: string) => ({
    submenuVisibility: visibility,
    openSubmenusOnClick: null,
    ...(!bindings.showSubmenuIcon && (visibility !== "hover" || submenuVisibility === "always")
      ? { showSubmenuIcon: visibility !== "always" }
      : {}),
  });
  const close = () => {
    setEditing(false);
    anchor.current?.focus();
  };
  const apply = (hit?: (typeof hits)[number]) => {
    const href = normalizeHref(hit?.url ?? draft);
    if (!href) {
      setBad(true);
      return;
    }
    // 公共搜索接口包含 id；旧搜索提供者没有 id 时仍可作为自定义链接使用。
    const id =
      hit && "id" in hit && typeof hit.id === "number" && Number.isSafeInteger(hit.id) && hit.id > 0
        ? hit.id
        : null;
    change({
      url: href,
      kind: id ? "post-type" : "custom",
      entityType: id ? hit?.type : null,
      targetId: id,
    });
    close();
  };
  const settings = (
    <Box title={__("Navigation.Settings")} sidebar={sidebar}>
      {isParent ? (
        <TextControl
          id={`${prefix}-ariaLabel`}
          label={__("MenuItemRows.NavigationLabel")}
          value={String(node.attrs.ariaLabel ?? "")}
          disabled={disabled || !!bindings.ariaLabel}
          onChange={(ariaLabel) => change({ ariaLabel })}
        />
      ) : (
        <>
          <TextControl
            id={`${prefix}-label`}
            label={__("Elements.Text")}
            value={navigationLabel(store.canvas.view.state.schema, node)}
            placeholder={home ? __("ThemeDesign.Home") : undefined}
            disabled={disabled || !!bindings.label}
            onChange={(label) => change({}, label)}
          />
          {canEditUrl && (
            <FieldFrame id={`${prefix}-link`} label={__("Navigation.LinkTo")}>
              <button
                ref={anchor}
                id={`${prefix}-link`}
                type="button"
                class="npe-navigation-link"
                disabled={disabled}
                aria-haspopup="dialog"
                aria-expanded={editing}
                onClick={() => {
                  setDraft(url);
                  setBad(false);
                  setActive(-1);
                  setEditing(true);
                }}
              >
                <span class="npe-navigation-link__content">
                  <strong>{url || __("WpLinkPopover.SearchOrTypeURL")}</strong>
                  {url && (
                    <>
                      <span>{url}</span>
                      <small>
                        {node.attrs.kind === "post-type"
                          ? String(node.attrs.entityType ?? "")
                          : __("Navigation.ExternalLink")}
                      </small>
                    </>
                  )}
                </span>
                <WpIcon name="chevron-down" size={24} />
              </button>
            </FieldFrame>
          )}
          {editing && canEditUrl && !disabled && (
            <Popover
              anchor={anchor.current}
              onClose={close}
              placement="bottom-start"
              label={__("Navigation.LinkTo")}
              role="dialog"
              class="npe-navigation-search"
            >
              <form
                onSubmit={(event) => {
                  event.preventDefault();
                  apply(hits[active]);
                }}
              >
                <FieldFrame id={`${prefix}-url`} label={__("Linkoptions.URL")}>
                  <input
                    id={`${prefix}-url`}
                    class="np-input np-input--sm"
                    type="text"
                    autoFocus
                    placeholder={__("WpLinkPopover.SearchOrTypeURL")}
                    value={draft}
                    autoComplete="off"
                    role="combobox"
                    aria-autocomplete="list"
                    aria-expanded={hits.length > 0}
                    aria-controls={hits.length > 0 ? `${prefix}-suggestions` : undefined}
                    aria-activedescendant={
                      hits[active] ? `${prefix}-suggestion-${active}` : undefined
                    }
                    aria-invalid={bad ? "true" : undefined}
                    onInput={(event) => {
                      setDraft(event.currentTarget.value);
                      setBad(false);
                      setActive(-1);
                    }}
                    onKeyDown={(event) => {
                      if (event.isComposing) return;
                      if ((event.key === "ArrowDown" || event.key === "ArrowUp") && hits.length) {
                        event.preventDefault();
                        const next = active + (event.key === "ArrowDown" ? 1 : -1);
                        setActive(next < 0 ? hits.length - 1 : next % hits.length);
                      } else if (event.key === "Enter") {
                        event.preventDefault();
                        event.stopPropagation();
                        apply(hits[active]);
                      }
                    }}
                  />
                </FieldFrame>
                {bad && (
                  <p role="alert" class="np-help">
                    {__("WpLinkPopover.ThisIsNotAValidURL")}
                  </p>
                )}
                {hits.length > 0 && (
                  <div
                    id={`${prefix}-suggestions`}
                    role="listbox"
                    aria-label={__("WpLinkPopover.SiteContent")}
                  >
                    {hits.map((hit, index) => (
                      <button
                        type="button"
                        key={hit.url}
                        role="option"
                        id={`${prefix}-suggestion-${index}`}
                        aria-selected={active === index}
                        class="npe-navigation-search__hit"
                        tabIndex={-1}
                        onMouseDown={(event) => event.preventDefault()}
                        onMouseEnter={() => setActive(index)}
                        onClick={() => apply(hit)}
                      >
                        <strong>{hit.title}</strong>
                        <span>{hit.url}</span>
                      </button>
                    ))}
                  </div>
                )}
                <Button variant="primary" onClick={() => apply(hits[active])}>
                  {__("Linktoolbar.Apply")}
                </Button>
                {url && (
                  <Button
                    onClick={() => {
                      change({ url: "", kind: "custom", targetId: null, entityType: null });
                      close();
                    }}
                  >
                    {__("WpLinkPopover.Unlink")}
                  </Button>
                )}
              </form>
            </Popover>
          )}
          <ToggleControl
            id={`${prefix}-opensInNewTab`}
            label={__("ImageLink.OpenInNewWindow")}
            value={node.attrs.opensInNewTab === true}
            disabled={disabled || !!bindings.opensInNewTab}
            onChange={(opensInNewTab) => change({ opensInNewTab })}
          />
          {(editURL || viewURL) && (
            <div class="npe-navigation-destination-actions">
              {openRelatedEditor && editURL && (
                <Button variant="secondary" class="npe-navigation-edit"
                  onClick={(event) => openRelatedEditor(editURL, event.currentTarget)}>
                  {__("Common.Edit")}
                </Button>
              )}
              {viewURL && (
                <Button variant="secondary" class="npe-navigation-view" href={viewURL} target="_blank">
                  {__("Navigation.View")}
                  <WpIcon name="external" size={16} />
                </Button>
              )}
            </div>
          )}
          {home ? <RichTextControl
            id={`${prefix}-description`}
            label={__("MenuEditor.Description")}
            value={String(node.attrs.description ?? "")}
            disabled={disabled || !!bindings.description}
            onChange={(description) => change({ description })}
          /> : <TextControl
            id={`${prefix}-description`}
            label={__("MenuEditor.Description")}
            value={String(node.attrs.description ?? "")}
            multiline
            help={__("Navigation.DescriptionHelp")}
            disabled={disabled || !!bindings.description}
            onChange={(description) => change({ description })}
          />}
          {!home && <TextControl
            id={`${prefix}-rel`}
            label={__("Navigation.Relation")}
            value={String(node.attrs.rel ?? "")}
            help={__("Navigation.RelationHelp")}
            disabled={disabled || !!bindings.rel}
            onChange={(rel) => change({ rel })}
          />}
        </>
      )}
    </Box>
  );
  return (
    <>
      {!contentOnly && isParent && <SharedNavigationControl store={store} node={node} />}
      {isParent && typeof node.attrs.id === "string" && node.attrs.id && <ListView store={store} rootId={node.attrs.id} announce={announce} />}
      {!contentOnly && isParent && <LayoutPanel definition={store.canvas.codec.definitions.get("core/navigation")!}
        node={node} prefix={prefix} disabled={disabled} onChange={(patch) => {
          const horizontal = "layout" in patch && layoutRecord(patch.layout).orientation !== "vertical";
          change(horizontal && submenuVisibility === "always" && !submenuBound
            ? { ...patch, ...submenuPatch("hover") } : patch);
        }} announce={announce} />}
      {!contentOnly && isParent && hasSubmenus && <Box title={__("Navigation.Submenus")} sidebar={sidebar}>
        <fieldset class="npe-navigation-submenus" disabled={disabled || submenuBound}>
          <ToggleGroupControl
            label={__("Navigation.SubmenuVisibility")}
            hideLabel={false}
            isBlock
            value={!vertical && submenuVisibility === "always" ? "hover" : submenuVisibility}
            options={[
              { value: "hover", label: __("Navigation.SubmenuHover") },
              { value: "click", label: __("Navigation.SubmenuClick") },
              ...(vertical ? [{ value: "always", label: __("Navigation.OverlayAlways") }] : []),
            ]}
            onChange={(visibility) => {
              if (!disabled && !submenuBound && visibility !== submenuVisibility) change(submenuPatch(visibility));
            }}
          />
        </fieldset>
        <ToggleControl id={`${prefix}-showSubmenuIcon`} label={__("Navigation.ShowSubmenuIcon")}
          value={node.attrs.showSubmenuIcon !== false}
          disabled={disabled || !!bindings.showSubmenuIcon || submenuVisibility !== "hover"}
          onChange={(showSubmenuIcon) => change({ showSubmenuIcon })} />
        {submenuVisibility === "hover" && node.attrs.showSubmenuIcon === false &&
          <p class="np-help" role="status">{__("Navigation.SubmenuAccessibilityWarning")}</p>}
      </Box>}
      {!contentOnly && isParent && !inOverlay && (
        <Box title={__("Navigation.Overlay")} sidebar={sidebar}>
          <fieldset class="npe-navigation-overlay" disabled={disabled || !!bindings.overlayMenu}>
            <ToggleGroupControl
              label={__("Navigation.OverlayVisibility")}
              hideLabel={false}
              isBlock
              value={String(node.attrs.overlayMenu ?? "mobile")}
              options={[
                { value: "never", label: __("Navigation.OverlayNever") },
                { value: "mobile", label: __("Navigation.OverlayMobile") },
                { value: "always", label: __("Navigation.OverlayAlways") },
              ]}
              onChange={(overlayMenu) => {
                if (!disabled && !bindings.overlayMenu && overlayMenu !== node.attrs.overlayMenu)
                  change({ overlayMenu });
              }}
            />
            <p class="np-help">{__("Navigation.OverlayHelp")}</p>
          </fieldset>
          {node.attrs.overlayMenu !== "never" && <NavigationOverlayControl value={node.attrs.overlay}
            disabled={disabled || !!bindings.overlay} onChange={(overlay) => change({ overlay })} />}
        </Box>
      )}
      {(!isParent || !contentOnly) && settings}
    </>
  );
}
