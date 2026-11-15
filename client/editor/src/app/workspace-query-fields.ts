import { __, ApiError, apiFetch } from "@netpress/editor-sdk";
import type { WorkspaceChange } from "../../../site-workspace";
import type { QueryFieldDrafts, QueryFieldTarget } from "../bindings/query-field-drafts";
import type { MountContext } from "../context";
import { RelatedDiscussions } from "../related-discussions";

type Owner = Pick<QueryFieldTarget, "id" | "type">;

interface FieldDocument {
  readonly id: number;
  readonly type: string;
  readonly title: string;
  readonly status: string;
  readonly version: number;
  readonly format?: string | null;
  readonly commentsOpen: boolean;
  readonly fields: Readonly<Record<string, unknown>>;
}

/** 站点审阅以目标文章为单位合并字段和讨论改动。 */
export class WorkspaceQueryFields {
  private readonly conflicts = new Set<string>();
  private readonly flights = new Map<string, Promise<boolean>>();

  constructor(
    private readonly context: MountContext,
    private readonly fields: QueryFieldDrafts,
    private readonly discussions: RelatedDiscussions,
  ) {}

  changes(): WorkspaceChange[] {
    const owners = new Map(this.fields.pending.map(({ target }) => [RelatedDiscussions.key(target), target]));
    return [...owners].map(([key, owner]) => ({
      key: JSON.stringify([this.context.apiBase, this.context.user.id, `discussion:${key}`, null]),
      label: owner.typeLabel,
      title: () => owner.title.trim() || __("RelatedDiscussions.Untitled"),
      dirty: () => this.fields.pending.some(({ target }) => RelatedDiscussions.key(target) === key) ||
        this.discussions.pending.some((item) => item.key === key),
      save: () => this.save(key, owner, false),
      conflictResolution: {
        available: () => this.conflicts.has(key),
        overwrite: () => this.save(key, owner, true),
      },
    }));
  }

  private save(key: string, owner: Owner, overwrite: boolean): Promise<boolean> {
    const active = this.flights.get(key);
    if (active) return active;
    const pending = this.write(key, owner, overwrite).finally(() => this.flights.delete(key));
    this.flights.set(key, pending);
    return pending;
  }

  private async write(key: string, owner: Owner, overwrite: boolean): Promise<boolean> {
    const fields = this.fields.pending.filter(({ target }) => RelatedDiscussions.key(target) === key);
    const discussion = this.discussions.pending.find((item) => item.key === key);
    if (!fields.length && !discussion) return true;
    const versions = fields.map(({ target }) => target.version);
    if (discussion) versions.push(discussion.owner.version);
    this.conflicts.delete(key);
    const url = `${this.context.apiBase}/content/${encodeURIComponent(owner.type)}/${owner.id}`;
    try {
      const current = validate(await apiFetch<FieldDocument>(this.context, url), owner);
      if (!overwrite && versions.some((version) => current.version !== version))
        throw new ApiError(__("ConflictDialog.ThisContentWasChangedAfterYouOpenedIt"), 409);
      const merged = { ...current.fields };
      for (const { target, value } of fields) {
        if (value === null) delete merged[target.name];
        else merged[target.name] = value;
      }
      const saved = validate(await apiFetch<FieldDocument>(this.context, url, {
        method: "PUT",
        ifMatch: `W/"${current.version}"`,
        body: {
          version: current.version,
          format: current.format,
          ...(fields.length && { fields: merged }),
          ...(discussion && { commentsOpen: discussion.commentsOpen }),
        },
      }), owner);
      this.fields.accept(owner, saved, new Map(fields.map(({ key: field, value }) => [field, value])));
      this.discussions.acceptWorkspaceSave(key, saved, discussion?.commentsOpen);
      return true;
    } catch (error) {
      if (error instanceof ApiError && (error.status === 409 || error.status === 412)) this.conflicts.add(key);
      throw error;
    }
  }
}

function validate(document: FieldDocument, owner: Owner): FieldDocument {
  if (document?.id !== owner.id || document.type !== owner.type || document.status === "trashed" ||
    typeof document.title !== "string" || !Number.isSafeInteger(document.version) ||
    typeof document.commentsOpen !== "boolean" || !document.fields ||
    typeof document.fields !== "object" || Array.isArray(document.fields))
    throw new Error(__("Actions.SavingFailed"));
  return document;
}
