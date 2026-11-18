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
  const paragraphs = [];
  const headings = [];
  const links = [];
  const images = [];
  const template = document.createElement("template");
  const addImage = (alt, src) => images.push({ alt: typeof alt === "string" ? clean(alt) : "", src });
  const readMarkup = (value) => {
    if (!value.includes("<") && !value.includes("&")) return clean(value);
    template.innerHTML = value;
    const content = template.content;
    for (const element of content.querySelectorAll("script, style, template, iframe, [hidden]")) element.remove();
    for (const anchor of content.querySelectorAll("a[href]")) links.push(anchor.getAttribute("href"));
    for (const image of content.querySelectorAll("img")) {
      if (!(image.hasAttribute("alt") && image.getAttribute("alt") === "") && image.getAttribute("role") !== "presentation") {
        addImage(image.getAttribute("alt"), image.getAttribute("src"));
      }
    }
    for (const heading of content.querySelectorAll("h1, h2, h3, h4, h5, h6")) headings.push(clean(heading.textContent));
    for (const paragraph of content.querySelectorAll("p")) paragraphs.push(clean(paragraph.textContent));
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
      if (type === "core/image" && !attrs.isDecorative) addImage(attrs.alt, attrs.src);
      if (type === "core/button" && typeof attrs.url === "string") links.push(attrs.url);
      if (textTypes.has(type) || type.startsWith("netpress.seo-tools/")) {
        const extra = type === "core/html" ? attrs.html : type === "core/table" ? attrs.rows : attrs.items;
        const text = clean([collectValues(attrs), collectValues(extra)].join(" "));
        if (text) parts.push(text);
        if (type === "core/paragraph" && text) paragraphs.push(text);
        if (["core/heading", "core/accordion-heading"].includes(type) && text) headings.push(text);
      }
      visit(children);
    }
  };
  visit(tree?.blocks);
  return { parts, text: parts.join(" "), paragraphs, headings, links, images };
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

function normalize(text) {
  return clean(text.normalize("NFKC").toLowerCase());
}

function phraseMatches(text, phrase) {
  if (!phrase) return 0;
  const normalized = normalize(text);
  if (/\p{Script=Han}/u.test(phrase)) return normalized.split(phrase).length - 1;
  const escaped = phrase.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
  return (normalized.match(new RegExp(`(?<![\\p{L}\\p{N}])${escaped}(?![\\p{L}\\p{N}])`, "gu")) ?? []).length;
}

function quality(ok, success, issue, severity = "improvements") {
  return [ok ? "good" : severity, ok ? success : issue];
}

function label(ok, success, issue) {
  return quality(ok, success, issue, "problems");
}

function linkTypes(links, base) {
  const origin = seoUrl(base, base)?.origin;
  const have = { internal: false, external: false };
  for (const link of links) {
    if (!link.trim() || link.startsWith("#")) continue;
    try {
      const url = new URL(link, base);
      if (url.protocol !== "https:" && url.protocol !== "http:") continue;
      have[url.origin === origin ? "internal" : "external"] = true;
    } catch {
      // An incomplete link contributes neither check.
    }
  }
  return have;
}

export function seoChecks({ keyphrase, title, description, slug, body, cornerstone, base }, t) {
  const phrase = normalize(keyphrase);
  if (!phrase) return [];
  const { total, han } = units(body.text);
  const occurrences = phraseMatches(body.text, phrase);
  const minSize = han ? (cornerstone ? 800 : 300) : (cornerstone ? 700 : 300);
  const links = linkTypes(body.links, base);
  const dehyphenated = slug.replaceAll("-", " ");
  const checks = [
    label(phraseMatches(title, phrase), t("The SEO title contains your focus keyphrase."), t("Include the focus keyphrase in the SEO title.")),
    label(description, t("The search result has a meta description."), t("Write a meta description for this content.")),
    quality(description && phraseMatches(description, phrase), t("The meta description contains your keyphrase."), t("Work the focus keyphrase into the meta description.")),
    quality(phraseMatches(dehyphenated, phrase), t("The slug contains your focus keyphrase."), t("Consider using the keyphrase in the slug.")),
    label(occurrences, t("The body contains your focus keyphrase."), t("Use the focus keyphrase in your content.")),
    quality(phraseMatches(body.paragraphs[0] ?? body.parts[0] ?? "", phrase), t("The focus keyphrase appears in the introduction."), t("Introduce the focus keyphrase near the beginning.")),
    quality(total >= minSize, t("There is enough text for an initial SEO review."), t("Expand the content where readers would benefit from more detail.")),
    quality(links.internal, t("The content links to another page on this site."), t("Add an internal link where it helps readers.")),
    quality(links.external, t("The content links to an external source."), t("Link to a relevant external source when one adds context.")),
  ];
  if (occurrences > 0) checks.push(quality(occurrences * units(phrase).total / total <= (han ? 0.065 : 0.04),
    t("The keyphrase appears at a natural frequency."), t("The keyphrase repeats frequently. Review the wording for natural variation.")));
  if (body.headings.length) checks.push(quality(body.headings.some((heading) => phraseMatches(heading, phrase)),
    t("A subheading mentions the focus keyphrase."), t("Use the keyphrase in a relevant subheading if it reads naturally.")));
  if (body.images.length) {
    const alts = body.images.map(({ alt }) => normalize(alt)).filter(Boolean);
    checks.push(label(alts.length === body.images.length, t("Content images have alternative text."), t("Add alternative text to informative images.")));
    if (alts.length) checks.push(
      quality(alts.every((alt) => [...alt].length <= 200 && [...alt].length >= (units(alt).han ? 4 : 10)),
        t("Image descriptions have a useful length."), t("Review very short or very long image descriptions.")),
      quality(new Set(alts).size === alts.length, t("Image descriptions are distinct."), t("Review images that share identical alternative text.")),
      quality(alts.every((alt) => !/^(?:image of|picture of|photo of)\b|^(?:这是|这是一张|一张|图像为)/iu.test(alt)),
        t("Image descriptions avoid redundant introductions."), t("Describe the image directly, without phrases such as ‘image of’.")),
      quality(alts.every((alt) => !/^(?:(?:image|photo|picture|graphic|untitled|图像|图片|照片|未命名)\s*\d*|[^ ]+\.(?:png|jpe?g|webp|gif|svg))$/iu.test(alt)),
        t("Image descriptions avoid generic labels."), t("Replace placeholder text or filenames with a description of the image.")),
      quality(alts.every((alt) => phraseMatches(alt, phrase) < 2),
        t("Image descriptions avoid repeating the keyphrase."), t("Avoid repeating the focus keyphrase in an image description.")),
    );
  }
  return checks;
}

export function readabilityChecks(body, cornerstone, t) {
  const { han, total } = units(body.text);
  if (!total) return [];
  const sentences = body.parts.flatMap((part) => part.split(/[。！？!?]+|\.(?=\s|$)/u)).map(units).filter((part) => part.total);
  const tooLong = sentences.filter((part) => part.total > (part.han ? 48 : 24)).length;
  const limit = cornerstone ? 0.2 : 0.25;
  const checks = [quality(tooLong / sentences.length <= limit,
    t("Most sentences are a manageable length."), t("Break up some long sentences into shorter, clearer ones."))];
  if (body.paragraphs.length) checks.push(quality(body.paragraphs.every((paragraph) => units(paragraph).total <= (han ? 220 : 150)),
    t("Paragraph lengths make the content easy to scan."), t("Split long paragraphs where the main idea changes.")));
  if (total >= (han ? 360 : 300)) checks.push(quality(body.headings.length >= Math.max(1, Math.floor(total / (han ? 450 : 350))),
    t("Subheadings help organize the text."), t("Use more descriptive subheadings to organize longer sections.")));
  return checks;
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
