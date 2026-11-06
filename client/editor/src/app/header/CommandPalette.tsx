/** 编辑器命令面板，复用后台的导航命令与内容搜索。 */
import { useEffect, useId, useMemo, useRef, useState } from "preact/hooks";
import { __, WpIcon } from "@netpress/editor-sdk";
import { useContentSearch } from "../../content-search";
import { switchEditorMode } from "../actions";
import { Modal } from "../components/Modal";
import { useApp } from "../services";
import { useUi } from "../ui";
import "./commands.css";
import { navigationOverlays } from "../navigation-overlays";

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
    ...(app.overlayRoot ? [
      { id: "save-template", label: __("Common.Save"), category: __("Navigation.TemplatePart"), run: () => app.ui.set({ publishPanel: "save" }) },
      { id: "back-to-post", label: __("Navigation.Back"), category: __("Navigation.TemplatePart"), run: () => navigationOverlays(app).close() },
    ] : []),
    {
      id: "fixed-toolbar",
      label: __("CommandPalette.TopToolbar"),
      category: __("CommandPalette.Command"),
      run: () => app.ui.set({ fixedToolbar: !ui.fixedToolbar }),
    },
    {
      id: "distraction",
      label: __("CommandPalette.DistractionFree"),
      category: __("CommandPalette.Command"),
      run: () => app.ui.set({ distractionFree: !ui.distractionFree }),
    },
    {
      id: "spotlight",
      label: __("CommandPalette.SpotlightMode"),
      category: __("CommandPalette.Command"),
      run: () => app.ui.set({ spotlight: !ui.spotlight }),
    },
    {
      id: "fullscreen",
      label: __("CommandPalette.FullscreenMode"),
      category: __("CommandPalette.Command"),
      run: () => app.ui.set({ fullscreen: !ui.fullscreen }),
    },
    {
      id: "list",
      label: __("CommandPalette.ListView"),
      category: __("CommandPalette.Command"),
      run: () => app.ui.toggleSecondary("listView"),
    },
    {
      id: "inserter",
      label: __("CommandPalette.BlockInserter"),
      category: __("CommandPalette.Command"),
      run: () => app.ui.toggleSecondary("inserter"),
    },
    {
      id: "settings",
      label: __("CommandPalette.Settings"),
      category: __("CommandPalette.Command"),
      run: () => app.ui.set({ notesArea: null, sidebarOpen: ui.notesArea !== null || !ui.sidebarOpen }),
    },
    {
      id: "visual",
      label: __("CommandPalette.VisualEditor"),
      category: __("CommandPalette.Command"),
      run: () => switchEditorMode(app, "visual"),
    },
    {
      id: "code",
      label: __("CommandPalette.CodeEditor"),
      category: __("CommandPalette.Command"),
      run: () => switchEditorMode(app, "code"),
    },
    {
      id: "shortcuts",
      label: __("CommandPalette.KeyboardShortcuts"),
      category: __("CommandPalette.Command"),
      run: () => app.ui.set({ modal: "keyboard-shortcuts" }),
    },
    ...navigation.map((command) => ({
      id: `navigation:${command.id}`,
      label: command.label,
      category: __("CommandPalette.Navigation"),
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
          category: __("CommandPalette.Content"),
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
    <Modal
      title={__("CommandPalette.SearchCommandsAndSettings")}
      onClose={onClose}
      showHeader={false}
      class="npe-commands"
    >
      <div class="npe-commands__search">
        <WpIcon name="search" />
        <input
          ref={input}
          role="combobox"
          aria-label={__("CommandPalette.SearchCommandsAndSettings")}
          placeholder={__("CommandPalette.SearchCommandsAndSettings")}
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
      <div
        class="npe-commands__list"
        id={`${id}-list`}
        role="listbox"
        aria-label={__("CommandPalette.SuggestedCommands")}
      >
        <div class="npe-commands__heading" role="presentation">
          {normalized ? __("CommandPalette.Results") : __("CommandPalette.Suggestions")}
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
        {items.length === 0 && (
          <p class="npe-commands__empty">{__("CommandPalette.NoResultsFound")}</p>
        )}
      </div>
    </Modal>
  );
}
