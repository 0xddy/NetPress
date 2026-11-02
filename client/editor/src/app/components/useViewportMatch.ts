import { useLayoutEffect, useMemo, useState } from "preact/hooks";

/** 订阅视口断点，在调整窗口时同步布局和键盘可访问范围。 */
export function useViewportMatch(query: string): boolean {
  const media = useMemo(() => window.matchMedia?.(query), [query]);
  const [matches, setMatches] = useState(media?.matches ?? false);
  useLayoutEffect(() => {
    if (!media) return;
    const changed = () => setMatches(media.matches);
    changed();
    media.addEventListener("change", changed);
    return () => media.removeEventListener("change", changed);
  }, [media]);
  return matches;
}
