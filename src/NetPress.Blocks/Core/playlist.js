/* 运行在 AudioPlaylistAssets 的私有作用域；播放器来自同一份原生 ESM 快照。 */
const npPlaylistStates = new WeakMap();

function npPlaylistInit(figure) {
  if (npPlaylistStates.has(figure)) return;
  let options;
  try { options = JSON.parse(figure.dataset.npPlaylist); } catch { return; }
  const tracks = options?.tracks;
  const stage = figure.querySelector('[data-np-playlist-player]');
  const buttons = Array.from(figure.querySelectorAll('[data-np-playlist-track]'));
  if (!stage || !Array.isArray(tracks) || tracks.length === 0 || buttons.length !== tracks.length) return;
  if (tracks.some(track => !track || typeof track !== 'object' || typeof track.src !== 'string' || typeof track.title !== 'string')) return;
  const state = { index: 0, player: null, generation: 0, disposed: false };
  npPlaylistStates.set(figure, state);

  function update() {
    buttons.forEach((button, index) => {
      const current = state.index === index;
      button.setAttribute('aria-current', current ? 'true' : 'false');
      const action = button.querySelector('[data-np-playlist-action]');
      if (action) action.textContent = current && state.player?.instance.isPlaying ? options.pause : options.play;
    });
  }

  function load(index, autoplay) {
    if (state.disposed || !figure.isConnected) return;
    const generation = ++state.generation;
    state.player?.destroy();
    state.player = null;
    state.index = index;
    const track = tracks[index];
    state.player = initWaveformPlayer(stage, {
      src: track.src, title: track.title, artist: track.artist, image: track.image, imageAlt: track.imageAlt,
      waveformColor: options.waveformColor, waveformGradient: options.waveformGradient,
      backgroundColor: options.backgroundColor, backgroundGradient: options.backgroundGradient,
      waveformStyle: options.waveformStyle, showPlayButtonArtwork: options.showPlayButtonArtwork,
      labels: { play: options.play, pause: options.pause, seek: options.seek, seekValueText: options.seekValueText },
      autoPlay: autoplay,
      onEnded() {
        if (!state.disposed && state.generation === generation && figure.isConnected)
          load((state.index + 1) % tracks.length, true);
      },
    });
    state.player.container.addEventListener('waveformplayer:play', update);
    state.player.container.addEventListener('waveformplayer:pause', update);
    update();
  }

  const listeners = buttons.map((button, index) => {
    const click = () => {
      if (state.disposed) return;
      if (index !== state.index) return load(index, true);
      if (state.player?.instance.isPlaying) state.player.instance.pause();
      else state.player?.instance.play()?.catch(() => update());
      update();
    };
    button.addEventListener('click', click);
    return () => button.removeEventListener('click', click);
  });
  state.destroy = () => {
    state.disposed = true;
    state.generation++;
    listeners.forEach(remove => remove());
    state.player?.destroy();
    npPlaylistStates.delete(figure);
  };
  load(0, false);
}

function npPlaylistScan(root) {
  if (root.matches?.('[data-np-playlist]')) npPlaylistInit(root);
  root.querySelectorAll?.('[data-np-playlist]').forEach(npPlaylistInit);
}

npPlaylistScan(document);
new MutationObserver(records => {
  for (const record of records) {
    record.addedNodes.forEach(node => { if (node.nodeType === 1) npPlaylistScan(node); });
    record.removedNodes.forEach(node => {
      if (node.nodeType !== 1 || node.isConnected) return;
      if (node.matches?.('[data-np-playlist]')) npPlaylistStates.get(node)?.destroy();
      node.querySelectorAll?.('[data-np-playlist]').forEach(figure => { if (!figure.isConnected) npPlaylistStates.get(figure)?.destroy(); });
    });
  }
}).observe(document.documentElement, { childList: true, subtree: true });
