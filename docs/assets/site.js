// NetPress 文档站：侧栏、本页目录、翻页、代码着色。导航只在这里维护一份。
(function () {
  "use strict";

  const NAV = [
    { group: "开始", items: [
      { href: "index.html", num: "", title: "总览与阅读路线" },
    ]},
    { group: "一、WordPress 拆解", items: [
      { href: "wordpress/01-architecture.html", num: "01", title: "总体架构与请求生命周期" },
      { href: "wordpress/02-content-model.html", num: "02", title: "数据与内容模型" },
      { href: "wordpress/03-hooks.html", num: "03", title: "钩子系统" },
      { href: "wordpress/04-plugins.html", num: "04", title: "插件系统" },
      { href: "wordpress/05-themes.html", num: "05", title: "主题系统" },
      { href: "wordpress/06-blocks.html", num: "06", title: "区块编辑器" },
      { href: "wordpress/07-subsystems.html", num: "07", title: "其他子系统" },
      { href: "wordpress/08-freedom.html", num: "08", title: "自由度从哪来，代价是什么" },
      { href: "wordpress/09-dotnet-prior-art.html", num: "09", title: ".NET 同类项目借鉴" },
    ]},
    { group: "二、.NET 方案设计", items: [
      { href: "design/10-principles.html", num: "10", title: "设计原则与概念映射" },
      { href: "design/11-tech-stack.html", num: "11", title: "技术选型" },
      { href: "design/12-foundation.html", num: "12", title: "项目基座" },
      { href: "design/13-kernel.html", num: "13", title: "核心骨架" },
      { href: "design/14-hooks.html", num: "14", title: "钩子系统设计" },
      { href: "design/15-plugins.html", num: "15", title: "插件系统设计" },
      { href: "design/16-themes.html", num: "16", title: "主题系统设计" },
      { href: "design/17-content-data.html", num: "17", title: "内容模型与数据层" },
      { href: "design/18-blocks-editor.html", num: "18", title: "区块与编辑器" },
      { href: "design/19-admin-api.html", num: "19", title: "后台、API 与权限" },
      { href: "design/20-crosscutting.html", num: "20", title: "横切关注点" },
      { href: "design/21-object-cache.html", num: "21", title: "对象缓存" },
      { href: "design/21-errors.html", num: "21", title: "异常与错误处理" },
    ]},
    { group: "三、实施", items: [
      { href: "plan/30-roadmap.html", num: "30", title: "分步路线图" },
      { href: "plan/31-decisions.html", num: "31", title: "决策记录与待定项" },
      { href: "plan/32-progress.html", num: "32", title: "实施日志" },
      { href: "plan/33-collaboration.html", num: "33", title: "协作范式：主管与执行者" },
      { href: "plan/34-admin-ui-brief.html", num: "34", title: "后台界面设计：需求与注意事项" },
      { href: "plan/35-admin-pages-spec.html", num: "35", title: "后台页面规范：功能、字段与交互" },
      { href: "plan/36-np-ui.html", num: "36", title: "NP/UI 后台组件库规划" },
      { href: "plan/37-admin-phase6.html", num: "37", title: "阶段 6 管理后台：实施计划" },
      { href: "plan/38-block-editor-phase7.html", num: "38", title: "阶段 7 区块编辑器：实施计划" },
      { href: "plan/39-admin-wp.html", num: "39", title: "后台照 WordPress 7.1 复刻" },
      { href: "plan/40-admin-wp-interactions.html", num: "40", title: "后台交互照 WordPress 逐页复刻" },
      { href: "plan/41-core-gaps.html", num: "41", title: "核心功能补齐：盘点、排序与六周划分" },
      { href: "plan/42-ecosystem-phase8.html", num: "42", title: "阶段 8 生态与开放：盘点、排序与八周划分" },
      { href: "plan/43-block-editor-wp.html", num: "43", title: "照 WordPress 重做区块编辑器：研究与方案" },
      { href: "plan/44-beta-operations.html", num: "44", title: "公测准备与运维操作" },
      { href: "plan/45-editor-issue-audit.html", num: "45", title: "块编辑器全量巡检与问题台账" },
      { href: "plan/46-page-parity-audit.html", num: "46", title: "后台侧边导航逐页对照" },
      { href: "plan/47-twentytwentyfive.html", num: "47", title: "Twenty Twenty-Five 默认主题移植" },
      { href: "plan/total-cache-port.html", num: "", title: "Total Cache 独立插件开发计划" },
      { href: "plan/total-cache-reference.html", num: "", title: "Total Cache 2.11.0 参考站核对" },
    ]},
    { group: "四、指南", items: [
      { href: "guide/writing-a-block.html", num: "", title: "怎么写一个区块" },
    ]},
    { group: "五、参考", items: [
      { href: "reference/hooks.html", num: "", title: "钩子参考" },
      { href: "reference/registries.html", num: "", title: "注册表参考" },
      { href: "reference/liquid.html", num: "", title: "Liquid 参考" },
      { href: "reference/blocks.html", num: "", title: "区块参考" },
    ]},
  ];

  const body = document.body;
  const root = body.dataset.root || "";
  const current = body.dataset.page || "index.html";
  const flat = NAV.flatMap(g => g.items.map(i => ({ ...i, group: g.group })));
  const idx = flat.findIndex(i => i.href === current);

  // ---------- 主题（浅 / 深 / 跟随系统） ----------
  const THEME_KEY = "netpress-docs-theme";
  function readTheme() { try { return localStorage.getItem(THEME_KEY) || ""; } catch { return ""; } }
  function applyTheme(t) {
    if (t) document.documentElement.dataset.theme = t; else delete document.documentElement.dataset.theme;
    try { t ? localStorage.setItem(THEME_KEY, t) : localStorage.removeItem(THEME_KEY); } catch { /* 无痕窗口等 */ }
  }
  applyTheme(readTheme());

  // ---------- 侧栏 ----------
  const side = document.createElement("nav");
  side.className = "side";
  side.setAttribute("aria-label", "文档导航");
  let html = `<a class="brand" href="${root}index.html">NetPress 技术方案<small>用 .NET 做一个 WordPress 式的 CMS · 暂定名</small></a>`;
  for (const g of NAV) {
    html += `<div class="group"><div class="group-title">${g.group}</div>`;
    for (const i of g.items) {
      const on = i.href === current ? " on" : "";
      html += `<a class="item${on}" href="${root}${i.href}"${on ? ' aria-current="page"' : ""}><span class="num">${i.num}</span><span>${i.title}</span></a>`;
    }
    html += `</div>`;
  }
  html += `<div class="group"><a class="item" href="#" id="theme-toggle"><span class="num">◐</span><span id="theme-label"></span></a></div>`;
  side.innerHTML = html;
  body.prepend(side);

  const themeNames = { "": "配色：跟随系统", light: "配色：浅色", dark: "配色：深色" };
  const order = ["", "light", "dark"];
  const label = side.querySelector("#theme-label");
  label.textContent = themeNames[readTheme()] || themeNames[""];
  side.querySelector("#theme-toggle").addEventListener("click", e => {
    e.preventDefault();
    const next = order[(order.indexOf(readTheme()) + 1) % order.length];
    applyTheme(next);
    label.textContent = themeNames[next];
  });

  // ---------- 窄屏顶栏 ----------
  const main = document.querySelector(".main");
  const page = document.querySelector(".page");
  if (main) {
    const bar = document.createElement("div");
    bar.className = "topbar";
    const here = idx >= 0 ? flat[idx] : null;
    bar.innerHTML = `<button type="button" aria-label="打开导航">☰ 目录</button><span class="crumb">${here ? (here.num ? here.num + " · " : "") + here.title : ""}</span>`;
    bar.querySelector("button").addEventListener("click", () => body.classList.toggle("nav-open"));
    main.prepend(bar);
    document.addEventListener("click", e => {
      if (body.classList.contains("nav-open") && !side.contains(e.target) && !bar.contains(e.target)) body.classList.remove("nav-open");
    });
  }

  // ---------- 标题锚点 + 本页目录 ----------
  if (page) {
    const heads = page.querySelectorAll("h2, h3");
    let n = 0;
    heads.forEach(h => { if (!h.id) h.id = "s" + (++n); });
    const h2s = page.querySelectorAll("h2");
    if (h2s.length >= 3) {
      const toc = document.createElement("aside");
      toc.className = "toc";
      toc.innerHTML = `<div class="t">本页</div>` + Array.from(heads)
        .filter(h => h.tagName === "H2" || h.dataset.toc === "1")
        .map(h => `<a class="${h.tagName.toLowerCase()}" href="#${h.id}">${h.textContent}</a>`).join("");
      body.appendChild(toc);
      body.classList.add("with-toc");
    }

    // ---------- 翻页 ----------
    if (idx >= 0) {
      const prev = flat[idx - 1], next = flat[idx + 1];
      const pager = document.createElement("nav");
      pager.className = "pager";
      pager.innerHTML =
        (prev ? `<a class="prev" href="${root}${prev.href}"><small>← 上一篇</small>${prev.num ? prev.num + " · " : ""}${prev.title}</a>` : `<span class="spacer"></span>`) +
        (next ? `<a class="next" href="${root}${next.href}"><small>下一篇 →</small>${next.num ? next.num + " · " : ""}${next.title}</a>` : `<span class="spacer"></span>`);
      page.appendChild(pager);
    }
  }

  // ---------- 表格横向滚动容器 ----------
  document.querySelectorAll(".page table").forEach(t => {
    if (t.parentElement.classList.contains("tbl-wrap")) return;
    const w = document.createElement("div");
    w.className = "tbl-wrap";
    t.replaceWith(w);
    w.appendChild(t);
  });

  // ---------- 代码着色（够用就行，不追求完整语法） ----------
  const esc = s => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
  const words = s => new Set(s.split(/\s+/));
  const LANGS = {
    cs: {
      kw: words("abstract as async await base bool break byte case catch char class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach get goto if implicit in init int interface internal is lock long namespace new null object operator out override params partial private protected public readonly record ref required return sbyte sealed set short sizeof static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while with yield scoped file global nameof"),
      types: true,
      rules: [
        ["com", /\/\/[^\n]*|\/\*[\s\S]*?\*\//],
        ["str", /\$?@?"(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)'/],
        ["num", /\b\d+(?:\.\d+)?[fFdDmMuUlL]?\b/],
        ["word", /[A-Za-z_][A-Za-z0-9_]*/],
      ],
    },
    ts: {
      kw: words("const let var function return if else for of in while new class extends import export from default async await type interface true false null undefined this"),
      types: true,
      rules: [
        ["com", /\/\/[^\n]*|\/\*[\s\S]*?\*\//],
        ["str", /`(?:[^`\\]|\\.)*`|"(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*'/],
        ["num", /\b\d+(?:\.\d+)?\b/],
        ["word", /[A-Za-z_$][A-Za-z0-9_$]*/],
      ],
    },
    php: {
      kw: words("function return if else foreach as array new class public static true false null echo add_action add_filter do_action apply_filters"),
      types: false,
      rules: [
        ["com", /\/\/[^\n]*|#[^\n]*|\/\*[\s\S]*?\*\//],
        ["str", /"(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*'/],
        ["num", /\b\d+\b/],
        ["type", /\$[A-Za-z_][A-Za-z0-9_]*/],
        ["word", /[A-Za-z_][A-Za-z0-9_]*/],
      ],
    },
    json: {
      kw: words("true false null"),
      rules: [
        ["type", /"(?:[^"\\]|\\.)*"(?=\s*:)/],
        ["str", /"(?:[^"\\]|\\.)*"/],
        ["num", /-?\b\d+(?:\.\d+)?\b/],
        ["word", /[a-z]+/],
      ],
    },
    liquid: {
      kw: new Set(),
      rules: [
        ["com", /<!--[\s\S]*?-->|\{%-?\s*comment\s*-?%\}[\s\S]*?\{%-?\s*endcomment\s*-?%\}/],
        ["kw", /\{%-?[\s\S]*?-?%\}|\{\{-?[\s\S]*?-?\}\}/],
        ["type", /<\/?[A-Za-z][^>]*>/],
      ],
    },
    html: {
      kw: new Set(),
      rules: [
        ["com", /<!--[\s\S]*?-->/],
        ["str", /"[^"]*"/],
        ["type", /<\/?[A-Za-z][A-Za-z0-9-]*|\/?>/],
      ],
    },
    xml: {
      kw: new Set(),
      rules: [
        ["com", /<!--[\s\S]*?-->/],
        ["str", /"[^"]*"/],
        ["type", /<\/?[A-Za-z][A-Za-z0-9.:-]*|\/?>/],
      ],
    },
    sql: {
      kw: words("SELECT FROM WHERE AND OR JOIN LEFT INNER ON AS INSERT INTO VALUES UPDATE SET DELETE CREATE TABLE INDEX PRIMARY KEY REFERENCES NOT NULL DEFAULT UNIQUE ORDER BY LIMIT GROUP USING GIN BIGINT TEXT INT JSONB TIMESTAMPTZ BOOLEAN"),
      upper: true,
      rules: [
        ["com", /--[^\n]*/],
        ["str", /'(?:[^']|'')*'/],
        ["num", /\b\d+\b/],
        ["word", /[A-Za-z_][A-Za-z0-9_]*/],
      ],
    },
    sh: {
      kw: words("dotnet docker git npm"),
      rules: [
        ["com", /#[^\n]*/],
        ["str", /"(?:[^"\\]|\\.)*"|'[^']*'/],
        ["word", /[A-Za-z_][A-Za-z0-9_-]*/],
      ],
    },
  };

  function highlight(code, lang) {
    const spec = LANGS[lang];
    if (!spec) return;
    const src = code.textContent;
    const re = new RegExp(spec.rules.map(r => "(" + r[1].source + ")").join("|"), "g");
    let out = "", last = 0, m;
    while ((m = re.exec(src))) {
      if (m[0] === "") { re.lastIndex++; continue; }
      out += esc(src.slice(last, m.index));
      let k = 0;
      for (let i = 0; i < spec.rules.length; i++) if (m[i + 1] !== undefined) { k = i; break; }
      let cls = spec.rules[k][0];
      if (cls === "word") {
        const w = spec.upper ? m[0].toUpperCase() : m[0];
        cls = spec.kw.has(w) ? "kw" : (spec.types && /^[A-Z][a-z]/.test(m[0]) ? "type" : null);
      }
      out += cls ? `<span class="tok-${cls}">${esc(m[0])}</span>` : esc(m[0]);
      last = re.lastIndex;
    }
    code.innerHTML = out + esc(src.slice(last));
  }

  document.querySelectorAll("pre > code[class]").forEach(c => {
    const lang = (c.className.match(/\b(cs|ts|php|json|liquid|html|xml|sql|sh)\b/) || [])[1];
    if (lang) highlight(c, lang);
  });
})();
