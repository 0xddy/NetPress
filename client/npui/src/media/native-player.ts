import { __, currentLocale } from "@netpress/i18n";
import "./native-mediaelement/player.js";
import "./native-mediaelement/player.css";

export interface NativeMediaPlayer {
  pause(): void;
  remove(): void;
}

interface NativeMediaHost {
  readonly MediaElementPlayer: new (media: HTMLMediaElement, options: Record<string, unknown>) => NativeMediaPlayer;
  readonly mejs: { readonly i18n: { language(locale: string, strings: Record<string, string | number>): void } };
}

/** 独立构造与 WordPress 相同的经典控件，只允许浏览器原生音视频 renderer。 */
export function createNativeMediaPlayer(media: HTMLMediaElement): NativeMediaPlayer {
  const host = window as unknown as NativeMediaHost;
  host.mejs.i18n.language(currentLocale(), {
    "mejs.play": __("Playlist.Play"), "mejs.pause": __("Playlist.Pause"),
    "mejs.time-slider": __("MediaPreview.TimeSlider"), "mejs.duration": __("Media.Duration"),
    "mejs.mute": __("MediaPreview.Mute"), "mejs.unmute": __("MediaPreview.Unmute"),
    "mejs.volume-slider": __("MediaPreview.Volume"), "mejs.audio-player": __("MediaPreview.AudioPlayer"),
    "mejs.video-player": __("MediaPreview.VideoPlayer"), "mejs.fullscreen": __("MediaPreview.Fullscreen"),
    "mejs.time-help-text": __("MediaPreview.TimeHelp"), "mejs.volume-help-text": __("MediaPreview.VolumeHelp"),
    "mejs.live-broadcast": __("MediaPreview.LiveBroadcast"), "mejs.download-file": __("MediaLibrary.DownloadFile"),
    "mejs.turn-off-fullscreen": __("Classic.ExitFullscreen"), "mejs.plural-form": currentLocale().startsWith("zh") ? 0 : 1,
  });
  return new host.MediaElementPlayer(media, {
    classPrefix: "mejs-", renderers: ["html5"], audioWidth: "100%", videoWidth: "100%",
    features: ["playpause", "current", "progress", "duration", "volume", ...(media.tagName === "VIDEO" ? ["fullscreen"] : [])],
  });
}
