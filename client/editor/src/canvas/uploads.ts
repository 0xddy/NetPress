/**
 * 画布级媒体上传跟踪：记录在途上传及其所属区块 ID，
 * 阻止在图片/媒体尚未完成上传时正式保存或发布空占位区块；删除对应区块时立即解除阻塞。
 */
import type { Node } from "prosemirror-model";
import { findById } from "../serialize/ids";

interface ActiveUpload {
  readonly token: number;
  readonly blockId: string | null;
}

export interface UploadTracker {
  track<T>(promise: Promise<T>, blockId?: string | null): Promise<T>;
  hasPending(doc?: Node): boolean;
  syncDoc(doc: Node): void;
  subscribe(listener: () => void): () => void;
}

function hasBlobMedia(doc: Node | undefined): boolean {
  if (!doc) return false;
  let found = false;
  doc.descendants((node) => {
    if (found) return false;
    if (
      (typeof node.attrs.src === "string" && node.attrs.src.startsWith("blob:")) ||
      (typeof node.attrs.href === "string" && node.attrs.href.startsWith("blob:"))
    ) {
      found = true;
      return false;
    }
    return true;
  });
  return found;
}

export function createUploadTracker(getDoc: () => Node | undefined): UploadTracker {
  const active = new Map<number, ActiveUpload>();
  const listeners = new Set<() => void>();
  let nextToken = 0;
  let lastPending = false;

  const isPending = (doc?: Node): boolean => {
    for (const entry of active.values()) {
      if (entry.blockId === null || !doc || findById(doc, entry.blockId) !== null) {
        return true;
      }
    }
    return hasBlobMedia(doc);
  };

  const notifyIfChanged = (doc?: Node) => {
    const pending = isPending(doc ?? getDoc());
    if (pending === lastPending) return;
    lastPending = pending;
    for (const listener of listeners) listener();
  };

  return {
    track<T>(promise: Promise<T>, blockId: string | null = null): Promise<T> {
      const token = ++nextToken;
      active.set(token, { token, blockId });
      notifyIfChanged();
      void promise.then(
        () => {},
        () => {},
      ).finally(() => {
        active.delete(token);
        notifyIfChanged();
      });
      return promise;
    },
    hasPending(doc?: Node): boolean {
      return isPending(doc ?? getDoc());
    },
    syncDoc(doc: Node): void {
      notifyIfChanged(doc);
    },
    subscribe(listener: () => void): () => void {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  };
}
