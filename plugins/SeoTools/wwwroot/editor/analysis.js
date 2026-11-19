const wordPattern = /[\p{L}\p{N}]+(?:['’][\p{L}\p{N}]+)*/gu;
const hanPattern = /\p{Script=Han}/gu;
const englishSentenceSegmenter = typeof Intl.Segmenter === "function" ? new Intl.Segmenter("en", { granularity: "sentence" }) : null;
const englishFunctionWords = new Set([
  "and", "are", "because", "but", "can", "could", "from", "have", "is", "of", "should", "that", "the", "their", "these", "this",
  "those", "was", "were", "what", "when", "which", "will", "with", "would", "you", "your",
]);
const textAttributes = ["text", "content", "title", "summary", "citation", "caption", "description", "label"];
const textTypes = new Set(["core/paragraph", "core/heading", "core/list-item", "core/preformatted", "core/verse", "core/quote", "core/pullquote", "core/details", "core/button", "core/html", "core/table", "core/accordion-heading", "core/image", "core/video", "core/audio"]);

export function units(text) {
  const han = text.match(hanPattern)?.length ?? 0;
  const words = text.replace(hanPattern, " ").match(wordPattern)?.length ?? 0;
  return { han, words, total: han + words };
}

function estimateSyllables(word) {
  const letters = word.normalize("NFKD").replace(/[^a-z]/gu, "");
  let syllables = letters.match(/[aeiouy]+/gu)?.length ?? 0;
  if (syllables > 1 && /(?:[^aeiouytd]ed|e)$/u.test(letters) && !/[^aeiouy]le$/u.test(letters)) syllables--;
  return Math.max(1, syllables);
}

/** Approximate English Flesch reading ease using a vowel-group syllable estimate. */
export function fleschReadingEase(body, siteLocale) {
  if (!englishSentenceSegmenter || !/^en(?:[-_]|$)/iu.test(siteLocale ?? "") || /(?!\p{Script_Extensions=Latin})\p{L}/u.test(body.text)) return null;
  const words = body.text.toLowerCase().match(/\p{L}+(?:['’]\p{L}+)*/gu) ?? [];
  if (words.length <= 10) return null;

  // Require more than Latin script to avoid assigning English scores to other languages.
  const markers = words.filter((word) => englishFunctionWords.has(word));
  if (new Set(markers).size < 2 || markers.length / words.length < 0.12) return null;

  let sentences = 0;
  for (const part of body.parts) {
    for (const { segment } of englishSentenceSegmenter.segment(part)) {
      if (/\p{L}/u.test(segment)) sentences++;
    }
  }
  if (sentences === 0) return null;

  const syllables = words.reduce((count, word) => count + estimateSyllables(word), 0);
  const score = 206.835 - 1.015 * words.length / sentences - 84.6 * syllables / words.length;
  return Math.round(Math.max(0, Math.min(100, score)));
}

function clean(text) {
  return text.replace(/\s+/gu, " ").trim();
}

/** Extract authored copy in document order without loading preview markup or media. */
export function inspectBody(tree, document) {
  const parts = [];
  const template = document.createElement("template");
  const readMarkup = (value) => {
    if (!value.includes("<") && !value.includes("&")) return clean(value);
    template.innerHTML = value;
    const content = template.content;
    for (const element of content.querySelectorAll("script, style, template, iframe, [hidden]")) element.remove();
    for (const element of content.querySelectorAll("br, p, li, h1, h2, h3, h4, h5, h6, td, th, div")) element.after(" ");
    return clean(content.textContent);
  };
  const collectValues = (value) => {
    if (typeof value === "string") return readMarkup(value);
    if (Array.isArray(value)) return clean(value.map(collectValues).join(" "));
    if (!value || typeof value !== "object") return "";
    return clean(textAttributes.map((key) => collectValues(value[key])).join(" "));
  };
  const visit = (blocks) => {
    for (const { type, attrs = {}, visibility, children } of blocks ?? []) {
      if (visibility === false) continue;
      if (textTypes.has(type) || type.startsWith("netpress.seo-tools/")) {
        const extra = type === "core/html" ? attrs.html : type === "core/table" ? attrs.rows : attrs.items;
        const text = clean([collectValues(attrs), collectValues(extra)].join(" "));
        if (text) parts.push(text);
      }
      visit(children);
    }
  };
  visit(tree?.blocks);
  return { parts, text: parts.join(" ") };
}

/** The same URL forms accepted for SEO overrides. Return a normalized preview target. */
export function seoUrl(raw, base) {
  const value = raw.trim();
  if (!value || /[\p{Cc}\\]/u.test(value) || value.startsWith("//")) return null;
  if (!value.startsWith("/") && !/^https?:\/\/[^/?#\s]+/iu.test(value)) return null;
  try {
    const url = new URL(value.startsWith("/") ? `${base.replace(/\/$/u, "")}${value}` : value);
    return url.hostname && !url.username && !url.password ? url : null;
  } catch {
    return null;
  }
}

export const assessmentLevels = ["good", "ok", "bad", "unscored"];
export const imageCheckCodes = ["alt-length", "alt-duplicate", "alt-redundant", "alt-description", "alt-stuffing"];

export function assessmentLevelLabel(level, t) {
  switch (level) {
    case "good": return t("Good");
    case "ok": return t("Needs improvement");
    case "bad": return t("Poor");
    default: return t("Not scored");
  }
}

export function imageCheckLabel(code, t) {
  switch (code) {
    case "alt-length": return t("Alt text length");
    case "alt-duplicate": return t("Duplicate alt text");
    case "alt-redundant": return t("Redundant phrase");
    case "alt-description": return t("Non-descriptive alt text");
    case "alt-stuffing": return t("Keyphrase stuffing");
    default: return code;
  }
}

/** Present server checks in the editor without using their display strings as identifiers. */
export function assessmentCheckMessage({ code, score }, t) {
  const good = score === 9;
  switch (code) {
    case "seo-title-length": return good ? t("The title has a suitable length.") : t("Use a title between 1 and 60 characters.");
    case "seo-description-length": return good ? t("The meta description has a suitable length.") : t("Write a meta description between 80 and 160 characters.");
    case "seo-text-length": return good ? t("There is enough text for an initial SEO review.") : t("Expand the content where readers would benefit from more detail.");
    case "seo-links": return good ? t("The content contains a link.") : t("Add a relevant link where it helps readers.");
    case "seo-title-keyphrase": return good ? t("The SEO title contains your focus keyphrase.") : t("Include the focus keyphrase in the SEO title.");
    case "seo-description-keyphrase": return good ? t("The meta description contains your keyphrase.") : t("Work the focus keyphrase into the meta description.");
    case "seo-slug-keyphrase": return good ? t("The slug contains your focus keyphrase.") : t("Consider using the keyphrase in the slug.");
    case "seo-introduction-keyphrase": return good ? t("The focus keyphrase appears in the introduction.") : t("Introduce the focus keyphrase near the beginning.");
    case "seo-keyphrase-density":
      if (good) return t("The keyphrase appears at a natural frequency.");
      return score === 3 ? t("Use the focus keyphrase in your content.") : t("The keyphrase repeats frequently. Review the wording for natural variation.");
    case "read-sentence-length": return good ? t("Most sentences are a manageable length.") : t("Break up some long sentences into shorter, clearer ones.");
    case "read-paragraph-length": return good ? t("Paragraph lengths make the content easy to scan.") : t("Split long paragraphs where the main idea changes.");
    case "read-subheadings": return good ? t("Subheadings help organize the text.") : t("Use more descriptive subheadings to organize longer sections.");
    case "alt-length": return good ? t("Image descriptions have a useful length.") : t("Review very short or very long image descriptions.");
    case "alt-duplicate": return good ? t("Image descriptions are distinct.") : t("Review images that share identical alternative text.");
    case "alt-redundant": return good ? t("Image descriptions avoid redundant introductions.") : t("Describe the image directly, without phrases such as ‘image of’.");
    case "alt-description": return good ? t("Image descriptions avoid generic labels.") : t("Replace placeholder text or filenames with a description of the image.");
    case "alt-stuffing": return good ? t("Image descriptions avoid repeating the keyphrase.") : t("Avoid repeating the focus keyphrase in an image description.");
    default: return code;
  }
}

export function inclusiveChecks(text, locale, t) {
  if (!text.trim()) return [];
  const rules = /^zh\b/i.test(locale) || units(text).han > 0 ? [
    [/正常人/u, t("Consider using a specific term for the group you mean, such as ‘people without a disability’.")],
    [/聋哑人/u, t("Use the community’s preferred term, such as ‘deaf people’, when appropriate.")],
  ] : [
    [/\bmankind\b/iu, t("Consider ‘humanity’ when referring to people in general.")],
    [/\b(guys|ladies and gentlemen)\b/iu, t("Consider addressing a mixed audience as ‘everyone’ or ‘folks’.")],
    [/\b(wheelchair[- ]bound|confined to a wheelchair)\b/iu, t("Consider ‘wheelchair user’ when describing how someone gets around.")],
  ];
  const findings = rules.filter(([pattern]) => pattern.test(text));
  return findings.length ? findings.map(([, message]) => ["improvements", message]) : [["good", t("No wording from the current checks was flagged.")]];
}
