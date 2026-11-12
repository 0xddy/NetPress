import type { BlockTree } from "@netpress/editor-sdk";
import type { AppServices } from "../app/services";
import type { BlockRow } from "./diff";

export interface VisualRevisionEntry {
  readonly id: number;
  readonly kind: string;
  readonly authorId: number | null;
  readonly authorName: string | null;
  readonly title: string;
  readonly createdAt: string;
}

export interface VisualRevisionSnapshot {
  readonly title: string;
  readonly excerpt: string | null;
  readonly body: BlockTree;
  readonly fields?: Readonly<Record<string, unknown>>;
  readonly createdAt?: string;
}

export interface VisualRevisionScreenProps {
  readonly app: AppServices;
  /** 普通内容的当前标题。主题区域使用自身的修订画布。 */
  readonly contentTitle?: string | undefined;
  /** 时间线按从旧到新排列。 */
  readonly entries: readonly VisualRevisionEntry[];
  readonly selectedId: number | null;
  readonly snapshot: VisualRevisionSnapshot | null;
  readonly previous: VisualRevisionSnapshot | null;
  readonly loading: boolean;
  readonly restoring: boolean;
  readonly error: string | null;
  readonly classicHref: string | null;
  readonly onSelect: (id: number) => void;
  readonly onExit: () => void;
  readonly onRestore: () => void;
  readonly onRetry: (() => void) | null;
}

export interface VisualRevisionCanvasProps {
  readonly app: AppServices;
  readonly contentTitle?: string | undefined;
  readonly snapshot: VisualRevisionSnapshot;
  readonly previous: VisualRevisionSnapshot | null;
  readonly rows: readonly BlockRow[];
  readonly showChanges: boolean;
  readonly selectedBlockId: string | null;
  readonly onSelectBlock: (id: string) => void;
}
