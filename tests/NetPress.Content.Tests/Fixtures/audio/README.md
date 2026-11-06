# 原创音频测试夹具

所有音频由本机 FFmpeg 生成的 0.25 秒单声道 44.1 kHz 正弦波构成，不含第三方录音。`tone.*` 为 440 Hz；`second.mp3` 为 660 Hz。除无标签 ADTS AAC 外，均写入中文标题「音频场景」（第二 MP3 为「第二音频」）、艺术家「测试艺术家」、专辑「原创测试专辑」。MP3 / FLAC / Ogg / M4A 内嵌同一张 16×16 原创纯色 PNG，WAV 使用 RIFF INFO 标签，无封面。两份 MP3 音频数据不同、封面字节相同，专用于验证 SHA-256 复用。

测试只读取已提交的文件，不调用 FFmpeg、不访问外部服务。以下 Python 3 脚本可在仓库根目录重新生成；FFmpeg 仅用于维护夹具，路径可按环境修改。生成器使用 `subprocess` 参数数组，中文标签直接传递 UTF-8，不经控制台编码转换。

```python
from pathlib import Path
import subprocess, struct, base64
p = Path('tests/NetPress.Content.Tests/Fixtures/audio')
p.mkdir(parents=True, exist_ok=True)
f = 'C:/Program Files/ffmpeg/bin/ffmpeg.exe'
def run(args):
    subprocess.run([f, '-hide_banner', '-loglevel', 'error', '-y'] + args,
                   check=True)
run(['-f', 'lavfi', '-i', 'color=c=0x3264a8:s=16x16:d=0.04',
     '-frames:v', '1', str(p / 'cover.png')])
cover = (p / 'cover.png').read_bytes()
picture = (struct.pack('>II', 3, 9) + b'image/png' + struct.pack('>I', 0)
           + struct.pack('>IIIII', 16, 16, 24, 0, len(cover)) + cover)
for ext, codec in [('mp3', 'libmp3lame'), ('flac', 'flac'),
                   ('ogg', 'libvorbis'), ('m4a', 'aac'),
                   ('wav', 'pcm_s16le'), ('aac', 'aac')]:
    args = ['-f', 'lavfi', '-i',
            'sine=frequency=440:duration=0.25:sample_rate=44100']
    if ext in ('mp3', 'flac', 'm4a'):
        args += ['-i', str(p / 'cover.png'), '-map', '0:a', '-map', '1:v',
                 '-c:v', 'copy', '-disposition:v', 'attached_pic']
    args += ['-c:a', codec]
    if ext != 'aac':
        args += ['-metadata', 'title=音频场景', '-metadata', 'artist=测试艺术家',
                 '-metadata', 'album=原创测试专辑']
    if ext == 'mp3':
        args += ['-id3v2_version', '3']
    if ext == 'ogg':
        args += ['-metadata', 'METADATA_BLOCK_PICTURE='
                 + base64.b64encode(picture).decode()]
    run(args + [str(p / ('tone.' + ext))])
run(['-f', 'lavfi', '-i', 'sine=frequency=660:duration=0.25:sample_rate=44100',
     '-i', str(p / 'cover.png'), '-map', '0:a', '-map', '1:v',
     '-c:a', 'libmp3lame', '-c:v', 'copy', '-disposition:v', 'attached_pic',
     '-id3v2_version', '3', '-metadata', 'title=第二音频',
     '-metadata', 'artist=测试艺术家', '-metadata', 'album=原创测试专辑',
     str(p / 'second.mp3')])
```

当前使用 FFmpeg 6.0。文件总计 52,675 字节（README 除外）：

| 文件 | 字节 |
| --- | ---: |
| cover.png | 100 |
| rollback-cover.png | 100 |
| rollback.mp3 | 2722 |
| tone.mp3 | 2722 |
| second.mp3 | 2722 |
| tone.flac | 11653 |
| tone.ogg | 4335 |
| tone.m4a | 3565 |
| tone.wav | 22202 |
| tone.aac | 2554 |

`rollback.mp3` 使用不同封面，确保内容否决场景实际创建了新封面，不会借用已入库的图片。生成命令（接续上面的 Python 变量）：

```python
run(['-f', 'lavfi', '-i', 'color=c=0xa83264:s=16x16:d=0.04',
     '-frames:v', '1', str(p / 'rollback-cover.png')])
run(['-f', 'lavfi', '-i', 'sine=frequency=880:duration=0.25:sample_rate=44100',
     '-i', str(p / 'rollback-cover.png'), '-map', '0:a', '-map', '1:v',
     '-c:a', 'libmp3lame', '-c:v', 'copy', '-disposition:v', 'attached_pic',
     '-id3v2_version', '3', '-metadata', 'title=音频场景',
     '-metadata', 'artist=测试艺术家', '-metadata', 'album=原创测试专辑',
     str(p / 'rollback.mp3')])
```

损坏标签场景在内存中复制真实 MP3，仅修改第一个 ID3v2.3 帧的长度声明；真实 MPEG 帧与原件字节仍被存储。封面失败通过包装真实 Skia 解码器注入一次 IOException，封面否决通过本地测试插件模拟，不修改夹具。

## B3 音频资料与原生允许类型

`metadata.mp3` 从原 `tone.mp3` 保留音频及同一封面，以流复制加入年份 2024、曲目 3/12 和流派「原创流派」；原六格式夹具不改。`tone.wma`、`tone.mka`、`tone.ra` 分别从原 WAV/FLAC 用 WMAv2、FLAC 流复制、RealAudio 14.4 编码，ffprobe 已确认实际音轨。四文件共约 15 KB。维护命令（测试不调用）：

```text
ffmpeg -i tone.mp3 -map 0 -c copy -metadata date=2024 -metadata year=2024 -metadata track=3/12 -metadata genre=原创流派 metadata.mp3
ffmpeg -i tone.wav -c:a wmav2 tone.wma
ffmpeg -i tone.flac -map 0:a -c:a copy tone.mka
ffmpeg -i tone.wav -c:a real_144 -ar 8000 -ac 1 -f rm tone.ra
```

`tone.mid` 为手工构造的标准格式 0 MIDI：一个 60 号音符、96 tick 后停止，并含结束标记；不是只放魔数的伪样本。`tone.ram`、`tone.wax` 是合法文本播放列表，仅引用保留域 example.invalid。上传方只保存列表，不请求列表中的远端地址。

新格式场景核类型识别、音频筛选和字节保存；不把容器识别、允许上传或 ffprobe 结果当作浏览器解码及全部标签支持的证据。
