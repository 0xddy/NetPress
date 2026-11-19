import { createLocalizer } from "@netpress/editor-sdk";
import { assessmentLevelLabel, inclusiveChecks, inspectBody } from "./analysis.js";
import { watchAssessment } from "./assessment-request.js";

const { __: t } = createLocalizer("netpress.seo-tools");
const tones = { good: "good", ok: "improvements", bad: "problems", unscored: "pending" };

export default function mount(el, ctx) {
  const doc = el.ownerDocument;
  const { features, rule, recentDefaultTitles, recentDefaultDescriptions } = ctx.data;
  const root = doc.createElement("div");
  root.className = "npseo-panel npseo-publish";
  const results = doc.createElement("div");
  results.className = "npseo-publish__results";
  results.setAttribute("aria-live", "polite");
  const summary = doc.createElement("p");
  const list = doc.createElement("dl");
  const hint = doc.createElement("p");
  hint.className = "np-help";
  results.append(summary, list, hint);
  const retry = doc.createElement("button");
  retry.type = "button";
  retry.className = "np-btn np-btn--sm";
  retry.textContent = t("Retry");
  retry.hidden = true;
  const open = doc.createElement("button");
  open.type = "button";
  open.className = "np-btn np-btn--sm";
  open.textContent = t("Open SEO settings for this content");
  open.addEventListener("click", () => ctx.openDocumentPanel());
  root.append(results, retry, open);
  el.append(root);

  function row([label, level, message]) {
    const item = doc.createElement("div");
    const name = doc.createElement("dt");
    name.textContent = label;
    const value = doc.createElement("dd");
    value.dataset.tone = tones[level];
    value.className = "npseo-status";
    value.textContent = message ?? assessmentLevelLabel(level, t);
    item.append(name, value);
    return item;
  }

  function render({ phase, result, error }) {
    results.setAttribute("aria-busy", String(phase === "loading"));
    retry.hidden = phase !== "error";
    if (phase !== "ready") {
      summary.textContent = error ?? t("Loading…");
      list.replaceChildren();
      hint.textContent = "";
      return;
    }

    const state = ctx.get();
    const { fields } = state;
    const checks = [];
    if (features.seoAnalysis) {
      checks.push([t("Focus keyphrase"), fields.seo_focus_keyphrase?.trim() ? "good" : "bad",
        fields.seo_focus_keyphrase?.trim() ? t("Set") : t("Missing")]);
      checks.push([t("SEO analysis"), result.seoLevel]);
      if (result.images.length) {
        const worst = Math.min(...result.images.map(({ score }) => score));
        checks.push([t("Image alt text"), worst < 6 ? "bad" : worst < 9 ? "ok" : "good"]);
      }
    }
    if (features.readability) checks.push([t("Readability"), result.readabilityLevel]);
    if (features.inclusiveLanguage) {
      const body = inspectBody(state.body, doc);
      const issues = inclusiveChecks(`${state.title ?? ""} ${body.text}`, ctx.locale, t);
      if (issues.length) checks.push([t("Inclusive language"), issues.some(([tone]) => tone !== "good") ? "ok" : "good"]);
    }
    const title = fields.seo_title?.trim();
    const description = fields.seo_description?.trim();
    const defaultTitle = features.seoAnalysis && recentDefaultTitles && (!title || title === rule.title.trim());
    const defaultDescription = features.seoAnalysis && recentDefaultDescriptions && (!description || description === rule.description.trim());
    summary.textContent = checks.every(([, level]) => level === "good") && !defaultTitle && !defaultDescription
      ? t("Your SEO checks look good.")
      : t("Review the suggestions before publishing.");
    list.replaceChildren(...checks.map(row));
    hint.textContent = defaultTitle && defaultDescription ? t("This content and your recent posts use the default SEO title and description.")
      : defaultTitle ? t("This content and your recent posts use the default SEO title.")
      : defaultDescription ? t("This content and your recent posts use the default meta description.") : "";
  }

  const subscription = watchAssessment(el, ctx, render);
  retry.addEventListener("click", subscription.retry);
  return () => {
    subscription.stop();
    root.remove();
  };
}
