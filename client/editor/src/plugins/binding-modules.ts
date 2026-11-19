import type { BindingEditor } from "@netpress/editor-sdk";
import type { ModuleImporter } from "./modules";

/** 只加载当前站点登记的来源模块。一次挂载期间，共用同一地址的来源只加载一次。 */
export function createBindingModules(
  urls: Readonly<Record<string, string>>,
  importer: ModuleImporter = (url) => import(/* @vite-ignore */ url),
) {
  const loaded = new Map<string, Promise<BindingEditor | null>>();
  return {
    load(name: string): Promise<BindingEditor | null> | undefined {
      const path = Object.hasOwn(urls, name) ? urls[name] : undefined;
      if (typeof path !== "string" || !path.startsWith("/")) return;
      let url: URL;
      try {
        url = new URL(path, window.location.href);
      } catch {
        return;
      }
      if (url.origin !== window.location.origin) return;
      let pending = loaded.get(url.href);
      if (!pending) {
        pending = importer(url.href)
          .then((module) => {
            const editor = (module as { default?: BindingEditor } | null)?.default;
            return typeof editor?.getValues === "function" ? editor : null;
          })
          .catch(() => null);
        loaded.set(url.href, pending);
      }
      return pending;
    },
  };
}
