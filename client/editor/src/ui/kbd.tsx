/**
 * 快捷键的显示：空格分开的键名各画一个 np-kbd；Mac 上 Ctrl 显示为 ⌘、Alt 显示为 ⌥（E7）。
 */
const MAC = typeof navigator !== "undefined" && /Mac|iPhone|iPad/.test(navigator.platform);

/** 把键名换成当前平台的写法。 */
export function keyLabel(key: string): string {
  if (!MAC) return key;
  switch (key) {
    case "Ctrl":
      return "⌘";
    case "Alt":
      return "⌥";
    default:
      return key;
  }
}

/** 一组键帽。 */
export function Kbd({ keys }: { readonly keys: string }) {
  return (
    <span class="npe-kbd">
      {keys.split(" ").map((key, i) => (
        <kbd class="np-kbd" key={i}>
          {keyLabel(key)}
        </kbd>
      ))}
    </span>
  );
}
