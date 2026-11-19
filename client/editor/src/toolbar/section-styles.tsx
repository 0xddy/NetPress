import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import type { Command } from "prosemirror-state";
import type { MenuEntry } from "../app/components/DropdownMenu";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { blockStyleOptions, registeredStyleSelection } from "../canvas/styles";
import { BlockStyleMenuPreview } from "../inspector/BlockStylePicker";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";

export const LAYOUT_STYLE_BLOCKS = new Set(["core/group", "core/columns", "core/column"]);

export function toolbarBlockStyles(store: EditorStore, definition: BlockDefinition, node: Node, run: (command: Command) => void) {
  const options = blockStyleOptions(definition);
  const { value, customClasses } = registeredStyleSelection(definition, node, true);
  const { view, codec } = store.canvas;
  const change = (name: string): Command => (state, dispatch, editor) => {
    const current = blockTarget(state)?.node;
    if (!view.editable || !current || current.attrs.id !== node.attrs.id || current.type !== node.type) return false;
    const live = registeredStyleSelection(definition, current, true);
    const bindings = bindingsOf(current);
    if (bindings.style || (live.hasStyleClass && bindings.className)) return false;
    if (live.value === name && !live.hasStyleClass) return true;
    return setBlockAttrs({ style: name || null, ...(live.hasStyleClass && { className: live.customClasses }) })(
      state, dispatch ? tr => dispatch(closeHistory(tr)) : undefined, editor,
    );
  };
  const items: MenuEntry[] = options.map(({ name, label }) => ({
    id: `style:${name}`, label, radio: true, checked: value === name,
    disabled: !change(name)(view.state),
    onSelect: () => run(change(name)),
    preview: (anchor, dismiss) => <BlockStyleMenuPreview codec={codec} definition={definition} node={node}
      style={name} className={customClasses} anchor={anchor} dismiss={dismiss} />,
  }));
  const next = options.length ? options[(options.findIndex(style => style.name === value) + 1) % options.length] : undefined;
  const shuffle = next ? change(next.name) : null;
  return { items, shuffle: shuffle && shuffle(view.state) ? shuffle : null };
}
