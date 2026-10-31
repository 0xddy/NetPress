/**
 * 预览下拉（照 WordPress 的 PreviewDropdown）：按钮图标跟着当前设备（桌面 / 平板 / 手机）；
 * 菜单第一组选画布宽度（单选，打勾），第二组「在新标签页中预览 ↗」（先存后看）。
 */
import { openPreview } from "../actions";
import { DropdownMenu } from "../components/DropdownMenu";
import { useApp } from "../services";
import { useUi, type DeviceType } from "../ui";

const DEVICES: readonly {
  readonly id: DeviceType;
  readonly label: string;
  readonly icon: string;
}[] = [
  { id: "desktop", label: "桌面", icon: "desktop" },
  { id: "tablet", label: "平板", icon: "tablet" },
  { id: "mobile", label: "手机", icon: "mobile" },
];

/** 预览下拉。 */
export function PreviewDropdown() {
  const app = useApp();
  const ui = useUi(app.ui);
  const current = DEVICES.find((d) => d.id === ui.device) ?? DEVICES[0]!;
  return (
    <DropdownMenu
      class="npe-preview-dropdown"
      icon={current.icon}
      label="视图"
      toggleProps={{ class: ui.device !== "desktop" ? "is-responsive-editing" : undefined }}
      groups={() => [
        {
          items: DEVICES.map((device) => ({
            id: device.id,
            label: device.label,
            radio: true,
            checked: ui.device === device.id,
            onSelect: () => app.ui.set({ device: device.id }),
          })),
        },
        {
          items: [
            {
              id: "preview",
              label: "在新标签页中预览",
              icon: "external",
              onSelect: () => openPreview(app),
            },
          ],
        },
      ]}
    />
  );
}
