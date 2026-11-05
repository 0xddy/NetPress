import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { runInNewContext } from "node:vm";
import { expect, it, vi } from "vitest";
import type { WaveformHandle, WaveformOptions } from "./native-waveform/player";

it("访客播放列表整场景：多实例隔离、切轨循环、动态插入与删除清理", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const observers: MutationObserver[] = [];
  class PlaylistObserver extends MutationObserver {
    constructor(callback: MutationCallback) {
      super(callback);
      observers.push(this);
    }
  }
  const tracks = (prefix: string, count: number) => Array.from({ length: count }, (_, index) => ({
    src: `/media/${prefix}-${index}.mp3`, title: `${prefix} 第 ${index + 1} 首`,
    artist: `${prefix} 演奏者`, image: `/media/${prefix}-${index}.jpg`, imageAlt: `${prefix} 封面 ${index + 1}`,
  }));
  const configuration = (prefix: string, count: number, waveformStyle = "bars", showPlayButtonArtwork = true) => ({
    tracks: tracks(prefix, count), waveformStyle, showPlayButtonArtwork,
    waveformColor: "#123456", waveformGradient: "linear-gradient(90deg, #123456, #abcdef)",
    backgroundColor: "#fedcba", backgroundGradient: "linear-gradient(180deg, #fedcba, #654321)",
    play: "播放", pause: "暂停", seek: "定位", seekValueText: "{current} / {duration}",
  });
  const figure = (options: unknown, buttonCount: number) => {
    const root = document.createElement("figure");
    root.dataset.npPlaylist = JSON.stringify(options);
    root.innerHTML = '<div data-np-playlist-player></div><ol></ol>';
    for (let index = 0; index < buttonCount; index++) {
      const item = document.createElement("li");
      item.innerHTML = `<button type="button" data-np-playlist-track><span>第 ${index + 1} 首</span><span class="screen-reader-text" data-np-playlist-action>播放</span></button>`;
      root.querySelector("ol")!.appendChild(item);
    }
    return root;
  };
  const players: { stage: HTMLElement; options: WaveformOptions; handle: WaveformHandle;
    play: ReturnType<typeof vi.fn>; pause: ReturnType<typeof vi.fn>; destroy: ReturnType<typeof vi.fn> }[] = [];
  // 仅替换窄接口；DOM 发现、事件和删除观察均执行实际访客脚本。
  const initWaveformPlayer = vi.fn((stage: HTMLElement, options: WaveformOptions): WaveformHandle => {
    const container = stage.appendChild(document.createElement("div"));
    let playing = options.autoPlay === true;
    const play = vi.fn(() => {
      playing = true;
      container.dispatchEvent(new Event("waveformplayer:play"));
      return Promise.resolve();
    });
    const pause = vi.fn(() => {
      playing = false;
      container.dispatchEvent(new Event("waveformplayer:pause"));
    });
    const instance = { get isPlaying() { return playing; }, play, pause, destroy: vi.fn() };
    const destroy = vi.fn(() => { instance.destroy(); container.remove(); });
    const handle = { container, instance, destroy };
    players.push({ stage, options, handle, play, pause, destroy });
    return handle;
  });
  const buttons = (root: HTMLElement) => Array.from(root.querySelectorAll<HTMLButtonElement>("[data-np-playlist-track]"));
  const current = (root: HTMLElement) => players.filter(player => player.stage === root.querySelector("[data-np-playlist-player]")).at(-1)!;
  const status = (root: HTMLElement, index: number, playing: boolean) => {
    expect(buttons(root).map(button => button.getAttribute("aria-current")))
      .toEqual(buttons(root).map((_, position) => position === index ? "true" : "false"));
    expect(buttons(root).map(button => button.querySelector("[data-np-playlist-action]")!.textContent))
      .toEqual(buttons(root).map((_, position) => position === index && playing ? "暂停" : "播放"));
  };
  const flush = async () => { await new Promise(resolve => setTimeout(resolve, 0)); };
  const firstOptions = configuration("甲", 2);
  const secondOptions = configuration("乙", 3, "line", false);
  const first = figure(firstOptions, 2);
  const second = figure(secondOptions, 3);
  // 失效资料不会挡住同页有效列表，按钮数不符也不能创建半个实例。
  const invalid = [figure(null, 0), figure({}, 0), figure({ tracks: {} }, 1),
    figure({ tracks: [] }, 0), figure({ tracks: [null] }, 1),
    figure({ tracks: ["非法轨道"] }, 1), figure({ tracks: [{ src: 42, title: "标题" }] }, 1),
    figure({ tracks: [{ src: "/media/a.mp3", title: null }] }, 1),
    figure(firstOptions, 1), figure(firstOptions, 3)];
  const badJson = figure({}, 0);
  badJson.dataset.npPlaylist = "{非法 JSON";
  const missingStage = figure(firstOptions, 2);
  missingStage.querySelector("[data-np-playlist-player]")!.remove();
  mount.append(first, ...invalid, badJson, missingStage, second);
  const source = readFileSync(resolve(process.cwd(), "../../src/NetPress.Blocks/Core/playlist.js"), "utf8");
  try {
    // 与 C# 拼接方式相同，播放器入口仅注入私有函数作用域。
    expect(() => runInNewContext(`(function (initWaveformPlayer) {\n${source}\n})(initWaveformPlayer);`, {
      document, MutationObserver: PlaylistObserver, initWaveformPlayer,
    })).not.toThrow();
    expect(initWaveformPlayer).toHaveBeenCalledTimes(2);
    expect(current(first).options).toEqual({
      ...firstOptions.tracks[0], waveformStyle: "bars", showPlayButtonArtwork: true,
      waveformColor: firstOptions.waveformColor, waveformGradient: firstOptions.waveformGradient,
      backgroundColor: firstOptions.backgroundColor, backgroundGradient: firstOptions.backgroundGradient,
      labels: { play: "播放", pause: "暂停", seek: "定位", seekValueText: "{current} / {duration}" },
      autoPlay: false, onEnded: expect.any(Function),
    });
    expect(current(second).options.autoPlay).toBe(false);
    for (const root of [first, second]) {
      status(root, 0, false);
      expect(current(root).play).not.toHaveBeenCalled();
      expect(current(root).handle.instance.isPlaying).toBe(false);
    }

    const originalFirst = current(first);
    const originalSecond = current(second);
    buttons(first)[0]!.click();
    expect(current(first)).toBe(originalFirst);
    expect(originalFirst.play).toHaveBeenCalledTimes(1);
    status(first, 0, true); status(second, 0, false);
    buttons(first)[0]!.click();
    expect(originalFirst.pause).toHaveBeenCalledTimes(1);
    status(first, 0, false);
    expect(initWaveformPlayer).toHaveBeenCalledTimes(2);

    buttons(first)[1]!.click();
    const lastTrack = current(first);
    expect(originalFirst.destroy).toHaveBeenCalledTimes(1);
    expect(lastTrack.options).toMatchObject({ ...firstOptions.tracks[1], autoPlay: true });
    status(first, 1, true);
    expect(current(second)).toBe(originalSecond);
    expect(originalSecond.destroy).not.toHaveBeenCalled();
    status(second, 0, false);
    const countBeforeStale = players.length;
    originalFirst.options.onEnded!();
    expect(players).toHaveLength(countBeforeStale);
    expect(current(first)).toBe(lastTrack);

    // 尾轨结束回到首轨；随后正常结束继续下一轨。
    lastTrack.options.onEnded!();
    expect(lastTrack.destroy).toHaveBeenCalledTimes(1);
    expect(current(first).options).toMatchObject({ src: firstOptions.tracks[0]!.src, autoPlay: true });
    status(first, 0, true);
    const loopedFirst = current(first);
    loopedFirst.options.onEnded!();
    expect(loopedFirst.destroy).toHaveBeenCalledTimes(1);
    expect(current(first).options.src).toBe(firstOptions.tracks[1]!.src);
    status(first, 1, true);

    buttons(second)[2]!.click();
    expect(originalSecond.destroy).toHaveBeenCalledTimes(1);
    status(second, 2, true); status(first, 1, true);
    // 原生播放器自身发出的播放/暂停事件也必须更新读屏文案。
    current(second).handle.instance.pause(); status(second, 2, false);
    await current(second).handle.instance.play(); status(second, 2, true);

    // 同批移走再接回不会销毁或重复绑定按钮。
    const moving = current(first);
    const movedCount = players.length;
    const destination = mount.appendChild(document.createElement("section"));
    first.remove(); destination.appendChild(first);
    await flush();
    expect(moving.destroy).not.toHaveBeenCalled();
    expect(players).toHaveLength(movedCount);
    buttons(first)[1]!.click();
    expect(moving.pause).toHaveBeenCalledTimes(1);
    status(first, 1, false);

    // 删除祖先也须释放子列表，旧按钮与迟到 ended 均失效。
    destination.remove();
    await flush();
    expect(moving.destroy).toHaveBeenCalledTimes(1);
    const removedCount = players.length;
    buttons(first)[0]!.click(); moving.options.onEnded!();
    expect(players).toHaveLength(removedCount);
    expect(current(second).destroy).not.toHaveBeenCalled();
    // 同一 DOM 重新插入获得新实例；此前世代不能干扰新实例。
    mount.appendChild(first);
    await flush();
    expect(players).toHaveLength(removedCount + 1);
    const reinserted = current(first);
    expect(reinserted).not.toBe(moving);
    expect(reinserted.options.autoPlay).toBe(false);
    status(first, 0, false);
    moving.options.onEnded!(); originalFirst.options.onEnded!();
    expect(current(first)).toBe(reinserted);
    expect(players).toHaveLength(removedCount + 1);

    // 后插入的嵌套列表自动发现，六种形状和图片开关完整透传。
    const late = document.createElement("section");
    const shapes = ["bars", "mirror", "line", "blocks", "dots", "seekbar"];
    const laterFigures = shapes.map((shape, index) => {
      const options = configuration(`后插入${index}`, 1, shape, index % 2 === 0);
      const root = figure(options, 1);
      late.appendChild(root);
      return { root, options };
    });
    const lateInvalid = figure({}, 0);
    lateInvalid.dataset.npPlaylist = "";
    late.appendChild(lateInvalid); mount.appendChild(late);
    await flush();
    expect(players).toHaveLength(removedCount + 1 + shapes.length);
    for (const { root, options } of laterFigures) {
      expect(current(root).options).toEqual({
        ...options.tracks[0], waveformStyle: options.waveformStyle, showPlayButtonArtwork: options.showPlayButtonArtwork,
        waveformColor: options.waveformColor, waveformGradient: options.waveformGradient,
        backgroundColor: options.backgroundColor, backgroundGradient: options.backgroundGradient,
        labels: { play: options.play, pause: options.pause, seek: options.seek, seekValueText: options.seekValueText },
        autoPlay: false, onEnded: expect.any(Function),
      });
      status(root, 0, false);
    }
    const secondLast = current(second);
    second.remove(); await flush();
    expect(secondLast.destroy).toHaveBeenCalledTimes(1);
    const afterSecondRemoval = players.length;
    secondLast.options.onEnded!(); buttons(second)[2]!.click();
    expect(players).toHaveLength(afterSecondRemoval);
    expect(reinserted.destroy).not.toHaveBeenCalled();
    mount.remove(); await flush();
    for (const player of players) {
      expect(player.destroy).toHaveBeenCalledTimes(1);
      expect(player.handle.instance.destroy).toHaveBeenCalledTimes(1);
    }
  } finally {
    mount.remove();
    await flush();
    observers.forEach(observer => observer.disconnect());
  }
});
