// 从设计规范的图标组件（docs/prototype/ui/_src/canvas-components/Icon.dc.html，单一来源）生成编辑器用的图标路径表。
// 用法：node scripts/icons.mjs（在 client/editor 下）；输出 src/ui/icons.g.ts，改了图标后重新跑并提交。
// 与 client/npui/scripts/icons.mjs 读同一个源，npui 产出 C#（Blazor 的 NpIcon），这里产出 TypeScript（画布里的 Preact / DOM）。
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const repo = path.resolve(here, "..", "..", "..");
const source = path.join(
    repo,
    "docs",
    "prototype",
    "ui",
    "_src",
    "canvas-components",
    "Icon.dc.html",
);
const target = path.join(here, "..", "..", "editor-sdk", "src", "ui", "icons.g.ts");

const html = fs.readFileSync(source, "utf8");
const match = html.match(/<script type="text\/x-dc" data-dc-script[^>]*>([\s\S]*?)<\/script>/);
if (!match) throw new Error("Icon.dc.html 里没有组件脚本");
const Component = new Function("DCLogic", match[1] + "\nreturn Component;")(class {});
const paths = Component.paths();
const names = Object.keys(paths).sort();

const lines = [
    "// 由 client/editor/scripts/icons.mjs 从 docs/prototype/ui/_src/canvas-components/Icon.dc.html 生成，不要手改。",
    "",
    "/** 规范图标集：名字 → 24 网格上的路径（描边 1.75，currentColor）。 */",
    "export const ICON_PATHS: Readonly<Record<string, string>> = {",
    ...names.map((n) => `  "${n}": ${JSON.stringify(paths[n])},`),
    "};",
    "",
    "/** 图标名。 */",
    "export type IconName = keyof typeof ICON_PATHS;",
    "",
];
fs.mkdirSync(path.dirname(target), { recursive: true });
fs.writeFileSync(target, lines.join("\n"), "utf8");
console.log(`icons.g.ts：${names.length} 个图标`);
