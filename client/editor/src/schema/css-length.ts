/** 与 SDK BlockCss.Length 对齐的安全长度语法；不读取 DOM，不请求资源。 */
const units = new Set(
  (
    "% px em rem ex rex ch rch cap rcap ic ric lh rlh " +
    "vw vh vi vb vmin vmax svw svh svi svb svmin svmax " +
    "lvw lvh lvi lvb lvmin lvmax dvw dvh dvi dvb dvmin dvmax " +
    "cm mm q in pt pc cqw cqh cqi cqb cqmin cqmax"
  ).split(" "),
);
const numberPattern = /^[+-]?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?/;
const space = (c: string) => /^[ \t\r\n\f]$/.test(c);
const letter = (c: string) => /^[a-z]$/i.test(c);
type Value = { power: number | null; number: number | null };

/** 非负字面长度、auto 或有长度量纲的计算表达式；变量名和作者单位不改写。 */
export function cssLength(raw: string): string | null {
  if (raw.length > 512) return null;
  const source = raw.trim();
  if (/^auto$/i.test(source)) return "auto";
  if (!source) return null;
  let position = 0;
  let depth = 0;
  const skip = () => {
    while (space(source[position] ?? "")) position++;
  };
  const take = (c: string) => {
    skip();
    if (source[position] !== c) return false;
    position++;
    return true;
  };
  const sum = (): Value | null => {
    let value = product();
    if (!value) return null;
    while (true) {
      const beforeSpace = position;
      skip();
      const operation = source[position];
      if (operation !== "+" && operation !== "-") return value;
      const afterSign = ++position;
      skip();
      if (beforeSpace === afterSign - 1 || afterSign === position) return null;
      const right = product();
      if (!right || (value.power !== null && right.power !== null && value.power !== right.power))
        return null;
      const number: number | null =
        value.number !== null && right.number !== null
          ? operation === "+"
            ? value.number + right.number
            : value.number - right.number
          : null;
      if (number !== null && !Number.isFinite(number)) return null;
      value = { power: value.power ?? right.power, number };
    }
  };
  const product = (): Value | null => {
    let value = atom();
    if (!value) return null;
    while (true) {
      const beforeSpace = position;
      skip();
      const operation = source[position];
      if (operation !== "*" && operation !== "/") {
        position = beforeSpace;
        return value;
      }
      position++;
      const right = atom();
      if (!right || (operation === "/" && right.number === 0)) return null;
      const power: number | null =
        value.power !== null && right.power !== null
          ? operation === "*"
            ? value.power + right.power
            : value.power - right.power
          : null;
      const number: number | null =
        value.number !== null && right.number !== null
          ? operation === "*"
            ? value.number * right.number
            : value.number / right.number
          : null;
      if ((power !== null && Math.abs(power) > 16) || (number !== null && !Number.isFinite(number)))
        return null;
      value = { power, number };
    }
  };
  const atom = (): Value | null => {
    skip();
    if (position === source.length) return null;
    const match = numberPattern.exec(source.slice(position));
    if (match) {
      const number = Number(match[0]);
      if (!Number.isFinite(number)) return null;
      position += match[0].length;
      const start = position;
      while (letter(source[position] ?? "") || source[position] === "%") position++;
      return position === start
        ? { power: 0, number }
        : units.has(source.slice(start, position).toLowerCase())
          ? { power: 1, number: null }
          : null;
    }
    if (depth >= 16) return null;
    depth++;
    try {
      if (take("(")) {
        const value = sum();
        return value && take(")") ? value : null;
      }
      let start = position;
      while (letter(source[position] ?? "")) position++;
      const fn = source.slice(start, position).toLowerCase();
      if (source[position++] !== "(") return null;
      if (fn === "var") {
        skip();
        start = position;
        while (/^[a-z0-9_-]$/i.test(source[position] ?? "")) position++;
        if (position - start < 3 || !source.slice(start, position).startsWith("--")) return null;
        if (take(",")) {
          skip();
          if (/^auto/i.test(source.slice(position))) position += 4;
          else if (!atom()) return null;
        }
        return take(")") ? { power: null, number: null } : null;
      }
      if (!["calc", "min", "max", "clamp"].includes(fn)) return null;
      let value = sum();
      if (!value) return null;
      let count = 1;
      while (take(",")) {
        const next = sum();
        if (
          fn === "calc" ||
          !next ||
          (value.power !== null && next.power !== null && value.power !== next.power)
        )
          return null;
        value = { power: value.power ?? next.power, number: null };
        count++;
      }
      return (fn !== "clamp" || count === 3) && take(")") ? value : null;
    } finally {
      depth--;
    }
  };
  const literal = /^[0-9.+-]/.test(source);
  if (!literal && !letter(source[0]!)) return null;
  const value = atom();
  skip();
  return value &&
    position === source.length &&
    (value.power === null || value.power === 1 || (literal && value.number === 0)) &&
    (!literal || !source.startsWith("-"))
    ? source
    : null;
}

/** 数字控件只拆单个字面长度；计算表达式保持原文，编辑该轴时从 px 起步。 */
export function cssLengthInput(value: string | null): { value: string; unit: string } {
  if (value && cssLength(value)) {
    const match = numberPattern.exec(value);
    if (match)
      return { value: String(Number(match[0])), unit: value.slice(match[0].length) || "px" };
  }
  return { value: "", unit: "px" };
}
