/** 区块工具栏的零件：分隔、图标按钮、文字按钮（各段共用）。 */
import { ToolbarButton } from "./ToolbarParts";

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
    <ToolbarButton
      label={props.label}
      icon={props.icon}
      pressed={props.pressed}
      aria-haspopup={props.haspopup}
      disabled={props.disabled}
      onClick={props.onClick}
    />
  );
}

export function TextButton(props: {
  readonly label: string;
  readonly disabled?: boolean | undefined;
  readonly haspopup?: "dialog" | "menu" | undefined;
  readonly onClick: (event: MouseEvent & { currentTarget: HTMLButtonElement }) => void;
}) {
  return (
    <ToolbarButton
      label={props.label}
      aria-haspopup={props.haspopup}
      disabled={props.disabled}
      onClick={props.onClick}
    >
      {props.label}
    </ToolbarButton>
  );
}
