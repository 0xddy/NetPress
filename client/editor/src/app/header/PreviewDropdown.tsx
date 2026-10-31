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
  readonly info: string;
}[] = [
  { id: "desktop", label: "桌面端", icon: "desktop", info: "预览桌面设备视口。" },
  { id: "tablet", label: "平板电脑", icon: "tablet", info: "预览平板电脑视口。" },
  { id: "mobile", label: "移动端", icon: "mobile", info: "预览移动设备视口。" },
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
      label="查看"
      toggleProps={{ class: ui.device !== "desktop" ? "is-responsive-editing" : undefined }}
      groups={() => [
        {
          items: DEVICES.map((device) => ({
            id: device.id,
            label: device.label,
            info: device.info,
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
