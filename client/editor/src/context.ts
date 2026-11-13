/** 宿主给的上下文（与 SDK AdminModulePage 的说明一致）。 */
export interface MountContext {
  readonly apiBase: string;
  readonly csrf: { readonly header: string; readonly token: string };
  readonly user: {
    readonly id: number;
    readonly name: string;
    readonly capabilities: readonly string[];
    readonly canCreatePatterns?: boolean;
  };
  readonly locale: string;
  readonly openverseMaxBytes?: number;
  readonly page: { readonly url: string; readonly title: string; readonly pluginId: string };
}
