/** 宿主给的上下文（与 SDK AdminModulePage 的说明一致）。 */
export interface MountContext {
  readonly apiBase: string;
  readonly csrf: { header: string; token: string };
  readonly user: {
    readonly id: number;
    readonly name: string;
    readonly capabilities: readonly string[];
    readonly canCreatePatterns?: boolean;
  };
  readonly locale: string;
  readonly openverseMaxBytes?: number;
  readonly page: { url: string; title: string; pluginId: string };
}
