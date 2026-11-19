import { afterEach, expect, it, vi } from "vitest";
import type { MountContext } from "../context";
import { createMediaService, nullMediaService } from "./service";

afterEach(() => {
  delete window.npui;
});

it("音频资料经查询、上传、选择与缓存保留，忽略非法时长和封面类型字段", async () => {
  const context: MountContext = {
    apiBase: "/api/v1",
    csrf: { header: "X-CSRF", token: "t" },
    user: { id: 1, name: "编辑", capabilities: ["media:upload"] },
    locale: "zh-CN",
    page: { url: "/", title: "", pluginId: "" },
  };
  const artwork = { id: 8, url: "/cover.jpg", alt: "封面", width: 600, height: 600 };
  const audio = {
    id: 7,
    url: "/song.mp3",
    title: "歌曲",
    alt: "",
    fileName: "song.mp3",
    mimeType: "audio/mpeg",
    width: null,
    height: null,
    artist: "歌手",
    album: "专辑",
    durationSeconds: 125.5,
    artwork: { ...artwork, mimeType: "audio/mpeg" },
  };
  const fetcher = vi.fn(async () => new Response(JSON.stringify(audio), { status: 200 }));
  const service = createMediaService(context, fetcher);
  const changed = vi.fn();
  service.changes!.addEventListener("change", changed);
  const expected = { artist: "歌手", album: "专辑", durationSeconds: 125.5, artwork };
  expect(await service.get(7)).toMatchObject(expected);
  expect(await service.upload(new File(["audio"], "song.mp3"))).toMatchObject(expected);
  window.npui = {
    pickMedia: async () => [
      { ...audio, width: undefined, height: undefined, artist: "新歌手", align: "none" },
    ],
  };
  expect(await service.pick()).toMatchObject([{ ...expected, artist: "新歌手" }]);
  const cached = await service.get(7);
  expect(cached).toMatchObject({ ...expected, artist: "新歌手" });
  expect(cached?.display).toBeUndefined();
  expect(fetcher).toHaveBeenCalledTimes(2);
  expect(changed).toHaveBeenCalledTimes(2);
  window.npui = { pickMedia: async () => null };
  expect(await service.pick()).toBeNull();
  expect(changed).toHaveBeenCalledTimes(3);
  // 媒体窗口取消前可能已删改附件，原先选中的元数据也应重新查询。
  expect((await service.get(7))?.artist).toBe("歌手");
  expect(fetcher).toHaveBeenCalledTimes(3);
  window.npui = { pickMedia: async () => [{ ...audio, width: undefined, height: undefined, artist: "新歌手" }] };
  expect((await nullMediaService.pick())?.[0]).toMatchObject({ ...expected, artist: "新歌手" });
  for (const durationSeconds of [0, -1, NaN, Infinity]) {
    window.npui = {
      pickMedia: async () => [
        {
          ...audio,
          width: undefined,
          height: undefined,
          durationSeconds,
          artwork: { id: -1, url: "/bad", alt: "" },
        },
      ],
    };
    const selected = (await nullMediaService.pick())?.[0];
    expect(selected?.durationSeconds).toBeUndefined();
    expect(selected?.artwork).toBeUndefined();
  }
  const emptyService = createMediaService(
    context,
    async () =>
      new Response(
        JSON.stringify({
          ...audio,
          artist: null,
          album: null,
          durationSeconds: null,
          artwork: null,
        }),
      ),
  );
  expect(await emptyService.get(7)).toMatchObject({
    artist: undefined,
    album: undefined,
    durationSeconds: undefined,
    artwork: undefined,
  });
});
