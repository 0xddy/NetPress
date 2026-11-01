/** 编辑器命令面板，复用后台的导航命令与内容搜索。 */
import { useEffect, useId, useMemo, useRef, useState } from "preact/hooks";
import { __, WpIcon } from "@netpress/editor-sdk";
import { useContentSearch } from "../../content-search";
import { Modal } from "../components/Modal";
import { useApp } from "../services";
import { useUi } from "../ui";
import "./commands.css";

interface Command {
  readonly id: string;
  readonly label: string;
  readonly category: string;
  readonly run: () => void;
}

interface NavigationCommand {
  readonly id: string;
  readonly label: string;
  readonly url: string;
}

export function CommandPalette({ onClose }: { readonly onClose: () => void }) {
  const app = useApp();
  const ui = useUi(app.ui);
  const id = useId();
  const input = useRef<HTMLInputElement>(null);
  const [query, setQuery] = useState("");
  const [active, setActive] = useState(0);
  const navigation = useMemo(() => {
    const json = document.getElementById("np-cmdk-data")?.textContent;
    return json ? (JSON.parse(json) as NavigationCommand[]) : [];
  }, []);
  useEffect(() => input.current?.focus(), []);

  const commands: Command[] = [
    {
      id: "fixed-toolbar",
      label: __("顶部工具栏"),
      category: __("命令"),
      run: () => app.ui.set({ fixedToolbar: !ui.fixedToolbar }),
    },
    {
      id: "distraction",
      label: __("专注模式"),
      category: __("命令"),
      run: () => app.ui.set({ distractionFree: !ui.distractionFree }),
    },
    {
      id: "spotlight",
      label: __("焦点模式"),
      category: __("命令"),
      run: () => app.ui.set({ spotlight: !ui.spotlight }),
    },
    {
      id: "fullscreen",
      label: __("全屏模式"),
      category: __("命令"),
      run: () => app.ui.set({ fullscreen: !ui.fullscreen }),
    },
    {
      id: "list",
      label: __("列表视图"),
      category: __("命令"),
      run: () => app.ui.toggleSecondary("listView"),
    },
    {
      id: "inserter",
      label: __("区块插入器"),
      category: __("命令"),
      run: () => app.ui.toggleSecondary("inserter"),
    },
    {
      id: "settings",
      label: __("设置"),
      category: __("命令"),
      run: () => app.ui.set({ sidebarOpen: !ui.sidebarOpen }),
    },
    {
      id: "visual",
      label: __("可视化编辑器"),
      category: __("命令"),
      run: () => app.ui.set({ mode: "visual" }),
    },
    {
      id: "code",
      label: __("代码编辑器"),
      category: __("命令"),
      run: () => app.ui.set({ mode: "code", secondary: null }),
    },
    {
      id: "shortcuts",
      label: __("键盘快捷键"),
      category: __("命令"),
      run: () => app.ui.set({ modal: "keyboard-shortcuts" }),
    },
    ...navigation.map((command) => ({
      id: `navigation:${command.id}`,
      label: command.label,
      category: __("导航"),
      run: () => window.location.assign(command.url),
    })),
  ];
  const normalized = query.trim().toLocaleLowerCase();
  const hits = useContentSearch(app.context, normalized.length >= 2 ? normalized : "");

  const items: Command[] = normalized
    ? [
        ...commands.filter((command) => command.label.toLocaleLowerCase().includes(normalized)),
        ...hits.map((hit) => ({
          id: `content:${hit.url}`,
          label: hit.title,
          category: __("内容"),
          run: () => window.location.assign(hit.url),
        })),
      ]
    : commands.filter((command) => command.id === "list" || command.id === "inserter");
  const selected = Math.min(active, items.length - 1);
  const choose = (command: Command) => {
    onClose();
    command.run();
  };
  useEffect(() => {
    document.getElementById(`${id}-${selected}`)?.scrollIntoView({ block: "nearest" });
  }, [id, selected, normalized]);

  return (
    <Modal title={__("搜索命令和设置")} onClose={onClose} showHeader={false} class="npe-commands">
      <div class="npe-commands__search">
        <WpIcon name="search" />
        <input
          ref={input}
          role="combobox"
          aria-label={__("搜索命令和设置")}
          placeholder={__("搜索命令和设置")}
          aria-expanded="true"
          aria-autocomplete="list"
          aria-controls={`${id}-list`}
          aria-activedescendant={selected >= 0 ? `${id}-${selected}` : undefined}
          autoComplete="off"
          value={query}
          onInput={(event) => {
            setQuery(event.currentTarget.value);
            setActive(0);
          }}
          onKeyDown={(event) => {
            if (event.isComposing) return;
            if (event.key === "ArrowDown" || event.key === "ArrowUp") {
              event.preventDefault();
              if (items.length)
                setActive(
                  (selected + (event.key === "ArrowDown" ? 1 : -1) + items.length) % items.length,
                );
            } else if (event.key === "Enter" && items[selected]) {
              event.preventDefault();
              choose(items[selected]);
            }
          }}
        />
      </div>
      <div class="npe-commands__list" id={`${id}-list`} role="listbox" aria-label={__("命令建议")}>
        <div class="npe-commands__heading" role="presentation">
          {normalized ? __("结果") : __("建议")}
        </div>
        {items.map((command, index) => (
          <button
            key={command.id}
            id={`${id}-${index}`}
            type="button"
            role="option"
            tabIndex={-1}
            class="npe-commands__item"
            aria-selected={index === selected}
            onMouseMove={() => setActive(index)}
            onMouseDown={(event) => event.preventDefault()}
            onClick={() => choose(command)}
          >
            <span>{command.label}</span>
            <span class="npe-commands__category">{command.category}</span>
          </button>
        ))}
        {items.length === 0 && <p class="npe-commands__empty">{__("未找到结果。")}</p>}
      </div>
    </Modal>
  );
}
