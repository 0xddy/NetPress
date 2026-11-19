/** 同一活跃区块和状态下的展示与原子草稿输入。 */
export type BlockControlSurface = {
  read(property: string): string;
  supports(property: string): boolean;
  write(updates: Record<string, string>): void;
  scope(): string;
};
