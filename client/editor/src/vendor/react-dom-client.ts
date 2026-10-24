// 共享依赖的再导出：由 vendor 构建产出到 wwwroot/editor/vendor/，后台 import map 指向它
export { createRoot, hydrateRoot } from "preact/compat/client";
