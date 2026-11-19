import { copyFile } from "node:fs/promises";
import { argv } from "node:process";

// 两个开发包都带仓库许可证。编辑器 SDK 另含 WordPress 图标表及其来源说明。
const pkg = argv[2];
if (!["editor-sdk", "i18n"].includes(pkg)) throw new Error("未知的开发包");
const dist = new URL(`../${pkg}/dist/`, import.meta.url);
await copyFile(new URL("../../LICENSE", import.meta.url), new URL("LICENSE", dist));
if (pkg === "editor-sdk") {
    await copyFile(
        new URL("../npui/icons/wp-icons/README.md", import.meta.url),
        new URL("WORDPRESS-ICONS.md", dist),
    );
    await copyFile(
        new URL("../npui/icons/wp-icons/COPYING", import.meta.url),
        new URL("COPYING-WORDPRESS-ICONS", dist),
    );
}
