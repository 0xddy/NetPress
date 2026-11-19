/** 三处插件插槽统一 hooks 归属和崩溃边界；警告只在区块画布呈现一次。 */
import { __, type BlockEditProps, type BlockEditorDefinition } from "@netpress/editor-sdk";
import { Component, type ComponentChildren } from "preact";
import { useLayoutEffect, useState } from "preact/hooks";
import type { PluginSupport } from "../canvas/views/types";
import { failModule, moduleFailed, subscribeModuleFailure } from "./module-errors";
import "./module-slot.css";

export interface ModuleSlotProps {
  readonly support: PluginSupport;
  readonly module: BlockEditorDefinition;
  readonly slot: "edit" | "inspector" | "toolbar";
  readonly editProps: BlockEditProps;
}

const identities = new WeakMap<object, number>();
let nextIdentity = 0;

function identity(value: object): number {
  let id = identities.get(value);
  if (id === undefined) {
    id = ++nextIdentity;
    identities.set(value, id);
  }
  return id;
}

/** 模块和区块身份改变时边界重新挂载；属性改变不自动重试坏模块。 */
export function ModuleSlot(props: ModuleSlotProps) {
  const [, tick] = useState(0);
  useLayoutEffect(
    () => subscribeModuleFailure(props.support, props.editProps.id, () => tick((n) => n + 1)),
    [props.support, props.editProps.id],
  );
  if (moduleFailed(props.support, props.editProps.id, props.module)) return fallback(props.slot);
  const key = `${identity(props.support)}:${identity(props.module)}:${props.editProps.id}:${props.slot}`;
  return (
    <ModuleBoundary key={key} {...props}>
      <ModuleCallback {...props} />
    </ModuleBoundary>
  );
}

/** 单独的子组件使插件 hooks 不与检查器或公共工具栏的 hooks 混用。 */
function ModuleCallback(props: ModuleSlotProps) {
  return <>{props.module[props.slot]?.(props.editProps)}</>;
}

class ModuleBoundary extends Component<
  ModuleSlotProps & { readonly children: ComponentChildren },
  { failed: boolean }
> {
  override state = { failed: false };

  override componentDidCatch(): void {
    this.setState({ failed: true });
    failModule(this.props.support, this.props.editProps.id, this.props.module);
  }

  override render(): ComponentChildren {
    return this.state.failed ? fallback(this.props.slot) : this.props.children;
  }
}

function fallback(slot: ModuleSlotProps["slot"]): ComponentChildren {
  return slot === "edit" ? (
    <div class="npe-module-error" role="alert">
      <p>{__("Plugin.BlockCannotBePreviewed")}</p>
    </div>
  ) : null;
}
