import { createLocalizer } from "@netpress/editor-sdk";

const { __: t } = createLocalizer("netpress.seo-tools");
const assessments = new WeakMap();

function draft(state) {
  const { fields } = state;
  return {
    id: state.id ?? 0, type: state.type, title: state.title ?? "", slug: state.slug ?? "",
    seoTitle: fields.seo_title ?? "", description: fields.seo_description ?? "",
    keyphrase: fields.seo_focus_keyphrase ?? "", cornerstone: fields.seo_cornerstone === true,
    body: state.persistedBody ?? state.body, featuredMediaId: state.featuredMediaId,
    featuredImageUrl: state.featuredImageUrl ?? null, featuredImageAlt: state.featuredImageAlt ?? null,
    excerpt: state.excerpt, template: state.template,
  };
}

function createAssessment(doc) {
  const view = doc.defaultView;
  const listeners = new Set();
  let outcome = { phase: "loading" };
  let previousBody;
  let previousKey;
  let bodyJson;
  let timer = null;
  let request = null;

  function emit(next) {
    outcome = next;
    for (const listener of listeners) listener(outcome);
  }

  function cancel() {
    if (timer !== null) view.clearTimeout(timer);
    timer = null;
    request?.abort();
    request = null;
  }

  async function evaluate(body) {
    const current = new view.AbortController();
    request = current;
    try {
      const csrf = doc.querySelector('meta[name="np-csrf"]');
      if (!csrf?.content || !csrf.dataset.header) {
        emit({ phase: "error", error: t("The security token is missing. Reload the page and try again.") });
        return;
      }
      const response = await view.fetch("/api/netpress.seo-tools/v1/assessment", {
        method: "POST", mode: "same-origin", credentials: "same-origin", cache: "no-store", signal: current.signal,
        headers: { Accept: "application/json", "Content-Type": "application/json", [csrf.dataset.header]: csrf.content },
        body,
      });
      if (!response.ok) {
        const problem = await response.json().catch(() => null);
        if (request === current) emit({ phase: "error", error: t(problem?.detail || problem?.title || "The analysis could not be loaded.") });
        return;
      }
      const result = await response.json();
      if (request === current) emit({ phase: "ready", result });
    } catch {
      if (request === current) emit({ phase: "error", error: t("The analysis could not be loaded.") });
    } finally {
      if (request === current) request = null;
    }
  }

  return {
    listen(listener) {
      listeners.add(listener);
      listener(outcome);
      return () => {
        listeners.delete(listener);
        if (listeners.size === 0 && (timer !== null || request !== null)) {
          cancel();
          previousKey = undefined;
        }
      };
    },
    update(state, reason) {
      const input = draft(state);
      const { body, ...fields } = input;
      if (body !== previousBody) {
        previousBody = body;
        bodyJson = JSON.stringify(body);
      }
      const key = JSON.stringify([state.version, state.mediaRevision, fields, bodyJson]);
      if (key === previousKey && (!reason || reason === "return" && (timer !== null || request !== null))) return;
      previousKey = key;
      cancel();
      emit({ phase: "loading" });
      const payload = JSON.stringify(input);
      if (reason === "retry") void evaluate(payload);
      else timer = view.setTimeout(() => {
        timer = null;
        void evaluate(payload);
      }, 350);
    },
  };
}

/** Both editor surfaces observe the same draft request. Each editor window has a separate session. */
export function watchAssessment(el, ctx, listener) {
  const doc = el.ownerDocument;
  const view = doc.defaultView;
  const session = ctx.session ?? ctx;
  let assessment = assessments.get(session);
  if (!assessment) {
    assessment = createAssessment(doc);
    assessments.set(session, assessment);
  }
  const update = () => assessment.update(ctx.get());
  const refresh = () => {
    if (doc.visibilityState === "visible") assessment.update(ctx.get(), "return");
  };
  update();
  const unlisten = assessment.listen(listener);
  const unsubscribe = ctx.subscribe(update);
  doc.addEventListener("visibilitychange", refresh);
  view.addEventListener("focus", refresh);
  return {
    retry: () => assessment.update(ctx.get(), "retry"),
    stop() {
      unsubscribe();
      unlisten();
      doc.removeEventListener("visibilitychange", refresh);
      view.removeEventListener("focus", refresh);
    },
  };
}
