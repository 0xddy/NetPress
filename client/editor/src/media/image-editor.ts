import type { MediaInfo } from "./service";

/** 裁剪框与平移量均以转过整直角后的图框为坐标系。 */
export interface CropRect {
  readonly x: number;
  readonly y: number;
  readonly width: number;
  readonly height: number;
}

export type CropAspect =
  "free" | "original" | "1:1" | "4:3" | "3:4" | "3:2" | "2:3" | "16:9" | "9:16";
export interface CropState {
  readonly rect: CropRect;
  readonly pan: { readonly x: number; readonly y: number };
  readonly zoom: number;
  readonly quarterTurns: number;
  readonly straighten: number;
  readonly flipH: boolean;
  readonly flipV: boolean;
  readonly aspect: CropAspect;
}

export interface CropAsset extends MediaInfo {
  readonly width: number;
  readonly height: number;
  readonly size: number;
  readonly description?: string | null;
  readonly createdAt: string;
  readonly authorName?: string | null;
  readonly attachedTo: number | null;
  readonly canCreateEditedCopy?: boolean;
  readonly link?: string | null;
}

export interface ImageDetails {
  readonly title: string;
  readonly alt: string;
  readonly caption: string;
  readonly description: string;
}

export const initialCrop: CropState = {
  rect: { x: 0, y: 0, width: 1, height: 1 },
  pan: { x: 0, y: 0 },
  zoom: 1,
  quarterTurns: 0,
  straighten: 0,
  flipH: false,
  flipV: false,
  aspect: "free",
};

export function imageDetails(asset: CropAsset): ImageDetails {
  return {
    title: asset.title,
    alt: asset.alt,
    caption: asset.caption ?? "",
    description: asset.description ?? "",
  };
}

/** 直角归一后，预览舞台和服务器源图采用相同的 EXIF 正向尺寸。 */
export function stageSize(asset: CropAsset, state: CropState) {
  return Math.abs(state.quarterTurns % 2) === 1
    ? { width: asset.height, height: asset.width }
    : { width: asset.width, height: asset.height };
}

export function aspectRatio(asset: CropAsset, aspect: CropAspect): number | null {
  if (aspect === "free") return null;
  if (aspect === "original") return asset.width / asset.height;
  const [w, h] = aspect.split(":");
  return Number(w) / Number(h);
}

/** 保持中心，按选中比例缩小到舞台内的最大裁剪框。 */
export function selectCropAspect(
  asset: CropAsset,
  state: CropState,
  aspect: CropAspect,
): CropState {
  const ratio = aspectRatio(asset, aspect);
  if (ratio === null) return { ...state, aspect };
  const stage = stageSize(asset, state);
  const relative = (ratio * stage.height) / stage.width;
  const width = Math.min(1, relative);
  const height = width / relative;
  return { ...state, aspect, rect: { x: (1 - width) / 2, y: (1 - height) / 2, width, height } };
}

export type CropOperation =
  { flip: "horizontal" | "vertical" } | { rotationDegrees: number } | { crop: CropRect };

/** 与参考站相同，依次翻转、旋转、裁剪。将舞台坐标换算为旋转后源件的像素。 */
export function cropOperations(asset: CropAsset, state: CropState): CropOperation[] {
  const ops: CropOperation[] = [];
  if (state.flipH) ops.push({ flip: "horizontal" });
  if (state.flipV) ops.push({ flip: "vertical" });
  const angle = (((state.quarterTurns * 90 + state.straighten) % 360) + 360) % 360;
  if (angle) ops.push({ rotationDegrees: state.flipH !== state.flipV ? 360 - angle : angle });
  const stage = stageSize(asset, state);
  const radians = (angle * Math.PI) / 180;
  const cos = Math.abs(Math.cos(radians)),
    sin = Math.abs(Math.sin(radians));
  const width = Math.ceil(asset.width * cos + asset.height * sin - 1e-9);
  const height = Math.ceil(asset.width * sin + asset.height * cos - 1e-9);
  const left = 0.5 + state.pan.x - state.zoom / 2,
    top = 0.5 + state.pan.y - state.zoom / 2;
  const x = Math.max(
    0,
    Math.min(
      width - 1,
      Math.round(((state.rect.x - left) * stage.width) / state.zoom + (width - stage.width) / 2),
    ),
  );
  const y = Math.max(
    0,
    Math.min(
      height - 1,
      Math.round(((state.rect.y - top) * stage.height) / state.zoom + (height - stage.height) / 2),
    ),
  );
  const w = Math.max(
    1,
    Math.min(width - x, Math.round((state.rect.width * stage.width) / state.zoom)),
  );
  const h = Math.max(
    1,
    Math.min(height - y, Math.round((state.rect.height * stage.height) / state.zoom)),
  );
  if (x || y || w !== width || h !== height) ops.push({ crop: { x, y, width: w, height: h } });
  return ops;
}

export interface CropStageProps {
  readonly asset: CropAsset;
  readonly state: CropState;
  /** 一次拖动或连续调整仅创建一个撤销位置，后续事件传 true。 */
  readonly onChange: (next: CropState, merge?: boolean) => void;
  readonly disabled: boolean;
}

export interface ImageEditorDialogProps {
  readonly asset: CropAsset;
  readonly onClose: () => void;
  /** 成功由调用者关闭弹窗并接回原区块；失败抛可显示的原因，保留本地修改。 */
  readonly onSave: (state: CropState, details: ImageDetails) => Promise<void>;
}
