/** 区块工具栏的零件：分隔、图标按钮、文字按钮（各段共用）。 */
import { Icon } from "../ui/icon";

export function Sep() {
  return <span class="npe-bt__sep" />;
}

export function IconButton(props: {
  readonly label: string;
  readonly icon: string;
  readonly disabled?: boolean | undefined;
  readonly pressed?: boolean | undefined;
  readonly haspopup?: "dialog" | "menu" | undefined;
  readonly onClick: () => void;
}) {
  return (
    <button
      type="button"
      class="np-icon-btn np-icon-btn--sm"
      aria-label={props.label}
      aria-pressed={props.pressed}
      aria-haspopup={props.haspopup}
      title={props.label}
      disabled={props.disabled}
      onMouseDown={(event) => event.preventDefault()}
      onClick={props.onClick}
    >
      <Icon name={props.icon} />
    </button>
  );
}

export function TextButton(props: {
  readonly label: string;
  readonly disabled?: boolean | undefined;
  readonly haspopup?: "dialog" | "menu" | undefined;
  readonly onClick: () => void;
}) {
  return (
    <button
      type="button"
      class="np-btn np-btn--ghost np-btn--sm"
      aria-haspopup={props.haspopup}
      disabled={props.disabled}
      onMouseDown={(event) => event.preventDefault()}
      onClick={props.onClick}
    >
      {props.label}
    </button>
  );
}
