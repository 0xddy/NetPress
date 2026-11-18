/** 服务端警告保留原编号与格式参数；只拆分已冻结的转换器消息结构。 */
export function translateServerMessage(message, translate) {
  if (typeof message !== "string") return String(message ?? "");
  const direct = translate(message);
  if (direct !== message) return direct;
  const compatibility = /^Redirect (-?\d+) \((.*)\): (.+)\. The complete rule is preserved in the NetPress extension\.$/.exec(message);
  if (compatibility) {
    const reasons = compatibility[3].split("; ").map(reason => translate(reason)).join("; ");
    return translate("Redirect {0} ({1}): {2}. The complete rule is preserved in the NetPress extension.", compatibility[1], compatibility[2], reasons);
  }
  const header = /^Response header ([^:]+): (.+)$/.exec(message);
  if (header) return translate("Response header {0}: {1}", header[1], translate(header[2]));
  const entry = /^(Redirect|Group|Log|CSV row|Apache line|_redirects line|logs row|errors_404 row|errors404 row) (-?\d+)(?:: (.+)| must be an object\.)$/.exec(message);
  if (!entry) return direct;
  const [, kind, number, detail] = entry;
  const labels = {
    Redirect: () => translate("Redirect {0}", number),
    Group: () => translate("Group {0}", number),
    Log: () => translate("Log {0}", number),
    "CSV row": () => translate("CSV row {0}", number),
    "Apache line": () => translate("Apache line {0}", number),
    "_redirects line": () => translate("_redirects line {0}", number),
    "logs row": () => translate("Redirect log row {0}", number),
    "errors_404 row": () => translate("404 log row {0}", number),
    "errors404 row": () => translate("404 log row {0}", number),
  };
  const label = labels[kind]();
  if (!detail) return translate("{0} must be an object.", label);
  const skipped = /^skipped because (.+)\.$/.exec(detail);
  if (skipped) {
    const format = /^(apache|nginx|redirects) cannot faithfully represent its action, condition, query, flags, or pattern; use JSON$/.exec(skipped[1]);
    const reason = format ? translate("{0} cannot faithfully represent its action, condition, query, flags, or pattern; use JSON", format[1]) : translate(skipped[1]);
    return translate("{0}: skipped because {1}.", label, reason);
  }
  const translatedDetail = translate(detail);
  if (translatedDetail !== detail) return translate("{0}: {1}", label, translatedDetail);
  // 严格导入校验复用同一原因，但没有“已跳过”前缀。
  if (detail.endsWith(".")) return translate("{0}: {1}.", label, translate(detail.slice(0, -1)));
  return translate("{0}: {1}", label, detail);
}
