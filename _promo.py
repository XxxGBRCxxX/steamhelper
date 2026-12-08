# -*- coding: utf-8 -*-
"""
SteamHelper 9.0.0 宣传图（浅色主题，含全功能清单）
+ 8 张「功能界面示意」图（浅色主题）

说明：这 8 张是按程序真实布局画的界面示意图（合成图），不是屏幕截图。
版本号从 csproj 读取。
"""
import os
import re
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(os.path.dirname(HERE), "输出", "宣传图")
os.makedirs(OUT, exist_ok=True)


def read_version():
    try:
        with open(os.path.join(HERE, "SteamHelper.csproj"), encoding="utf-8") as f:
            m = re.search(r"<Version>([^<]+)</Version>", f.read())
            return m.group(1) if m else "0.0.0"
    except Exception:
        return "0.0.0"


VERSION = read_version()

# ── 浅色主题配色（与程序 Light 主题一致）──
BG = (245, 247, 251)
CARD = (255, 255, 255)
BORDER = (226, 232, 240)
TEXT = (22, 32, 58)
SUB = (91, 107, 133)
ACCENT = (63, 125, 246)
ACCENT_SOFT = (232, 240, 254)
GREEN = (34, 160, 107)
GREEN_SOFT = (224, 246, 236)
ORANGE = (232, 145, 45)
ORANGE_SOFT = (253, 240, 224)
RED = (229, 83, 75)
RED_SOFT = (252, 232, 230)

FONT_DIR = r"C:\Windows\Fonts"


def font(size, bold=False):
    name = "msyhbd.ttc" if bold else "msyh.ttc"
    try:
        return ImageFont.truetype(os.path.join(FONT_DIR, name), size)
    except Exception:
        return ImageFont.load_default()


def rr(d, box, r, fill=None, outline=None, width=1):
    d.rounded_rectangle(box, radius=r, fill=fill, outline=outline, width=width)


def text(d, xy, s, size=14, bold=False, color=TEXT):
    d.text(xy, s, font=font(size, bold), fill=color)


def measure(d, s, size=14, bold=False):
    return d.textlength(s, font=font(size, bold))


def chip(d, xy, s, fg, bg, size=12, padx=8, pady=3, bold=False):
    w = measure(d, s, size, bold)
    box = (xy[0], xy[1], xy[0] + w + padx * 2, xy[1] + size + pady * 2)
    rr(d, box, max(4, (size + pady * 2) // 2), fill=bg)
    text(d, (xy[0] + padx, xy[1] + pady - 1), s, size, bold, fg)
    return box[2]


# ───────────────────────── 宣传图 ─────────────────────────

FEATURE_GROUPS = [
    ("购买", ["隐藏已拥有", "社区标签检索", "换一批推荐", "愿望单史低", "降价提醒", "价格历史"]),
    ("库", ["按需渲染不卡", "状态色带", "最近更新排序", "随机一个", "导出 CSV", "整库 HTML"]),
    ("分类与收藏", ["拖拽合并", "拖拽加入", "自动整理", "差异预览", "常用模板", "备份恢复"]),
    ("下载", ["CDN 探测", "Hosts 修复", "速度采样", "挂机防息屏", "下完自动关机"]),
    ("统计", ["时长趋势", "成就完成度", "每周小结图"]),
    ("修复", ["本地健康检查", "存档备份回滚", "注册表修复", "缓存清理"]),
    ("账号", ["多账号切换", "添加/忘记账号", "余额点数同步"]),
    ("通用", ["Ctrl+K 跳转", "全局热键", "迁移包", "诊断包", "新手引导", "逻辑自检"]),
]


def banner(path, w, h, scale=1.0):
    img = Image.new("RGB", (w, h), BG)
    d = ImageDraw.Draw(img)

    for y in range(h):
        t = y / max(1, h - 1)
        d.line([(0, y), (w, y)], fill=(int(245 - 6 * t), int(248 - 7 * t), int(253 - 5 * t)))

    overlay = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    od = ImageDraw.Draw(overlay)
    od.ellipse([-int(w * 0.16), -int(h * 0.26), int(w * 0.44), int(h * 0.58)], fill=(63, 125, 246, 24))
    od.ellipse([int(w * 0.6), int(h * 0.5), int(w * 1.18), int(h * 1.24)], fill=(34, 160, 107, 20))
    img = Image.alpha_composite(img.convert("RGBA"), overlay).convert("RGB")
    d = ImageDraw.Draw(img)

    pad = int(84 * scale)
    rr(d, (pad, pad, pad + int(58 * scale), pad + int(58 * scale)), int(16 * scale), fill=ACCENT)
    text(d, (pad + int(18 * scale), pad + int(10 * scale)), "S", int(30 * scale), True, CARD)
    text(d, (pad + int(76 * scale), pad + int(6 * scale)), "SteamHelper", int(32 * scale), True, TEXT)
    chip(d, (pad + int(76 * scale) + measure(d, "SteamHelper", int(32 * scale), True) + int(12 * scale),
             pad + int(18 * scale)), "v" + VERSION, ACCENT, ACCENT_SOFT, int(14 * scale),
         int(9 * scale), int(3 * scale), True)

    ty = pad + int(92 * scale)
    text(d, (pad, ty), "让 Steam 更好用的那个工具箱", int(44 * scale), True, TEXT)
    text(d, (pad, ty + int(60 * scale)),
         "购买比价 · 库管理 · 收藏夹整理 · 下载修复 · 数据统计 · 本地健康检查", int(19 * scale), False, SUB)

    gy = ty + int(120 * scale)
    col_w = (w - pad * 2) // 2
    for i, (group, items) in enumerate(FEATURE_GROUPS):
        col = i % 2
        row = i // 2
        x = pad + col * col_w
        y = gy + row * int(104 * scale)
        text(d, (x, y), group, int(18 * scale), True, ACCENT)
        cx = x
        cy = y + int(30 * scale)
        for it in items:
            cw = measure(d, it, int(13 * scale)) + int(20 * scale)
            if cx + cw > x + col_w - int(16 * scale):
                cx = x
                cy += int(28 * scale)
            rr(d, (cx, cy, cx + cw, cy + int(22 * scale)), int(11 * scale), fill=CARD, outline=BORDER)
            text(d, (cx + int(10 * scale), cy + int(3 * scale)), it, int(13 * scale), False, SUB)
            cx += cw + int(7 * scale)

    # 9.0.0 新增亮点条（填满下方空白）
    hy = gy + 4 * int(104 * scale) + int(20 * scale)
    text(d, (pad, hy), VERSION + " 这版重点", int(18 * scale), True, ACCENT)
    highlights = [
        ("数据口径统一", "库 / 时长 / 估值同源"),
        ("收藏夹更安全", "只删你显式删的"),
        ("退出与卸载", "清理一次做完"),
        ("设置页不卡", "自启状态后台查"),
        ("速度不再打架", "多页面各自采样"),
    ]
    cw = (w - pad * 2 - int(12 * scale) * (len(highlights) - 1)) // len(highlights)
    for i, (ht, hs) in enumerate(highlights):
        hx = pad + i * (cw + int(12 * scale))
        ry0 = hy + int(30 * scale)
        rr(d, (hx, ry0, hx + cw, ry0 + int(84 * scale)), int(12 * scale), fill=CARD, outline=BORDER)
        rr(d, (hx + int(14 * scale), ry0 + int(14 * scale), hx + int(34 * scale), ry0 + int(34 * scale)),
           int(6 * scale), fill=ACCENT_SOFT)
        text(d, (hx + int(20 * scale), ry0 + int(17 * scale)), "+", int(13 * scale), True, ACCENT)
        text(d, (hx + int(14 * scale), ry0 + int(42 * scale)), ht, int(13 * scale), True, TEXT)
        text(d, (hx + int(14 * scale), ry0 + int(62 * scale)), hs, int(11 * scale), False, SUB)

    fy = h - pad - int(30 * scale)
    rr(d, (pad, fy, w - pad, fy + 1), 0, fill=BORDER)
    text(d, (pad, fy + int(10 * scale)), "单文件 · 免安装 · 不碰账号密码 · 数据只存本机", int(14 * scale), False, SUB)
    right = "SteamHelper " + VERSION
    text(d, (w - pad - measure(d, right, int(14 * scale), True), fy + int(10 * scale)),
         right, int(14 * scale), True, SUB)

    img.save(path)
    print("saved", path, img.size)


# ───────────────────────── 界面示意图 ─────────────────────────

W, H = 1440, 900
NAV = ["下载", "购买", "库", "统计", "我的", "修复", "日志", "设置", "关于"]


def card(d, box, r=12):
    rr(d, box, r, fill=CARD, outline=BORDER)


def window(title, subtitle, active, page):
    img = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(img)

    rr(d, (0, 0, W, 46), 0, fill=CARD)
    d.line([(0, 46), (W, 46)], fill=BORDER)
    rr(d, (16, 13, 36, 33), 5, fill=ACCENT)
    text(d, (21, 15), "S", 12, True, CARD)
    text(d, (44, 14), "SteamHelper", 13, True, TEXT)
    chip(d, (44 + measure(d, "SteamHelper", 13, True) + 9, 15), "v" + VERSION, ACCENT, ACCENT_SOFT, 10, 6, 2)
    text(d, (W - 296, 15), "反馈     通知     主题      —  □  ✕", 12, False, SUB)

    rr(d, (0, 46, 176, H), 0, fill=CARD)
    d.line([(176, 46), (176, H)], fill=BORDER)
    y = 72
    for item in NAV:
        on = item == active
        if on:
            rr(d, (12, y - 8, 164, y + 24), 9, fill=ACCENT_SOFT)
        text(d, (36, y), item, 14, on, ACCENT if on else SUB)
        y += 38

    text(d, (210, 70), title, 25, True, TEXT)
    text(d, (210, 106), subtitle, 12, False, SUB)
    page(d, 210, 122)

    # 底部说明：诚实标注这是示意图
    d.line([(0, H - 44), (W, H - 44)], fill=BORDER)
    text(d, (24, H - 30), "SteamHelper " + VERSION + " · 界面示意图（按程序真实布局合成，非屏幕截图）", 11, False, SUB)
    return img


def save(img, name):
    path = os.path.join(OUT, name)
    img.save(path)
    print("saved", path)


# ① 拖拽合并收藏夹
def page_drag(d, x, y):

    left_x, right_x = x, x + 430
    top = y + 58
    for i, (cx, name, count) in enumerate([(left_x, "单人 · 动作", 46), (right_x, "已通关", 23)]):
        card(d, (cx, top, cx + 390, top + 300))
        text(d, (cx + 16, top + 14), "收藏夹（4 个）" if i == 0 else "收藏夹（2 个）", 11, False, SUB)
        cy = top + 40
        for j in range(4 if i == 0 else 3):
            target = (i == 0 and j == 1)
            box = (cx + 12, cy, cx + 378, cy + 80)
            if target:
                rr(d, box, 11, fill=ACCENT_SOFT, outline=ACCENT, width=2)
            else:
                rr(d, box, 11, fill=CARD, outline=BORDER)
            if j == 0:
                nm = "%s（%d）" % (name, count)
                sub = "%d 个游戏 · 拖动可合并" % count
            else:
                nm = ["赛博朋克 2077", "艾尔登法环", "哈迪斯", "星露谷物语"][j % 4]
                sub = "拖到这里松开即可合并" if target else "8 个游戏 · 96% 成就"
            text(d, (cx + 26, cy + 11), nm, 13, True, TEXT)
            text(d, (cx + 26, cy + 38), sub, 11, False, ORANGE if target else SUB)
            if target:
                chip(d, (cx + 252, cy + 11), "合并目标", ACCENT, CARD, 10, 8, 2, True)
            cy += 88

    gx, gy = left_x + 240, top + 318
    rr(d, (gx, gy, gx + 310, gy + 92), 12, fill=CARD, outline=ACCENT, width=2)
    text(d, (gx + 18, gy + 14), "「Roguelike」收藏夹", 14, True, TEXT)
    text(d, (gx + 18, gy + 42), "3 个游戏 · 按住拖动中", 11, False, ACCENT)
    rr(d, (gx + 146, gy + 62, gx + 292, gy + 84), 11, fill=ACCENT)
    text(d, (gx + 158, gy + 66), "松开 → 合并到上面", 11, True, CARD)
    cx2, cy2 = gx + 120, gy + 72
    d.polygon([(cx2, cy2), (cx2 + 4, cy2 + 18), (cx2 + 9, cy2 + 10), (cx2 + 16, cy2 + 16)], fill=TEXT)


# ② 自动整理预览
def page_auto(d, x, y):
    card(d, (x, y + 58, x + 980, y + 412))
    rows = [
        ("[新建]", GREEN, GREEN_SOFT, "单人 · 第一人称射击", "24 个"),
        ("[并入]", ACCENT, ACCENT_SOFT, "单人 · 角色扮演", "18 个（原 11 个）"),
        ("[新建]", GREEN, GREEN_SOFT, "未玩过 · 1 小时内", "9 个"),
        ("[删除]", RED, RED_SOFT, "以前的杂项收藏", "42 个"),
        ("[保留]", SUB, (241, 244, 249), "多人合作", "16 个"),
    ]
    ry = y + 82
    for tag, fg, bg, name, cnt in rows:
        chip(d, (x + 24, ry), tag, fg, bg, 11, 8, 3, True)
        text(d, (x + 104, ry + 1), name, 14, True, TEXT)
        text(d, (x + 430, ry + 3), cnt, 12, False, SUB)
        d.line([(x + 24, ry + 34), (x + 956, ry + 34)], fill=BORDER)
        ry += 46
    text(d, (x + 24, ry + 4), "12 个收藏夹 · 涉及 312 个游戏 · 421 条归属", 12, False, SUB)
    rr(d, (x + 24, ry + 38, x + 150, ry + 72), 9, fill=ACCENT)
    text(d, (x + 44, ry + 44), "应用计划", 13, True, CARD)
    rr(d, (x + 162, ry + 38, x + 264, ry + 72), 9, fill=CARD, outline=BORDER)
    text(d, (x + 184, ry + 44), "取消", 13, False, SUB)


# ③ 存档备份
def page_saves(d, x, y):
    card(d, (x, y + 58, x + 980, y + 430))
    text(d, (x + 24, y + 82), "共 4 份备份，最近：saves-20261019-2245.zip（86.4 MB）", 12, False, SUB)
    ry = y + 114
    for i, (name, size) in enumerate([
        ("saves-20261019-2245.zip", "86.4 MB · 412 个文件"),
        ("saves-20261018-2310.zip", "85.1 MB · 410 个文件"),
        ("saves-20261012-1902.zip", "71.2 MB · 388 个文件"),
    ]):
        rr(d, (x + 20, ry, x + 960, ry + 74), 11,
           fill=(248, 250, 253) if i else ACCENT_SOFT,
           outline=ACCENT if i == 0 else BORDER, width=2 if i == 0 else 1)
        text(d, (x + 36, ry + 12), name, 14, True, TEXT)
        text(d, (x + 36, ry + 40), size + " · 2026-10-19 22:45", 11, False, SUB)
        rr(d, (x + 726, ry + 18, x + 844, ry + 52), 9, fill=ACCENT)
        text(d, (x + 752, ry + 24), "恢复", 13, True, CARD)
        ry += 90
    text(d, (x + 24, ry + 2), "恢复前会自动再备份一份当前状态；只覆盖 remote 目录，不动 Steam 的云记录。", 12, False, SUB)


# ④ 本地健康检查
def page_health(d, x, y):
    card(d, (x, y + 58, x + 980, y + 430))
    lines = [
        ("D:\\SteamLibrary", "正常 · 剩余 486 GB · 268 个游戏", GREEN),
        ("E:\\SteamLibrary2", "路径不存在（可能换过硬盘）", RED),
        ("C:\\Program Files (x86)\\Steam", "正常 · 剩余 74 GB · 144 个游戏", GREEN),
        ("下载缓存", "12.8 GB（3 个 downloading 目录）", ORANGE),
        ("云存档可疑", "2 个游戏本地比云记录新：730、570", ORANGE),
    ]
    ry = y + 82
    for name, state, color in lines:
        d.ellipse([x + 26, ry + 5, x + 36, ry + 15], fill=color)
        text(d, (x + 48, ry), name, 13, True, TEXT)
        text(d, (x + 48, ry + 24), state, 12, False, color)
        d.line([(x + 24, ry + 50), (x + 956, ry + 50)], fill=BORDER)
        ry += 62
    text(d, (x + 24, ry + 2), "建议：E 盘的库已失效，删掉它能加快 Steam 启动；2 个存档没同步，先联网跑一次那些游戏。", 12, False, SUB)


# ⑤ 下载速度记录
def page_speed(d, x, y):
    card(d, (x, y + 58, x + 980, y + 560))
    text(d, (x + 40, y + 84), "共 87 条样本 · 最近一条 2026-10-19 22:10（11.2 MB/s）", 12, False, SUB)
    base_y = y + 500
    bx = x + 90
    for name, peak, avg in [("CellID 47", 12.8, "8.4"), ("CellID 31", 9.1, "6.2"), ("CellID 12", 5.4, "3.9")]:
        h_peak = int(peak * 22)
        h_avg = int(float(avg) * 22)
        d.rectangle([bx, base_y - h_peak, bx + 54, base_y], fill=ACCENT)
        d.rectangle([bx + 60, base_y - h_avg, bx + 88, base_y], fill=ACCENT_SOFT, outline=ACCENT)
        text(d, (bx + 4, base_y - h_peak - 26), "%.1f MB/s" % peak, 12, True, TEXT)
        text(d, (bx - 4, base_y + 10), name, 12, False, SUB)
        text(d, (bx + 58, base_y + 32), "均值 " + avg, 11, False, SUB)
        bx += 300
    d.line([(x + 40, base_y), (x + 940, base_y)], fill=BORDER, width=2)


# ⑥ 每周小结
def page_week(d, x, y):
    card(d, (x + 60, y + 58, x + 600, y + 640), 16)
    text(d, (x + 86, y + 84), "本周游戏小结", 22, True, TEXT)
    text(d, (x + 86, y + 118), "10-13 ~ 10-19", 12, False, SUB)
    for i, (v, label) in enumerate([("23", "小时"), ("41", "已通关"), ("87", "还没开始")]):
        sx = x + 86 + i * 160
        rr(d, (sx, y + 150, sx + 140, y + 236), 12, fill=ACCENT_SOFT)
        text(d, (sx + 16, y + 162), v, 24, True, ACCENT)
        text(d, (sx + 16, y + 202), label, 11, False, SUB)
    text(d, (x + 86, y + 262), "本周玩得最多", 15, True, TEXT)
    tops = [("Counter-Strike 2", "12.4 小时"), ("Portal 2", "6.1 小时"),
            ("哈迪斯", "4.8 小时"), ("星露谷物语", "3.2 小时")]
    for i, (n, t) in enumerate(tops):
        ry = y + 292 + i * 38
        text(d, (x + 86, ry), "%d." % (i + 1), 13, False, SUB)
        text(d, (x + 112, ry), n, 13, True, TEXT)
        text(d, (x + 470 - measure(d, t, 13), ry), t, 13, False, SUB)
    text(d, (x + 86, y + 456), "愿望单里正在史低", 15, True, TEXT)
    text(d, (x + 86, y + 484), "哈迪斯 ¥39.50　·　极乐迪斯科 ¥28.00", 12, False, GREEN)
    text(d, (x + 86, y + 580), "SteamHelper 生成 · 2026-10-19", 11, False, SUB)

    rr(d, (x + 650, y + 58, x + 940, y + 126), 12, fill=CARD, outline=BORDER)
    text(d, (x + 674, y + 74), "生成本周小结图", 14, True, TEXT)
    text(d, (x + 674, y + 96), "输出到 reports\\ 并自动打开", 11, False, SUB)


# ⑦ Ctrl+K
def page_palette(d, x, y):
    rr(d, (x, y + 66, x + 980, y + 610), 14, fill=(243, 246, 251), outline=BORDER)
    card(d, (x + 150, y + 104, x + 830, y + 552), 16)
    rr(d, (x + 176, y + 130, x + 804, y + 174), 9, fill=(248, 250, 253), outline=BORDER)
    text(d, (x + 194, y + 142), "portal", 16, True, TEXT)
    text(d, (x + 780, y + 144), "|", 16, False, ACCENT)
    rows = [("打开「库」", "页面", ACCENT), ("打开「设置」", "页面", ACCENT),
            ("Portal 2", "游戏 · 打开商店页", GREEN),
            ("Portal", "游戏 · 打开商店页", GREEN),
            ("Portal Stories: Mel", "游戏 · 打开商店页", GREEN)]
    ry = y + 190
    for i, (title, sub, color) in enumerate(rows):
        if i == 2:
            rr(d, (x + 168, ry - 6, x + 812, ry + 54), 10, fill=ACCENT_SOFT)
        text(d, (x + 190, ry), title, 15, True, TEXT)
        text(d, (x + 190, ry + 24), sub, 11, False, color)
        ry += 64
    text(d, (x + 176, y + 520), "↑↓ 选择，Enter 打开，Esc 关闭", 11, False, SUB)


# ⑧ 随机一个
def page_random(d, x, y):
    rr(d, (x, y + 66, x + 980, y + 590), 14, fill=(243, 246, 251), outline=BORDER)
    card(d, (x + 190, y + 146, x + 790, y + 456), 16)
    text(d, (x + 220, y + 172), "帮你挑了一个", 13, False, SUB)
    text(d, (x + 220, y + 202), "哈迪斯", 30, True, TEXT)
    text(d, (x + 220, y + 250), "还没玩过 · 动作 Roguelike · 本机已安装", 13, False, SUB)
    rr(d, (x + 220, y + 292, x + 560, y + 326), 10, fill=ACCENT_SOFT)
    text(d, (x + 238, y + 298), "从「状态：在玩 + 未玩过」共 42 个里随机", 12, False, ACCENT)
    rr(d, (x + 470, y + 370, x + 600, y + 408), 10, fill=ACCENT)
    text(d, (x + 492, y + 377), "现在启动", 14, True, CARD)
    rr(d, (x + 616, y + 370, x + 740, y + 408), 10, fill=CARD, outline=BORDER)
    text(d, (x + 646, y + 377), "取消", 14, False, SUB)
    text(d, (x + 220, y + 420), "启动前会先检查这个游戏有没有云存档没同步。", 11, False, SUB)


def main():
    banner(os.path.join(OUT, "SteamHelper-%s-宣传图-1920x1080.png" % VERSION), 1920, 1080, 1.0)
    banner(os.path.join(OUT, "SteamHelper-%s-宣传图-1080x1080.png" % VERSION), 1080, 1080, 0.7)

    shots = [
        ("01-收藏夹拖拽合并", "分类与收藏", "收藏夹互相拖动即可合并，拖动时有幽灵卡跟随和落点提示", page_drag, "库"),
        ("02-自动整理差异预览", "分类与收藏", "应用前先看清新建成、并入、删除分别是什么", page_auto, "库"),
        ("03-存档备份与回滚", "修复", "把所有游戏本地存档打包，出事选一份回滚", page_saves, "修复"),
        ("04-本地健康检查", "修复", "库文件夹 / 磁盘 / 下载缓存 / 云存档未同步一次查完", page_health, "修复"),
        ("05-下载速度记录", "下载", "按下载地区汇总峰值与平均，换地区前后可对比", page_speed, "下载"),
        ("06-每周游戏小结", "统计", "本周新增、已通关、Top5、愿望单史低，一键出图", page_week, "统计"),
        ("07-Ctrl+K快速跳转", "快速跳转", "输页面名切页、输游戏名开商店页", page_palette, "库"),
        ("08-随机一个", "库", "只从当前筛选里挑，默认优先没玩过的", page_random, "库"),
    ]

    for name, title, subtitle, page, active in shots:
        save(window(title, subtitle, active, page), "SteamHelper-%s-界面示意-%s.png" % (VERSION, name))

    print("done")


if __name__ == "__main__":
    main()
