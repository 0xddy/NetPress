/* 经典简码只适配原生 MediaElement，不加载远端 renderer 或改写保存内容。 */
(function () {
    'use strict';
    var key = Symbol.for('netpress.legacyMedia');
    if (window[key]) { window[key](); return; }
    var instances = new Map();
    var selector = '[data-np-legacy-media]';

    function safeUrl(value) {
        if (typeof value !== 'string' || !value.trim() || /[\u0000-\u001f\u007f]/.test(value)) return null;
        try {
            var url = new URL(value, document.baseURI);
            return /^(https?:)$/.test(url.protocol) ? value : null;
        } catch (_) { return null; }
    }
    function text(parent, tag, className, value) {
        var node = document.createElement(tag);
        node.className = className;
        node.textContent = typeof value === 'string' ? value : '';
        parent.appendChild(node);
        return node;
    }
    function metadata(root) {
        var script = root.querySelector('script.wp-playlist-script[type="application/json"]');
        if (!script) return null;
        try {
            var data = JSON.parse(script.textContent);
            if (!data || !['audio', 'video'].includes(data.type) || !Array.isArray(data.tracks) || !data.tracks.length) return null;
            // 任意坏轨道都拒绝增强；不把不安全链接交给播放器或伪装成有效曲目。
            if (data.tracks.some(function (track) { return !track || !safeUrl(track.src) || typeof track.type !== 'string' || (track.type && !/^(audio|video)\/[a-z0-9.+-]+$/i.test(track.type)); })) return null;
            return data;
        } catch (_) { return null; }
    }
    function format(track) {
        return track.type + ':' + new URL(track.src, document.baseURI).pathname.split('.').pop().toLowerCase();
    }
    function Controller(root, data, media) {
        var self = this;
        this.root = root;
        this.data = data;
        this.media = media;
        this.index = 0;
        this.rows = [];
        this.generated = [];
        this.disposed = false;
        this.generation = 0;
        this.ended = function () { self.select((self.index + 1) % data.tracks.length); };
        this.click = function (event) {
            var item = event.target.closest('.wp-playlist-item, .wp-playlist-next, .wp-playlist-prev');
            if (!item || !root.contains(item)) return;
            var index = self.rows.indexOf(item);
            if (index < 0 && item.matches('.wp-playlist-next')) index = (self.index + 1) % data.tracks.length;
            if (index < 0 && item.matches('.wp-playlist-prev')) index = (self.index + data.tracks.length - 1) % data.tracks.length;
            if (index < 0) return;
            event.preventDefault();
            self.select(index);
        };
        if (data) {
            root.addEventListener('click', this.click);
            if (data.type === 'audio') {
                this.current = text(root, 'div', 'wp-playlist-current-item', '');
                root.insertBefore(this.current, media);
                this.generated.push(this.current);
            }
            if (data.tracklist) {
                var list = text(root, 'div', 'wp-playlist-tracks', '');
                this.generated.push(list);
                data.tracks.forEach(function (track, index) {
                    var row = text(list, 'div', 'wp-playlist-item', '');
                    var link = text(row, 'a', 'wp-playlist-caption', '');
                    link.href = safeUrl(track.src);
                    if (data.tracknumbers) text(link, 'span', 'wp-playlist-item-number', (index + 1) + '. ');
                    text(link, 'span', 'wp-playlist-item-title', track.title);
                    if (data.artists && track.artist) text(link, 'span', 'wp-playlist-item-artist', ' — ' + track.artist);
                    text(row, 'div', 'wp-playlist-item-length', track.length);
                    self.rows.push(row);
                });
            }
            this.source();
            this.render();
        }
        this.build(false);
    }
    Controller.prototype.source = function () {
        var track = this.data.tracks[this.index];
        this.media.setAttribute('src', track.src);
        if (track.type) this.media.setAttribute('type', track.type);
        else this.media.removeAttribute('type');
        // remove() 会恢复旧 source 标签；切换时只保留当前曲目。
        this.media.querySelectorAll('source').forEach(function (source) { source.remove(); });
    };
    Controller.prototype.render = function () {
        var data = this.data, track = data.tracks[this.index];
        this.rows.forEach(function (row, index) {
            row.classList.toggle('wp-playlist-playing', index === this.index);
            var link = row.querySelector('a');
            if (index === this.index) link.setAttribute('aria-current', 'true');
            else link.removeAttribute('aria-current');
        }, this);
        var image = data.images && safeUrl(track.image);
        if (data.type === 'video') {
            if (image && !image.includes('wp-includes/images/media/video.svg')) this.media.setAttribute('poster', image);
            else this.media.removeAttribute('poster');
            if (this.player && typeof this.player.setPoster === 'function') this.player.setPoster(image || '');
            return;
        }
        this.current.replaceChildren();
        if (image) {
            var img = document.createElement('img');
            img.src = image;
            img.alt = '';
            this.current.appendChild(img);
        }
        var caption = text(this.current, 'span', 'wp-playlist-caption', '');
        text(caption, 'span', 'wp-playlist-item-meta wp-playlist-item-title', track.title);
        if (track.album) text(caption, 'span', 'wp-playlist-item-meta wp-playlist-item-album', track.album);
        if (track.artist) text(caption, 'span', 'wp-playlist-item-meta wp-playlist-item-artist', track.artist);
    };
    Controller.prototype.release = function () {
        this.generation++;
        if (this.api && this.data) this.api.removeEventListener('ended', this.ended);
        this.api = null;
        var player = this.player;
        this.player = null;
        if (player) {
            try { player.pause(); } catch (_) { /* 已失效的 renderer 仍须释放。 */ }
            try { player.remove(); } catch (_) { /* 继续恢复原生控件。 */ }
        }
        var restored = this.root.querySelector(this.data ? this.data.type : 'audio,video');
        if (restored) this.media = restored;
        this.media.controls = true;
    };
    Controller.prototype.build = function (play) {
        var self = this, generation = ++this.generation;
        var snapshot = this.media.cloneNode(true);
        var options = Object.assign({}, window._wpmejsSettings || {}, {
            classPrefix: 'mejs-', renderers: ['html5'], audioWidth: '100%', videoWidth: '100%',
            pauseOtherPlayers: false, ignorePauseOtherPlayersOption: true,
            features: ['playpause', 'current', 'progress', 'duration', 'volume'].concat(this.media.tagName === 'VIDEO' ? ['fullscreen'] : []),
            success: function (api) {
                if (self.disposed || generation !== self.generation) return;
                self.api = api;
                if (self.data) api.addEventListener('ended', self.ended);
                if (play) self.play();
            },
        });
        try {
            // 使用 MediaElement 的既有语言 API；已有站点字典优先，无字典时由其回退。
            var locale = document.documentElement.lang;
            if (window.mejs && window.mejs.i18n && /^[a-z]{2,3}([-_][a-z]{2})?$/i.test(locale)) window.mejs.i18n.language(locale);
            this.player = new window.MediaElementPlayer(this.media, options);
        } catch (_) {
            this.release();
            var container = this.media.closest('.mejs-container');
            if (container && this.root.contains(container)) container.replaceWith(snapshot);
            else if (this.root.contains(this.media)) this.media.replaceWith(snapshot);
            else this.root.appendChild(snapshot);
            this.media = snapshot;
            this.media.controls = true;
        }
    };
    Controller.prototype.play = function () {
        if (!this.api || this.disposed) return;
        var track = this.data.tracks[this.index];
        this.render();
        try {
            this.api.setSrc(track.type ? [{ src: track.src, type: track.type }] : track.src);
            this.api.load();
            var pending = this.api.play();
            // 自动播放被浏览器拒绝时保持真实的暂停/错误状态。
            if (pending && typeof pending.catch === 'function') pending.catch(function () {});
        } catch (_) { /* 原生错误层与 HTML5 回退保留解码失败信息。 */ }
    };
    Controller.prototype.select = function (index) {
        if (this.disposed) return;
        var before = format(this.data.tracks[this.index]);
        this.index = index;
        var rebuild = before !== format(this.data.tracks[index]);
        var focused = this.root.contains(document.activeElement) && document.activeElement.closest('.mejs-controls');
        if (rebuild || !this.api) {
            this.release();
            this.source();
            this.render();
            this.build(true);
            if (focused) {
                var button = this.root.querySelector('.mejs-playpause-button button');
                if (button) button.focus();
            }
        } else {
            try { this.api.pause(); } catch (_) { /* 仍允许用户切换失效轨道。 */ }
            this.source();
            this.play();
        }
    };
    Controller.prototype.dispose = function () {
        this.disposed = true;
        this.root.removeEventListener('click', this.click);
        this.release();
        this.generated.forEach(function (node) { node.remove(); });
    };
    function initialize() {
        // 整个文档一次观察，移动节点不销毁；替换或删除只清理该实例。
        instances.forEach(function (controller, root) {
            if (!root.isConnected || !root.contains(controller.media)) {
                controller.dispose();
                instances.delete(root);
            }
        });
        if (typeof window.MediaElementPlayer !== 'function') return;
        document.querySelectorAll(selector).forEach(function (root) {
            if (instances.has(root)) return;
            var playlist = root.dataset.npLegacyMedia === 'playlist';
            var data = playlist ? metadata(root) : null;
            if (playlist && !data) return;
            var kind = data ? data.type : root.dataset.npLegacyMedia;
            if (!['audio', 'video'].includes(kind)) return;
            var media = root.querySelector(kind);
            if (!media || !safeUrl(media.getAttribute('src'))) return;
            var controller = new Controller(root, data, media);
            instances.set(root, controller);
        });
    }
    window[key] = initialize;
    document.addEventListener('netpress:content-updated', initialize);
    var observer = new MutationObserver(initialize);
    observer.observe(document.documentElement, { childList: true, subtree: true });
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', initialize, { once: true });
    else initialize();
}());
