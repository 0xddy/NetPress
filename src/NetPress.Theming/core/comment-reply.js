// 渐进增强：只有找到可用的同一内容表单时，才接管原来的回复链接。
(() => {
  const runtime = Symbol.for("netpress.comment-reply");
  if (window[runtime]) return;
  window[runtime] = true;

  const scopeSelector = ".wp-block-comments, .comments";
  const formSelector = "[data-np-reply-form]";
  const cancelSelector = "[data-np-reply-cancel]";
  const active = new WeakMap();

  const isLocalLink = (link) => {
    const target = link.target || document.querySelector("base[target]")?.target;
    if (link.hasAttribute("download") || (target && target.toLowerCase() !== "_self")) return false;
    try {
      const url = new URL(link.href);
      return (url.protocol === "http:" || url.protocol === "https:") && url.origin === window.location.origin;
    } catch {
      return false;
    }
  };

  const findForm = (root, selector, target) => {
    let first;
    for (const wrapper of root.querySelectorAll(selector)) {
      if (wrapper.contains(target) || wrapper.closest("[hidden], [inert]")) continue;
      if (root !== document && wrapper.closest(scopeSelector) !== root) continue;
      const form = wrapper.querySelector("form");
      const body = form?.querySelector('textarea[name="body"]');
      const heading = wrapper.querySelector("[data-np-reply-heading][data-default-title]");
      const cancel = wrapper.querySelector(cancelSelector);
      const cancelLink = cancel?.querySelector("a[href]");
      const parent = form?.querySelector('input[name="parentId"]');
      if (!body || body.form !== form || body.matches(":disabled") || body.closest("[hidden], [inert]") ||
          !heading || !cancelLink || (parent && (parent.type !== "hidden" || parent.form !== form))) continue;
      const parts = { wrapper, form, body, heading, cancel, cancelLink, parent };
      if (active.has(wrapper)) return parts;
      // 直接进入带 replytocom 的页面时，让服务端链接负责切换和取消。
      if (parent) continue;
      first ??= parts;
    }
    return first;
  };

  document.addEventListener("click", (event) => {
    if (event.defaultPrevented || !event.cancelable || event.button !== 0 ||
        event.altKey || event.ctrlKey || event.metaKey || event.shiftKey || !(event.target instanceof Element)) return;
    const link = event.target.closest("a[href]");
    if (!link || !link.matches(`[data-np-reply-link], ${cancelSelector} a`) || !isLocalLink(link)) return;

    if (link.closest(cancelSelector)) {
      const wrapper = link.closest(formSelector);
      const state = active.get(wrapper);
      if (!state || state.cancelLink !== link || !state.home.isConnected) return;
      state.home.replaceWith(wrapper);
      state.heading.textContent = state.heading.dataset.defaultTitle;
      state.parent.remove();
      state.cancel.hidden = true;
      active.delete(wrapper);
      event.preventDefault();
      if (state.link.isConnected) state.link.focus();
      return;
    }

    const { npReplyLink: id, npReplyContent: contentId, npReplyTitle: title } = link.dataset;
    const isId = (value) => /^[1-9][0-9]*$/.test(value);
    if (!isId(id) || !isId(contentId) || !title) return;
    // 评论区可以重复渲染同一评论；以链接所在的列表项为准。
    const target = link.closest(`li[id="comment-${id}"]`);
    if (!target || target.parentElement?.closest("form")) return;
    const scope = link.closest(scopeSelector);
    const selector = `[data-np-reply-form="${contentId}"]`;
    const parts = (scope && findForm(scope, selector, target)) || findForm(document, selector, target);
    if (!parts) return;

    const { wrapper, form, body, heading, cancel, cancelLink } = parts;
    const previous = active.get(wrapper);
    if (previous && !previous.home.isConnected) return;
    const home = previous?.home || document.createComment("评论表单原位置");
    if (!previous) wrapper.before(home);

    // 复用表单节点来保留草稿和身份字段；无法聚焦时还原，保留 href 回退。
    const previousParent = wrapper.parentNode;
    const previousNext = wrapper.nextSibling;
    if (target.nextSibling !== wrapper) target.after(wrapper);
    body.focus();
    if (document.activeElement !== body) {
      previousParent.insertBefore(wrapper, previousNext);
      if (!previous) home.remove();
      return;
    }

    const parent = parts.parent || document.createElement("input");
    if (!parts.parent) {
      parent.type = "hidden";
      parent.name = "parentId";
      form.append(parent);
    }
    parent.value = id;
    heading.textContent = title;
    cancel.hidden = false;
    active.set(wrapper, { home, heading, cancel, cancelLink, parent, link });
    event.preventDefault();
  });

  // 缓存命中的匿名评论表单按需同源拉取防伪令牌并写入服务端配置的隐藏字段（cookie 由服务端响应下发）。
  const lazySelector = "input[data-np-csrf-lazy]";
  const inFlightTokens = new Map();
  const pendingSubmits = new WeakSet();

  const applyLazyToken = (endpoint, token) => {
    for (const input of document.querySelectorAll(lazySelector)) {
      if (input.dataset.npCsrfLazy === endpoint) input.value = token;
    }
  };

  const loadLazyToken = (endpoint) => {
    let promise = inFlightTokens.get(endpoint);
    if (!promise) {
      promise = fetch(endpoint, {
        credentials: "same-origin",
        headers: { Accept: "application/json" },
      })
        .then((response) => {
          if (!response.ok) throw new Error("csrf");
          return response.json();
        })
        .then((data) => {
          const token = typeof data?.token === "string" ? data.token : "";
          if (!token) throw new Error("csrf");
          applyLazyToken(endpoint, token);
          return token;
        })
        .catch((error) => {
          inFlightTokens.delete(endpoint);
          throw error;
        });
      inFlightTokens.set(endpoint, promise);
    }
    return promise;
  };

  const primeForm = (target) => {
    if (!(target instanceof Element)) return;
    const form = target.closest("form");
    const input = form?.querySelector(lazySelector);
    if (!input || input.value) return;
    const endpoint = input.dataset.npCsrfLazy;
    if (endpoint) loadLazyToken(endpoint).catch(() => {});
  };

  document.addEventListener("focusin", (event) => primeForm(event.target));
  document.addEventListener("pointerdown", (event) => primeForm(event.target));
  document.addEventListener("submit", (event) => {
    if (event.defaultPrevented || !(event.target instanceof HTMLFormElement)) return;
    const form = event.target;
    const input = form.querySelector(lazySelector);
    if (!input || input.value) return;
    const endpoint = input.dataset.npCsrfLazy;
    if (!endpoint) return;
    event.preventDefault();
    if (pendingSubmits.has(form)) return;
    pendingSubmits.add(form);
    loadLazyToken(endpoint)
      .then(() => {
        pendingSubmits.delete(form);
        if (form.isConnected && input.value) HTMLFormElement.prototype.submit.call(form);
      })
      .catch(() => {
        pendingSubmits.delete(form);
      });
  });
})();
