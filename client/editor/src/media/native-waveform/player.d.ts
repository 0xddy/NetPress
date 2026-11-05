/** 原生共享播放器的窄接口，编辑器和访客适配器只使用这些能力。 */
export interface WaveformInstance {
  readonly audio?: HTMLAudioElement;
  readonly isPlaying: boolean;
  play(): Promise<void> | undefined;
  pause(): void;
  destroy(): void;
}

export interface WaveformHandle {
  readonly instance: WaveformInstance;
  readonly container: HTMLElement;
  destroy(): void;
}

export interface WaveformOptions {
  readonly src: string;
  readonly title: string;
  readonly artist?: string | undefined;
  readonly image?: string | undefined;
  readonly imageAlt?: string | undefined;
  readonly waveformColor?: string | undefined;
  readonly waveformGradient?: string | undefined;
  readonly textColor?: string | undefined;
  readonly backgroundColor?: string | undefined;
  readonly backgroundGradient?: string | undefined;
  readonly autoPlay?: boolean | undefined;
  readonly onEnded?: (() => void) | undefined;
  readonly labels?: { readonly play?: string; readonly pause?: string; readonly seek?: string; readonly seekValueText?: string } | undefined;
  readonly waveformStyle?: string | undefined;
  readonly showPlayButtonArtwork?: boolean | undefined;
}

export function initWaveformPlayer(element: HTMLElement, options: WaveformOptions): WaveformHandle;
