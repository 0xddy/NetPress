type Rule = (n: number) => number;

const rules = new Map<string, Rule>();
const precedence: Record<string, number> = {
  "||": 1,
  "&&": 2,
  "==": 3,
  "!=": 3,
  "<": 4,
  "<=": 4,
  ">": 4,
  ">=": 4,
  "+": 5,
  "-": 5,
  "*": 6,
  "/": 6,
  "%": 6,
};

/** 解释 gettext 的整数表达式，不执行翻译文件提供的 JavaScript。 */
function compile(expression: string): Rule {
  const tokens = expression.match(/\d+|n|\|\||&&|==|!=|<=|>=|[!<>+*/%?:()-]|\S/g) ?? [];
  let position = 0;
  const take = (token: string) => tokens[position] === token && ++position > 0;
  const expect = (token: string) => {
    if (!take(token)) throw new Error("Invalid plural expression");
  };
  const atom = (): Rule => {
    if (take("!")) {
      const value = atom();
      return (n) => Number(!value(n));
    }
    if (take("-")) {
      const value = atom();
      return (n) => -value(n);
    }
    if (take("+")) return atom();
    if (take("(")) {
      const value = conditional();
      expect(")");
      return value;
    }
    const token = tokens[position++];
    if (token === "n") return (n) => n;
    if (token && /^\d+$/.test(token)) return () => Number(token);
    throw new Error("Invalid plural expression");
  };
  const binary = (minimum: number): Rule => {
    let left = atom();
    while ((precedence[tokens[position] ?? ""] ?? 0) >= minimum) {
      const operator = tokens[position++]!;
      const right = binary(precedence[operator]! + 1);
      const previous = left;
      left = (n) => {
        const a = previous(n);
        if (operator === "||") return Number(a !== 0 || right(n) !== 0);
        if (operator === "&&") return Number(a !== 0 && right(n) !== 0);
        const b = right(n);
        switch (operator) {
          case "==":
            return Number(a === b);
          case "!=":
            return Number(a !== b);
          case "<":
            return Number(a < b);
          case "<=":
            return Number(a <= b);
          case ">":
            return Number(a > b);
          case ">=":
            return Number(a >= b);
          case "+":
            return a + b;
          case "-":
            return a - b;
          case "*":
            return a * b;
          case "/":
            return b === 0 ? 0 : Math.trunc(a / b);
          case "%":
            return b === 0 ? 0 : a % b;
          default:
            throw new Error("Invalid plural operator");
        }
      };
    }
    return left;
  };
  const conditional = (): Rule => {
    const condition = binary(1);
    if (!take("?")) return condition;
    const yes = conditional();
    expect(":");
    const no = conditional();
    return (n) => (condition(n) !== 0 ? yes(n) : no(n));
  };
  const rule = conditional();
  if (position !== tokens.length) throw new Error("Invalid plural expression");
  return rule;
}

export function pluralIndex(expression: string, count: number, forms: number): number {
  let rule = rules.get(expression);
  if (!rule) {
    rule = compile(expression);
    rules.set(expression, rule);
  }
  return Math.max(0, Math.min(forms - 1, rule(Math.abs(Math.trunc(count)))));
}
