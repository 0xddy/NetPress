import "./index.css";

// NP/UI 的行为层入口。规范 36 的「分层 · 行为」：一个小的 ES 模块，按 data-np-* 属性挂载，不依赖 Blazor 电路。
// 每个行为一个文件（behaviors/），init() 都是幂等的：document 级事件委托只装一次，和 DOM 有关的部分每次重跑。
// DOMContentLoaded 与 Blazor 增强导航（blazor:enhancedload）之后各跑一次，所以换页不会重复绑定、也不会失效。
// 对外只暴露 window.npui = { toast, pickMedia }。

import * as account from "./behaviors/account";
import * as anchor from "./behaviors/anchor";
import * as categories from "./behaviors/categories";
import * as classic from "./behaviors/classic";
import * as cmdk from "./behaviors/cmdk";
import * as commentEdit from "./behaviors/comment-edit";
import * as comments from "./behaviors/comments";
import * as columns from "./behaviors/columns";
import * as connection from "./behaviors/connection";
import * as copy from "./behaviors/copy";
import * as dashboard from "./behaviors/dashboard";
import * as datepicker from "./behaviors/datepicker";
import * as dismiss from "./behaviors/dismiss";
import * as editor from "./behaviors/editor";
import * as health from "./behaviors/health";
import * as hint from "./behaviors/hint";
import * as imageEdit from "./behaviors/image-edit";
import * as fileEditor from "./behaviors/file-editor";
import * as inlineEdit from "./behaviors/inline-edit";
import * as leave from "./behaviors/leave";
import * as lists from "./behaviors/lists";
import * as liveSearch from "./behaviors/live-search";
import * as longOps from "./behaviors/long";
import * as mediaField from "./behaviors/media-field";
import * as mediaLibrary from "./behaviors/media-library";
import * as mediaPicker from "./behaviors/media-picker";
import * as menus from "./behaviors/menus";
import * as modulePage from "./behaviors/module";
import * as permalinks from "./behaviors/permalinks";
import * as numberInput from "./behaviors/number-input";
import * as options from "./behaviors/options";
import * as password from "./behaviors/password";
import * as passwordField from "./behaviors/password-field";
import * as pluginInstall from "./behaviors/plugin-install";
import * as pluginModal from "./behaviors/plugin-modal";
import * as plugins from "./behaviors/plugins";
import * as postbox from "./behaviors/postbox";
import * as progress from "./behaviors/progress";
import * as reveal from "./behaviors/reveal";
import * as roles from "./behaviors/roles";
import * as saveState from "./behaviors/save-state";
import * as savedListViews from "./behaviors/saved-list-views";
import * as sidebar from "./behaviors/sidebar";
import * as siteWorkspace from "./behaviors/site-workspace";
import * as slide from "./behaviors/slide";
import * as templateWizard from "./behaviors/template-wizard";
import * as themes from "./behaviors/themes";
import * as themeDesign from "./behaviors/theme-design";
import * as tagSuggest from "./behaviors/tag-suggest";
import * as toast from "./behaviors/toast";
import * as toggle from "./behaviors/toggle";
import * as tree from "./behaviors/tree";

import type { MediaChoice, PickOptions } from "./behaviors/media-picker";
import type { ToastOptions } from "./behaviors/toast";

// 在启动 Blazor 前登记。当前 JS 应用接管自己的历史项时，框架不应再取一份 SSR 页面来替换它。
window.addEventListener(
  "popstate",
  (event) => {
    const routed = new CustomEvent("np:app-popstate", { detail: event, cancelable: true });
    if (!window.dispatchEvent(routed)) event.stopImmediatePropagation();
  },
  true,
);

/** 页面脚本能用的东西。 */
export interface NpUi {
  /** 弹一条轻提示。 */
  toast: (options: ToastOptions) => void;

  /** 开媒体选择器；取消给 null。 */
  pickMedia: (options?: PickOptions) => Promise<MediaChoice[] | null>;
}

declare global {
  interface Window {
    /** NP/UI 行为层。 */
    npui?: NpUi;
  }
}

let scheduled = false;

function init(): void {
  // 有脚本的标记：菜单的悬停弹出交给 hoverIntent（没有脚本时 CSS 按 :hover 弹出）
  document.documentElement.classList.add("np-js");
  anchor.init();
  dismiss.init();
  siteWorkspace.init();
  sidebar.init();
  cmdk.init();
  reveal.init();
  password.init();
  toggle.init();
  slide.init();
  connection.init();
  toast.init();
  leave.init();
  lists.init();
  comments.init();
  commentEdit.init();
  account.init();
  passwordField.init();
  roles.init();
  liveSearch.init();
  plugins.init();
  pluginInstall.init();
  pluginModal.init();
  themes.init();
  themeDesign.init();
  templateWizard.init();
  tree.init();
  fileEditor.init();
  saveState.init();
  longOps.init();
  editor.init();
  copy.init();
  mediaPicker.init();
  mediaLibrary.init();
  imageEdit.init();
  mediaField.init();
  menus.init();
  modulePage.init();
  progress.init();
  postbox.init();
  permalinks.init();
  // 仪表盘在 postbox 之后：「显示选项」勾选的 change 先由 postbox 显隐并保存，仪表盘再补空列与播报
  dashboard.init();
  health.init();
  hint.init();
  numberInput.init();
  options.init();
  classic.init();
  categories.init();
  datepicker.init();
  columns.init();
  savedListViews.init();
  inlineEdit.init();
  tagSuggest.init();
  connection.start();
}

/** 把一轮里的多次（增强导航同时派发 DOM 事件与 Blazor 事件）并成一次。 */
function schedule(): void {
  if (scheduled) {
    return;
  }

  scheduled = true;
  // 用定时器不用 requestAnimationFrame：标签页在后台时 rAF 不跑
  setTimeout(() => {
    scheduled = false;
    init();
  }, 0);
}

window.npui = { toast: toast.toast, pickMedia: mediaPicker.pickMedia };

if (document.readyState === "loading") {
  document.addEventListener("DOMContentLoaded", init, { once: true });
} else {
  init();
}

// 增强导航换掉 DOM 之后重新对齐（blazor.web.js 既派发 DOM 事件，也有自己的 addEventListener）
document.addEventListener("blazor:enhancedload", schedule);
// 行为层自己换了一块服务端渲染的内容（即时搜索、弹窗载入）之后也对齐一次
document.addEventListener("np:content-replaced", schedule);
window.Blazor?.addEventListener?.("enhancedload", schedule);
