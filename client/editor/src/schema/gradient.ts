/** 与服务端 BlockGradient 接受相同的 WordPress 渐变语法。 */
export interface GradientValue {
  type: "linear" | "radial";
  angle: number;
  stops: { color: string; position: number }[];
}

const gradient =
  /^(?:linear-gradient\((-?\d{1,3}(?:\.\d+)?)deg, *|radial-gradient\((?:circle, *)?)([^\r\n]+)\)$/;
const stop =
  /^(#(?:[\da-fA-F]{3,4}|[\da-fA-F]{6}|[\da-fA-F]{8})|rgba?\( *\d{1,3} *, *\d{1,3} *, *\d{1,3}(?: *, *(?:0?\.\d+|[01](?:\.0+)?))? *\)) +(\d{1,3}(?:\.\d+)?)%$/;

export function parseGradient(value: unknown): GradientValue | null {
  if (typeof value !== "string" || value.length > 4096 || value !== value.trim()) return null;
  const match = gradient.exec(value);
  if (!match) return null;
  const parts = match[2]!.split(/, *(?![^()]*\))/);
  if (parts.length < 2 || parts.length > 32) return null;
  const stops: GradientValue["stops"] = [];
  let previous = 0;
  for (const part of parts) {
    const parsed = stop.exec(part);
    if (!parsed) return null;
    const position = Number(parsed[2]);
    if (position < previous || position > 100) return null;
    stops.push({ color: parsed[1]!, position });
    previous = position;
  }
  return {
    type: match[1] === undefined ? "radial" : "linear",
    angle: Number(match[1] ?? 135),
    stops,
  };
}

export function formatGradient(value: GradientValue): string {
  const prefix =
    value.type === "linear" ? `linear-gradient(${value.angle}deg,` : "radial-gradient(";
  return prefix + value.stops.map(({ color, position }) => `${color} ${position}%`).join(",") + ")";
}

/** WordPress 编辑色标后以 rgb/rgba 写入。保留八位十六进制的透明度，不经调色器的百分比取整。 */
export function gradientStopColor(color: string): string {
  if (!color.startsWith("#"))
    return color.replaceAll(" ", "").replace(/^rgba\((\d+,\d+,\d+),1(?:\.0+)?\)$/, "rgb($1)");
  let hex = color.slice(1);
  if (hex.length <= 4) hex = [...hex].map((digit) => digit + digit).join("");
  const channels = hex.match(/../g)!.map((pair) => Number.parseInt(pair, 16));
  const rgb = channels.slice(0, 3).join(",");
  const alpha = channels[3] ?? 255;
  return alpha === 255 ? `rgb(${rgb})` : `rgba(${rgb},${Number((alpha / 255).toFixed(3))})`;
}
