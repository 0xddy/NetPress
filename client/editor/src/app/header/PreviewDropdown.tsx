/**
 * 预览下拉（照 WordPress 的 PreviewDropdown）：按钮图标跟着当前设备（桌面 / 平板 / 手机）；
 * 内容可在新标签页预览，模板可打开站点首页，独立部件使用设备画布查看。
 */
import { useViewportMatch } from "../components/useViewportMatch";
import { __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import { blockTarget } from "../../canvas/blocks";
import { openPreview, previewUrl } from "../actions";
import { DropdownMenu } from "../components/DropdownMenu";
import { useApp, usePost } from "../services";
import { useUi, type DeviceType } from "../ui";

/** 预览下拉。 */
export function PreviewDropdown() {
  const app = useApp();
  const ui = useUi(app.ui);
  const post = usePost(app.post);
  const region = app.data.region;
  const DEVICES: readonly {
    readonly id: DeviceType;
    readonly label: string;
    readonly icon: string;
    readonly info: string;
  }[] = [
    {
      id: "desktop",
      label: __("PreviewDropdown.Desktop"),
      icon: "desktop",
      info: ui.responsiveStyles ? __("PreviewDropdown.StyleAllViewports") : __("PreviewDropdown.PreviewTheDesktopViewport"),
    },
    {
      id: "tablet",
      label: __("PreviewDropdown.Tablet"),
      icon: "tablet",
      info: ui.responsiveStyles ? __("PreviewDropdown.StyleTabletOnly") : __("PreviewDropdown.PreviewTheTabletViewport"),
    },
    {
      id: "mobile",
      label: __("PreviewDropdown.Mobile"),
      icon: "mobile",
      info: ui.responsiveStyles ? __("PreviewDropdown.StyleMobileOnly") : __("PreviewDropdown.PreviewTheMobileViewport"),
    },
  ];
  const phone = useViewportMatch("(max-width: 599px)");
  const compact = useViewportMatch("(max-width: 781px)");
  if (phone) {
    if (region) return null;
    const id = post.record.id;
    return (
      <a
        class="npe-preview-link npe-c-button is-compact"
        {...(id === null ? { role: "link", tabIndex: 0 } : { href: previewUrl(id) })}
        target="np-preview"
        rel="noopener"
        aria-label={__("PreviewDropdown.PreviewOpensNewWindow")}
        onClick={(event) => {
          if (
            id !== null &&
            !app.post.isDirty() &&
            (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey)
          )
            return;
          event.preventDefault();
          openPreview(app);
        }}
        onKeyDown={(event) => {
          if (id !== null || event.key !== "Enter") return;
          event.preventDefault();
          openPreview(app);
        }}
      >
        {__("ContentEdit.Preview")}
      </a>
    );
  }
  const current = DEVICES.find((d) => d.id === ui.device) ?? DEVICES[0]!;
  const devices = DEVICES.filter(({ id }) => id === "desktop" || ui.viewportBreakpoints[id] !== undefined);
  const view = app.store.canvas.view;
  return (
    <DropdownMenu
      class="npe-preview-dropdown"
      icon={current.icon}
      label={__("PreviewDropdown.View")}
      toggleProps={{ class: ui.device !== "desktop" ? "is-responsive-editing" : undefined }}
      groups={() => [
        {
          items: devices.map((device) => ({
            id: device.id,
            label: device.label,
            info: device.info,
            radio: true,
            checked: ui.device === device.id,
            onSelect: () => {
              if (ui.device === device.id) return;
              if (ui.responsiveStyles) view.dispatch(closeHistory(view.state.tr));
              app.ui.set({ device: device.id, canvasPreviewWidth: null, zoomedOut: false });
            },
          })),
        },
        {
          items: [
            {
              id: "responsive-styles",
              label: __("PreviewDropdown.ResponsiveStyles"),
              info: __("PreviewDropdown.ResponsiveStylesDescription"),
              checked: ui.responsiveStyles,
              disabled: !view.editable,
              onSelect: () => {
                const enable = !app.ui.get().responsiveStyles;
                view.dispatch(closeHistory(view.state.tr));
                app.ui.set({
                  responsiveStyles: enable,
                  ...(enable && blockTarget(view.state)
                    ? { sidebarOpen: true, sidebarTab: "block", notesArea: null }
                    : {}),
                });
              },
            },
          ],
        },
        {
          items: !region ? [
            {
              id: "preview",
              label: __("PreviewDropdown.PreviewInNewTab"),
              icon: "external",
              onSelect: () => openPreview(app),
            },
          ] : region.templateSlug && !compact ? [
            {
              id: "view-site",
              label: __("PreviewDropdown.ViewSite"),
              ariaLabel: __("PreviewDropdown.ViewSiteOpensNewWindow"),
              icon: "external",
              href: "/",
              target: "_blank",
            },
          ] : [],
        },
      ]}
    />
  );
}
