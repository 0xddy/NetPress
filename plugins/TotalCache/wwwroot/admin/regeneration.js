import { ApiError } from "@netpress/editor-sdk";
import { button, failure, feedback, node, settingsUrl, t } from "./shared.js";

function assertQueue(value, statuses) {
  if (!value || !Array.isArray(value.items) || !Number.isSafeInteger(value.total) || value.total < 0 ||
      !Number.isSafeInteger(value.page) || value.page < 1 || !Number.isSafeInteger(value.pageSize) || value.pageSize < 1 ||
      typeof value.canConfigure !== "boolean" || typeof value.regenerationEnabled !== "boolean" ||
      typeof value.regenerationAvailable !== "boolean" || value.items.some((job) =>
        !Number.isSafeInteger(job?.id) || job.id < 1 || typeof job.path !== "string" || !Object.hasOwn(statuses, job.status) ||
        typeof job.runAt !== "string" || !Number.isFinite(Date.parse(job.runAt)) || !Number.isSafeInteger(job.attempts) ||
        job.attempts < 0 || typeof job.current !== "boolean" || typeof job.refreshFailed !== "boolean")) {
    throw new ApiError(t("The server returned an invalid regeneration queue."), 0);
  }
  return value;
}

export function regenerationPanel({ request, signal, locale, onAccess }) {
  const statuses = {
    pending: t("Queued"), running: t("Running"), succeeded: t("Finished"), failed: t("Waiting to retry"), dead: t("Failed"),
  };
  const format = new Intl.DateTimeFormat(locale, { dateStyle: "medium", timeStyle: "short" });
  const numbers = new Intl.NumberFormat(locale);
  const card = node("section", "np-card");
  const head = node("div", "np-card__head");
  const state = node("span", "np-badge");
  head.append(node("h2", "np-card__title", t("Page regeneration queue")), state);
  const body = node("div", "np-card__body total-cache-regeneration-body");
  const reason = node("div");
  const loadStatus = node("div");
  loadStatus.setAttribute("aria-live", "polite");
  const jobs = node("ul", "total-cache-regeneration-jobs");
  const empty = node("p", "np-help", t("There are no page regeneration jobs."));
  const pagination = node("div", "total-cache-group-actions");
  const previous = button(t("Previous page"));
  const next = button(t("Next page"));
  const pageNumber = node("span", "np-help");
  pageNumber.setAttribute("aria-live", "polite");
  pagination.append(previous, pageNumber, next);
  body.append(reason, loadStatus, jobs, empty, pagination);

  const footer = node("div", "np-card__foot total-cache-preload");
  const refresh = button(t("Refresh queue"));
  refresh.id = "tc-regeneration-refresh";
  const process = button(t("Run queued jobs now"), true);
  process.id = "tc-regeneration-process";
  const clear = button(t("Clear regeneration jobs"));
  clear.id = "tc-regeneration-clear";
  const actionStatus = node("div");
  actionStatus.setAttribute("aria-live", "polite");
  const help = node("p", "np-help", t("Each action handles up to 100 jobs. Running jobs continue when the queue is cleared."));
  help.id = "tc-regeneration-action-help";
  for (const control of [process, clear]) control.setAttribute("aria-describedby", help.id);
  body.append(help);
  footer.append(refresh, process, clear, actionStatus);
  card.append(head, body, footer);
  let current = null;
  let pending = false;

  function syncControls() {
    card.setAttribute("aria-busy", String(pending));
    refresh.disabled = pending;
    process.disabled = pending || !current?.canConfigure || !current.regenerationEnabled || !current.regenerationAvailable || !current.total;
    clear.disabled = pending || !current?.canConfigure || !current.total;
    previous.disabled = pending || !current || current.page <= 1;
    next.disabled = pending || !current || current.page * current.pageSize >= current.total;
    pagination.hidden = !current || current.total <= current.pageSize;
    empty.hidden = !current || current.items.length !== 0;
    help.hidden = !current?.canConfigure;
  }

  function render(queue) {
    current = queue;
    onAccess(queue.canConfigure);
    const active = queue.regenerationEnabled && queue.regenerationAvailable;
    state.textContent = !queue.regenerationAvailable ? t("Unavailable") : active ? t("Enabled") : t("Disabled");
    state.className = active ? "np-badge np-badge--success" : "np-badge";
    reason.replaceChildren();
    if (!active) {
      const settings = node("a", "np-btn", t("General settings"));
      settings.href = settingsUrl;
      settings.dataset.enhanceNav = "false";
      feedback(reason, !queue.regenerationAvailable
        ? t("A trusted site origin must be configured in the deployment to regenerate pages.")
        : t("Enable page caching and regeneration to run queued jobs."), "info", undefined, settings);
    }
    jobs.replaceChildren(...queue.items.map((job) => {
      const item = node("li", "total-cache-regeneration-job");
      const route = node("code", "", job.path);
      const badge = node("span", job.status === "succeeded" ? "np-badge np-badge--success" : "np-badge",
        !job.current && (job.status === "pending" || job.status === "failed") ? t("Inactive configuration") : statuses[job.status]);
      const scheduled = node("time", "", format.format(new Date(job.runAt)));
      scheduled.dateTime = job.runAt;
      const detail = node("div", "np-help total-cache-regeneration-job__detail");
      detail.append(scheduled, node("span", "", job.attempts === 1 ? t("{0} attempt", numbers.format(job.attempts))
        : t("{0} attempts", numbers.format(job.attempts))));
      item.append(route, badge, detail);
      if (job.refreshFailed) {
        item.append(node("p", "np-help total-cache-regeneration-job__detail",
          t("The page refresh failed. Check the configured site origin and cache storage.")));
      }
      return item;
    }));
    pageNumber.textContent = t("Page {0} of {1}", numbers.format(queue.page), numbers.format(Math.max(1, Math.ceil(queue.total / queue.pageSize))));
  }

  async function load(page) {
    try {
      let queue = assertQueue(await request(`/regeneration/jobs?page=${page}`), statuses);
      const lastPage = Math.max(1, Math.ceil(queue.total / queue.pageSize));
      if (!signal.aborted && queue.page > lastPage) {
        queue = assertQueue(await request(`/regeneration/jobs?page=${lastPage}`), statuses);
      }
      if (!signal.aborted) {
        render(queue);
        loadStatus.replaceChildren();
      }
    } catch (error) {
      if (!signal.aborted) failure(loadStatus, t("The regeneration queue could not be loaded."), error);
    }
  }

  async function change(action, page = current?.page ?? 1) {
    if (pending || signal.aborted) return;
    pending = true;
    syncControls();
    actionStatus.replaceChildren();
    try {
      if (action !== "load") {
        const started = action === "process";
        try {
          const result = await request(started ? "/regeneration/process" : "/regeneration/jobs", started ? "POST" : "DELETE");
          if (signal.aborted) return;
          if (!Number.isSafeInteger(result?.count) || result.count < 0) {
            throw new ApiError(t("The server returned an invalid regeneration queue."), 0);
          }
          const count = numbers.format(result.count);
          const message = started ? t("Jobs moved forward for processing ({0})", count) : t("Jobs cleared ({0})", count);
          feedback(actionStatus, message, "success");
        } catch (error) {
          if (signal.aborted) return;
          failure(actionStatus, started ? t("The regeneration jobs could not be moved forward.")
            : t("The regeneration jobs could not be cleared."), error, undefined,
          error.status === 409 ? t("Page caching or the trusted site origin is unavailable. Check the current settings.") : undefined);
        }
      }
      await load(page);
    } finally {
      pending = false;
      if (!signal.aborted) syncControls();
    }
  }

  refresh.addEventListener("click", () => void change("load"), { signal });
  previous.addEventListener("click", () => void change("load", current.page - 1), { signal });
  next.addEventListener("click", () => void change("load", current.page + 1), { signal });
  process.addEventListener("click", () => void change("process"), { signal });
  clear.addEventListener("click", () => void change("clear"), { signal });
  syncControls();
  void change("load");
  return card;
}
