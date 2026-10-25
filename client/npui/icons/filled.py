"""
画 NP/UI 的实心图标（后台左侧菜单与管理栏用，照 WordPress Dashicons 的样子自己画，不抄它的路径）：20 网格、
单色实心、evenodd 挖洞。用法：python -I filled.py（在 client/npui/icons 下）→ 写回 icons.json 的 "filled" 段，
再跑 node scripts/icons.mjs 生成 C#。改了这里要重新跑两步。

每个图标由几段子路径拼成；子路径之间不重叠（evenodd 下重叠会挖成洞），洞完整落在实心块里。
斜放的图标（图钉、刷子、插头、扳手）先竖着画，再绕中心转 45°。
"""
import json
import math
import pathlib

HERE = pathlib.Path(__file__).parent


def fmt(v):
    s = f"{v:.2f}".rstrip("0").rstrip(".")
    return "0" if s in ("-0", "") else s


class P:
    """绝对坐标的路径：M / L / A / C / Z，最后可整体旋转。"""

    def __init__(self):
        self.cmds = []

    def m(self, x, y):
        self.cmds.append(("M", [(x, y)]))
        return self

    def l(self, *pts):
        for x, y in pts:
            self.cmds.append(("L", [(x, y)]))
        return self

    def a(self, r, large, sweep, x, y):
        self.cmds.append(("A", [r, large, sweep, (x, y)]))
        return self

    def c(self, x1, y1, x2, y2, x, y):
        self.cmds.append(("C", [(x1, y1), (x2, y2), (x, y)]))
        return self

    def z(self):
        self.cmds.append(("Z", []))
        return self

    def rotated(self, deg, cx=10, cy=10):
        t = math.radians(deg)
        cos, sin = math.cos(t), math.sin(t)

        def rot(p):
            x, y = p
            return (cx + (x - cx) * cos - (y - cy) * sin, cy + (x - cx) * sin + (y - cy) * cos)

        out = P()
        for op, args in self.cmds:
            if op == "A":
                out.cmds.append((op, [args[0], args[1], args[2], rot(args[3])]))
            else:
                out.cmds.append((op, [rot(p) for p in args]))
        return out

    def d(self):
        parts = []
        for op, args in self.cmds:
            if op == "Z":
                parts.append("Z")
            elif op == "A":
                r, large, sweep, (x, y) = args
                parts.append(f"A{fmt(r)} {fmt(r)} 0 {large} {sweep} {fmt(x)} {fmt(y)}")
            else:
                parts.append(op + " ".join(f"{fmt(x)} {fmt(y)}" for x, y in args))
        return "".join(parts)


def rect(x1, y1, x2, y2, r=0.0):
    p = P()
    if r <= 0:
        return p.m(x1, y1).l((x2, y1), (x2, y2), (x1, y2)).z()
    return (p.m(x1 + r, y1).l((x2 - r, y1)).a(r, 0, 1, x2, y1 + r).l((x2, y2 - r)).a(r, 0, 1, x2 - r, y2)
            .l((x1 + r, y2)).a(r, 0, 1, x1, y2 - r).l((x1, y1 + r)).a(r, 0, 1, x1 + r, y1).z())


def circle(cx, cy, r):
    return P().m(cx - r, cy).a(r, 1, 0, cx + r, cy).a(r, 1, 0, cx - r, cy).z()


def poly(*pts):
    p = P().m(*pts[0])
    p.l(*pts[1:])
    return p.z()


def join(*paths):
    return "".join(p.d() for p in paths)


def at(cx, cy, r, deg):
    t = math.radians(deg)
    return (cx + r * math.cos(t), cy - r * math.sin(t))


icons = {}

# 仪表盘：半圆表盘，五个刻度孔 + 指针孔 + 表心
cx, cy = 10, 12.6
dial = P().m(1.6, 16).a(8.6, 1, 1, 18.4, 16).z()  # 下沿平的大半圆
ticks = [circle(*at(cx, cy, 6.1, d), 0.85) for d in (180, 135, 90, 45, 0)]
hub = circle(cx, cy, 1.7)
needle = poly(at(cx, cy, 2.2, 52), at(cx, cy, 6.4, 62), at(cx, cy, 2.2, 72))
icons["dashboard"] = join(dial, *ticks, hub, needle)

# 文章：图钉（竖着画再顺时针转 45°）
pin = [
    rect(6.2, 1.2, 13.8, 3.4, 0.6),            # 钉帽
    poly((7.2, 3.4), (12.8, 3.4), (12, 8.6), (8, 8.6)),   # 钉身
    rect(4.6, 8.6, 15.4, 10.6, 0.5),           # 托盘
    poly((9.2, 10.6), (10.8, 10.6), (10, 18.6)),          # 针
]
icons["posts"] = join(*[p.rotated(45) for p in pin])

# 媒体：左上相机 + 右下八分音符
camera = (P().m(2.6, 4.4).l((5.2, 4.4), (6.2, 2.6), (9.8, 2.6), (10.8, 4.4), (12.4, 4.4))
          .a(1, 0, 1, 13.4, 5.4).l((13.4, 10.6)).a(1, 0, 1, 12.4, 11.6).l((2.6, 11.6))
          .a(1, 0, 1, 1.6, 10.6).l((1.6, 5.4)).a(1, 0, 1, 2.6, 4.4).z())
lens = circle(7.5, 8, 2.3)
note_stem = rect(16.2, 9.2, 17.6, 16.6)
note_flag = poly((17.6, 9.2), (19.4, 10.4), (19.4, 12.2), (17.6, 11.2))
note_head = P().m(12.6, 16.8).a(2.2, 1, 0, 17, 16.8).a(2.2, 1, 0, 12.6, 16.8).z()
icons["media"] = join(camera, lens, note_head, note_stem, note_flag)

# 页面：两张叠着的纸，后面那张只露出 L 形的一条
front = rect(7.4, 2.4, 16.6, 14.2, 0.6)
back = poly((3.4, 5.8), (5.8, 5.8), (5.8, 15.8), (13.4, 15.8), (13.4, 17.6), (3.4, 17.6))
icons["pages"] = join(front, back)

# 评论：方圆角气泡，左下一个尾巴
bubble = (P().m(4.2, 2.6).l((15.8, 2.6)).a(1.6, 0, 1, 17.4, 4.2).l((17.4, 11.2)).a(1.6, 0, 1, 15.8, 12.8)
          .l((10.4, 12.8), (6.2, 17.4), (6.2, 12.8), (4.2, 12.8)).a(1.6, 0, 1, 2.6, 11.2).l((2.6, 4.2))
          .a(1.6, 0, 1, 4.2, 2.6).z())
icons["comments"] = bubble.d()

# 外观：刷子（竖着画，扁平刷头朝上、顶边斜切，再顺时针转 45°）
brush = [
    P().m(7.4, 9.2).l((6, 3.2)).c(6.4, 1.6, 9.6, 0.6, 14.2, 0.8).l((12.6, 9.2)).z(),
    rect(7.2, 9.9, 12.8, 11.9, 0.4),            # 金属箍
    P().m(9.1, 11.9).l((10.9, 11.9), (10.9, 18.2)).a(0.9, 0, 1, 9.1, 18.2).z(),  # 柄
]
icons["appearance"] = join(*[p.rotated(45) for p in brush])

# 插件：插头（竖着画，插脚朝上，再顺时针转 45°）
plug = [
    rect(7, 0.8, 8.6, 5.2, 0.4),
    rect(11.4, 0.8, 13, 5.2, 0.4),
    P().m(5, 5.6).l((15, 5.6), (15, 9)).c(15, 11.8, 12.9, 13.6, 10.8, 13.8).l((10.8, 15)).l((9.2, 15)).l((9.2, 13.8))
    .c(7.1, 13.6, 5, 11.8, 5, 9).z(),
    P().m(9.4, 15.6).l((10.6, 15.6), (10.6, 18.4)).a(0.6, 0, 1, 9.4, 18.4).z(),
]
icons["plugins"] = join(*[p.rotated(45) for p in plug])

# 用户：半身像
head = circle(10, 6.4, 3.7)
shoulders = P().m(2.8, 17.6).c(2.8, 13.4, 5.9, 11.2, 10, 11.2).c(14.1, 11.2, 17.2, 13.4, 17.2, 17.6).z()
icons["users"] = join(head, shoulders)

# 工具：扳手（竖着画，开口朝上，再顺时针转 45°）
r = 4.3
hx, hy = 10, 5.6
def on_head(x):
    return hy + math.sqrt(r * r - (x - hx) ** 2)
wrench = (P().m(8.9, hy - math.sqrt(r * r - 1.1 ** 2))
          .a(r, 0, 0, 8.9, on_head(8.9))  # 左半个钳口往下绕
          .l((8.9, 17.3)).a(1.1, 0, 0, 11.1, 17.3)
          .l((11.1, on_head(11.1)))
          .a(r, 0, 0, 11.1, hy - math.sqrt(r * r - 1.1 ** 2))
          .l((11.1, 5.4), (8.9, 5.4)).z())
icons["tools"] = wrench.rotated(45).d()

# 设置：圆角方块，三根竖滑轨（洞）各带一个滑块（洞）；滑轨在滑块处断开，避免重叠
box = rect(2.4, 2.4, 17.6, 17.6, 1.4)
holes = []
for x, knob in ((6.2, 12.6), (10, 6.8), (13.8, 10.8)):
    holes.append(rect(x - 0.55, 4.6, x + 0.55, knob - 1.1))
    holes.append(rect(x - 1.9, knob - 1.1, x + 1.9, knob + 1.1, 0.3))
    holes.append(rect(x - 0.55, knob + 1.1, x + 0.55, 15.4))
icons["settings"] = join(box, *holes)

# 收起菜单：实心圆 + 向左的三角洞
icons["collapse"] = join(circle(10, 10, 8.2), poly((7, 10), (12.2, 6.4), (12.2, 13.6)))

# 日历（插件「活动」）：顶部两个挂环、表头实心、下面 2×3 个格子洞
cal = rect(2.6, 3.6, 17.4, 17.4, 1.2)
rings = [rect(5.6, 1.6, 7.2, 5.2, 0.4), rect(12.8, 1.6, 14.4, 5.2, 0.4)]
cells = [rect(x, y, x + 2.6, y + 2.4) for y in (8.6, 12.8) for x in (4.4, 8.7, 13)]
icons["calendar"] = join(cal, *cells) + join(*rings)

# 管理栏：主页（房子 + 门洞）
house = poly((10, 2.2), (18.4, 9.6), (16, 9.6), (16, 17.4), (4, 17.4), (4, 9.6), (1.6, 9.6))
door = rect(8.4, 11.6, 11.6, 17.4)
icons["home"] = join(house, door)

# 管理栏：更新（两段顺时针的粗弧，末端各一个箭头）
def arc_arrow(start, end):
    ro, ri = 7.6, 5.4
    p = P().m(*at(10, 10, ro, start)).a(ro, 0, 1, *at(10, 10, ro, end))
    p.l(at(10, 10, ro + 1.7, end), at(10, 10, (ro + ri) / 2, end - 30), at(10, 10, ri - 1.7, end), at(10, 10, ri, end))
    p.a(ri, 0, 0, *at(10, 10, ri, start)).z()
    return p
icons["refresh"] = join(arc_arrow(165, 25), arc_arrow(-15, -155))

# 管理栏：搜索（镜框环 + 斜柄）
ring_outer = circle(8.4, 8.4, 6)
ring_inner = circle(8.4, 8.4, 4)
handle = rect(-1.2, 0, 1.2, 6.4, 1.1)
handle_rot = P()
t = math.radians(-45)
for op, args in handle.cmds:
    def place(pt):
        x, y = pt
        return (12.6 + x * math.cos(t) - y * math.sin(t), 12.6 + x * math.sin(t) + y * math.cos(t))
    if op == "A":
        handle_rot.cmds.append((op, [args[0], args[1], args[2], place(args[3])]))
    else:
        handle_rot.cmds.append((op, [place(p) for p in args]))
icons["search"] = join(ring_outer, ring_inner, handle_rot)

# 管理栏：新建（粗加号）
icons["plus"] = poly((8.8, 3.4), (11.2, 3.4), (11.2, 8.8), (16.6, 8.8), (16.6, 11.2), (11.2, 11.2), (11.2, 16.6),
                     (8.8, 16.6), (8.8, 11.2), (3.4, 11.2), (3.4, 8.8), (8.8, 8.8)).d()

# 「显示选项」标签上的小三角
icons["caret-down"] = poly((5.5, 7.5), (14.5, 7.5), (10, 12.5)).d()

# 手机版管理栏：菜单（三道横杠）
icons["list"] = join(rect(2.4, 4, 17.6, 6.2, 0.4), rect(2.4, 8.9, 17.6, 11.1, 0.4), rect(2.4, 13.8, 17.6, 16, 0.4))

# 「显示选项」展开后的小三角、编辑框头部的开合三角
icons["caret-up"] = poly((5.5, 12.5), (14.5, 12.5), (10, 7.5)).d()

# 编辑框的上移 / 下移：粗折线箭头
icons["arrow-up-alt2"] = poly((10, 5.6), (16.6, 12.2), (15, 13.8), (10, 8.8), (5, 13.8), (3.4, 12.2)).d()
icons["arrow-down-alt2"] = poly((10, 14.4), (16.6, 7.8), (15, 6.2), (10, 11.2), (5, 6.2), (3.4, 7.8)).d()

# ───────── 经典编辑器（照 WordPress 的 TinyMCE 工具条，自画） ─────────
# 无序列表：三个圆点 + 三道横线
icons["editor-ul"] = join(circle(4.2, 5, 1.5), circle(4.2, 10, 1.5), circle(4.2, 15, 1.5),
                          rect(7.4, 4.2, 17.4, 5.8), rect(7.4, 9.2, 17.4, 10.8), rect(7.4, 14.2, 17.4, 15.8))
# 有序列表：小号 1 2 3 + 三道横线
one = poly((3.2, 3.6), (4.4, 2.6), (5.2, 2.6), (5.2, 7.2), (4.2, 7.2), (4.2, 4), (3.6, 4.4))
two = poly((2.8, 7.8), (5.4, 7.8), (5.4, 10.4), (3.8, 10.4), (3.8, 11.4), (5.6, 11.4), (5.6, 12.4), (2.8, 12.4), (2.8, 9.6), (4.4, 9.6), (4.4, 8.8), (2.8, 8.8))
three = poly((2.8, 13), (5.4, 13), (5.4, 17.6), (2.8, 17.6), (2.8, 16.6), (4.4, 16.6), (4.4, 15.7), (3.2, 15.7), (3.2, 14.9), (4.4, 14.9), (4.4, 14), (2.8, 14))
icons["editor-ol"] = join(one, two, three, rect(7.4, 4.2, 17.4, 5.8), rect(7.4, 9.2, 17.4, 10.8), rect(7.4, 14.2, 17.4, 15.8))
# 引用：两个「66」
def quote_mark(x):
    return (P().m(x, 11.8).a(2.7, 1, 0, x + 2.7, 9.1).c(x + 2.7, 7.3, x + 3.6, 6, x + 5.2, 5.2)
            .l((x + 4.6, 4)).c(x + 1.8, 5.2, x, 7.8, x, 11.8).z())
icons["editor-quote"] = join(quote_mark(2.4), quote_mark(10.4))
# 对齐：四道横线，短线靠左 / 居中 / 靠右
def align(short_x1, short_x2):
    return join(rect(2.6, 3.6, 17.4, 5.2), rect(short_x1, 7.6, short_x2, 9.2), rect(2.6, 11.6, 17.4, 13.2), rect(short_x1, 15.6, short_x2, 17.2))
icons["editor-alignleft"] = align(2.6, 12.4)
icons["editor-aligncenter"] = align(5.6, 14.4)
icons["editor-alignright"] = align(7.6, 17.4)
# 链接：两个相对的 C 形环 + 中间一根横杆，转 -45°
left_c = (P().m(8.2, 6.8).l((5.4, 6.8)).a(3.2, 0, 0, 5.4, 13.2).l((8.2, 13.2), (8.2, 11.6), (5.4, 11.6))
          .a(1.6, 0, 1, 5.4, 8.4).l((8.2, 8.4)).z())
right_c = (P().m(11.8, 6.8).l((14.6, 6.8)).a(3.2, 0, 1, 14.6, 13.2).l((11.8, 13.2), (11.8, 11.6), (14.6, 11.6))
           .a(1.6, 0, 0, 14.6, 8.4).l((11.8, 8.4)).z())
bar = rect(6.8, 9.25, 13.2, 10.75)
icons["editor-link"] = join(*[p.rotated(-45) for p in (left_c, right_c, bar)])
# 插入「阅读更多」：上下两块 + 中间一行虚线
icons["editor-more"] = join(rect(2.6, 2.6, 17.4, 8), *[rect(x, 9.3, x + 2, 10.7) for x in (2.6, 5.8, 9, 12.2, 15.4)], rect(2.6, 12, 17.4, 17.4))
# 工具栏开关：键盘
board_outer = rect(1.8, 4.2, 18.2, 15.8, 1)
board_inner = rect(3, 5.4, 17, 14.6)
keys = [rect(x, y, x + 1.6, y + 1.6) for y in (6.6, 9.2) for x in (4.2, 6.9, 9.6, 12.3, 15)] + [rect(6.9, 11.8, 13.1, 13.4)]
icons["editor-kitchensink"] = join(board_outer, board_inner, *keys)
# 全屏：四角的箭头三角
icons["editor-expand"] = join(poly((2.4, 2.4), (8.2, 2.4), (2.4, 8.2)), poly((17.6, 2.4), (11.8, 2.4), (17.6, 8.2)),
                              poly((2.4, 17.6), (2.4, 11.8), (8.2, 17.6)), poly((17.6, 17.6), (17.6, 11.8), (11.8, 17.6)),
                              rect(8.6, 8.6, 11.4, 11.4))
# 水平线
icons["editor-hr"] = join(rect(2.4, 9.2, 17.6, 10.8), rect(5, 4, 15, 5.2), rect(5, 14.8, 15, 16))
# 粘贴为文本：剪贴板 + T 字
clip_board = rect(3.6, 3.4, 16.4, 18, 1)
clip_hole = rect(5, 5.6, 15, 16.6)
clip_t = poly((6.8, 7.6), (13.2, 7.6), (13.2, 9.2), (10.8, 9.2), (10.8, 15), (9.2, 15), (9.2, 9.2), (6.8, 9.2))
clip_top = rect(7, 1.8, 13, 4.6, 0.6)
icons["editor-paste-text"] = join(clip_board, clip_hole, clip_t) + clip_top.d()
# 清除格式：斜放的橡皮
eraser = [rect(5.6, 2.6, 14.4, 9.6, 0.8), rect(5.6, 10.6, 14.4, 15.6, 0.8)]
icons["editor-removeformatting"] = join(*[p.rotated(45) for p in eraser]) + rect(10.6, 16.6, 18, 17.8).d()
# 减少 / 增加缩进：四道线，中间两道缩进，左侧小三角朝左 / 朝右
lines = [rect(2.4, 3.4, 17.6, 5), rect(9, 7.4, 17.6, 9), rect(9, 11, 17.6, 12.6), rect(2.4, 15, 17.6, 16.6)]
icons["editor-outdent"] = join(*lines, poly((6.6, 7.2), (6.6, 12.8), (2.6, 10)))
icons["editor-indent"] = join(*lines, poly((2.6, 7.2), (2.6, 12.8), (6.6, 10)))
# 撤销 / 重做：一段粗弧 + 箭头
def turn(mirror):
    p = (P().m(5.2, 9.4).l((9.4, 5.2), (9.4, 8.2)).c(13.8, 8.2, 16.8, 10.6, 16.8, 15.6).c(15.2, 12.6, 12.8, 11.4, 9.4, 11.4)
         .l((9.4, 13.6)).z())
    if not mirror:
        return p
    out = P()
    for op, args in p.cmds:
        if op == "A":
            out.cmds.append((op, [args[0], args[1], 1 - args[2], (20 - args[3][0], args[3][1])]))
        else:
            out.cmds.append((op, [(20 - x, y) for x, y in args]))
    return out
icons["editor-undo"] = turn(False).d()
icons["editor-redo"] = turn(True).d()

# ───────── 发布框 ─────────
# 状态：竖着的图钉
icons["post-status"] = join(rect(6.4, 2.6, 13.6, 4.4, 0.6), poly((7.4, 4.4), (12.6, 4.4), (12, 9), (8, 9)),
                            rect(5.2, 9, 14.8, 10.8, 0.5), poly((9.3, 10.8), (10.7, 10.8), (10, 17.8)))
# 可见性：眼睛（外形 + 瞳孔洞 + 瞳孔点）
eye = P().m(1.8, 10).c(3.8, 6.4, 6.6, 4.6, 10, 4.6).c(13.4, 4.6, 16.2, 6.4, 18.2, 10).c(16.2, 13.6, 13.4, 15.4, 10, 15.4).c(6.6, 15.4, 3.8, 13.6, 1.8, 10).z()
icons["visibility"] = join(eye, circle(10, 10, 3.6), circle(10, 10, 1.8))
# 修订：带箭头的时钟
clock = join(circle(10.6, 10, 7), circle(10.6, 10, 5.4))
hands = poly((9.8, 6.2), (11.4, 6.2), (11.4, 9.4), (13.8, 11.2), (13, 12.4), (9.8, 10.2))
icons["backup"] = clock + hands.d() + poly((1.2, 8.2), (5.6, 8.2), (3.4, 11.4)).d()

path = HERE / "icons.json"
data = json.loads(path.read_text(encoding="utf-8"))
stroke = data.get("stroke", {k: v for k, v in data.items() if k not in ("stroke", "filled")})
out = {"stroke": dict(sorted(stroke.items())), "filled": dict(sorted(icons.items()))}
path.write_text(json.dumps(out, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
print(f"filled: {len(icons)}")
