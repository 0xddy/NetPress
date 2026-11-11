import type { FocalPoint } from "../schema/dimensions";

export const focalPreviewEvent = "npe:focal-preview";

export interface FocalPreview {
  readonly id: string;
  readonly point: FocalPoint | null;
}
