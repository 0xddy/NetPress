// 从图标集的单一来源（client/npui/icons/icons.json 的线性图标）生成编辑器用的图标路径表。
// 用法：node scripts/icons.mjs（在 client/editor 下）；输出 src/ui/icons.g.ts，改了图标后重新跑并提交。
// 与 client/npui/scripts/icons.mjs 读同一个源，npui 产出 C#（Blazor 的 NpIcon），这里产出 TypeScript（画布里的 Preact / DOM）。
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const source = path.join(here, "..", "..", "npui", "icons", "icons.json");
const target = path.join(here, "..", "..", "editor-sdk", "src", "ui", "icons.g.ts");

const set = JSON.parse(fs.readFileSync(source, "utf8"));
const paths = set.stroke;
const filled = set.filled;
const dashiconsFile = path.join(here, "..", "..", "npui", "icons", "dashicons", "dashicons.json");
const dashicons = fs.existsSync(dashiconsFile) ? JSON.parse(fs.readFileSync(dashiconsFile, "utf8")) : {};
const wpIconsFile = path.join(here, "..", "..", "npui", "icons", "wp-icons", "wp-icons.json");
const wpIcons = fs.existsSync(wpIconsFile) ? JSON.parse(fs.readFileSync(wpIconsFile, "utf8")) : {};
const names = Object.keys(paths).sort();

const lines = [
    "// 由 client/editor/scripts/icons.mjs 从 client/npui/icons/icons.json 生成，不要手改。",
    "",
    "/** 规范图标集：名字 → 24 网格上的路径（描边 1.75，currentColor）。 */",
    "export const ICON_PATHS: Readonly<Record<string, string>> = {",
    ...names.map((n) => `  "${n}": ${JSON.stringify(paths[n])},`),
    "};",
    "",
    "/** 图标名。 */",
    "export type IconName = keyof typeof ICON_PATHS;",
    "",
    "/** 实心图标（20 网格、evenodd；经典编辑器工具条、后台菜单用）：名字 → 路径。 */",
    "export const FILLED_ICON_PATHS: Readonly<Record<string, string>> = {",
    ...Object.keys(filled).sort().map((n) => `  "${n}": ${JSON.stringify(filled[n])},`),
    "};",
    "",
    "/** WordPress 的 Dashicons（GPL-2.0-or-later，见 client/npui/icons/dashicons/README.md）：20 网格、nonzero 填充；有就优先用。 */",
    "export const DASHICON_PATHS: Readonly<Record<string, string>> = {",
    ...Object.keys(dashicons).sort().map((n) => `  "${n}": ${JSON.stringify(dashicons[n])},`),
    "};",
    "",
    "/** @wordpress/icons 的一个元素（path / circle / rect 与它的属性）。 */",
    "export interface WpIconPart {",
    "  readonly tag: string;",
    "  readonly attrs: Readonly<Record<string, string>>;",
    "}",
    "",
    "/** @wordpress/icons（GPL-2.0-or-later，见 client/npui/icons/wp-icons/README.md）：区块编辑器用，24 网格、currentColor 填充。 */",
    "export const WP_ICONS: Readonly<Record<string, { readonly viewBox: string; readonly children: readonly WpIconPart[] }>> = {",
    ...Object.keys(wpIcons).sort().map((n) => `  "${n}": ${JSON.stringify(wpIcons[n])},`),
    "};",
    "",
];
fs.mkdirSync(path.dirname(target), { recursive: true });
fs.writeFileSync(target, lines.join("\n"), "utf8");
console.log(`icons.g.ts：${names.length} 个图标，WordPress 图标 ${Object.keys(wpIcons).length} 个`);
