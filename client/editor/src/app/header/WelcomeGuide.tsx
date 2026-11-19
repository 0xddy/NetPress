/** 可从选项菜单重新打开的四页欢迎指南。 */
import { useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { Modal } from "../components/Modal";
import { Button } from "../components/Button";
import "./preferences.css";

/** 欢迎指南。 */
export function WelcomeGuide({ onClose }: { readonly onClose: () => void }) {
  const [page, setPage] = useState(0);
  const slides = [
    { title: __("Welcome.Editor"), body: __("Welcome.EditorHelp"), icon: "edit" },
    { title: __("Welcome.Customize"), body: __("Welcome.CustomizeHelp"), icon: "styles" },
    { title: __("Welcome.Explore"), body: __("Welcome.ExploreHelp"), icon: "plus" },
    { title: __("Welcome.Learn"), body: __("Welcome.LearnHelp"), icon: "help" },
  ];
  const slide = slides[page]!;
  return (
    <Modal
      title={__("Preferences.WelcomeGuide")}
      onClose={onClose}
      class="npe-welcome"
      size="medium"
    >
      <div class="npe-welcome__art" aria-hidden="true">
        <WpIcon name={slide.icon} size={96} />
      </div>
      <div aria-live="polite">
        <h2>{slide.title}</h2>
        <p>{slide.body}</p>
      </div>
      {page === 3 && (
        <a
          href="https://wordpress.org/documentation/article/wordpress-block-editor/"
          target="_blank"
          rel="noopener"
        >
          {__("Welcome.HelpLink")}
        </a>
      )}
      <div class="npe-welcome__navigation">
        <Button disabled={page === 0} onClick={() => setPage(page - 1)}>
          {__("Welcome.Previous")}
        </Button>
        <span aria-label={sprintf(__("Welcome.Page"), page + 1, 4)}>{page + 1} / 4</span>
        {page < 3 ? (
          <Button variant="primary" onClick={() => setPage(page + 1)}>
            {__("Welcome.Next")}
          </Button>
        ) : (
          <Button variant="primary" onClick={onClose}>
            {__("Welcome.Start")}
          </Button>
        )}
      </div>
    </Modal>
  );
}
