#!/usr/bin/env python3
"""Generate NetworkMonitor desktop/app icons using pure Python stdlib.

Outputs:
  - packaging/assets/icons/hicolor/{16x16,32x32,48x48,64x64,128x128,256x256,512x512}/apps/networkmonitor.png
  - packaging/assets/networkmonitor.ico (multi-res PNG-in-ICO: 16, 32, 48, 256)
  - packaging/assets/networkmonitor.icns (Apple ICNS: ic07=128, ic08=256, ic09=512)
"""

from __future__ import annotations

import math
import struct
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
ASSETS_DIR = ROOT / "packaging" / "assets"
HICOLOR_DIR = ASSETS_DIR / "icons" / "hicolor"

PNG_SIZES = (16, 32, 48, 64, 128, 256, 512)
ICO_SIZES = (16, 32, 48, 256)
ICNS_ENTRIES = (
    (b"ic07", 128),
    (b"ic08", 256),
    (b"ic09", 512),
)


def clamp(v: float, lo: float = 0.0, hi: float = 1.0) -> float:
    if v < lo:
        return lo
    if v > hi:
        return hi
    return v


def smoothstep(edge0: float, edge1: float, x: float) -> float:
    t = clamp((x - edge0) / (edge1 - edge0))
    return t * t * (3.0 - 2.0 * t)


def lerp(a: float, b: float, t: float) -> float:
    return a + (b - a) * t


def lerp_rgb(c1: tuple[float, float, float], c2: tuple[float, float, float], t: float) -> tuple[float, float, float]:
    t = clamp(t)
    return (
        lerp(c1[0], c2[0], t),
        lerp(c1[1], c2[1], t),
        lerp(c1[2], c2[2], t),
    )


def blend_over(
    dst_rgb: tuple[float, float, float],
    dst_a: float,
    src_rgb: tuple[float, float, float],
    src_a: float,
) -> tuple[tuple[float, float, float], float]:
    if src_a <= 0.0:
        return dst_rgb, dst_a
    out_a = src_a + dst_a * (1.0 - src_a)
    if out_a <= 1e-6:
        return (0.0, 0.0, 0.0), 0.0
    inv = 1.0 / out_a
    out_r = (src_rgb[0] * src_a + dst_rgb[0] * dst_a * (1.0 - src_a)) * inv
    out_g = (src_rgb[1] * src_a + dst_rgb[1] * dst_a * (1.0 - src_a)) * inv
    out_b = (src_rgb[2] * src_a + dst_rgb[2] * dst_a * (1.0 - src_a)) * inv
    return (out_r, out_g, out_b), out_a


def sd_segment(px: float, py: float, ax: float, ay: float, bx: float, by: float) -> float:
    vx, vy = bx - ax, by - ay
    wx, wy = px - ax, py - ay
    denom = vx * vx + vy * vy
    if denom <= 1e-12:
        return math.hypot(px - ax, py - ay)
    t = clamp((wx * vx + wy * vy) / denom)
    cx, cy = ax + t * vx, ay + t * vy
    return math.hypot(px - cx, py - cy)


def sd_rounded_box(px: float, py: float, cx: float, cy: float, hw: float, hh: float, r: float) -> float:
    qx = abs(px - cx) - (hw - r)
    qy = abs(py - cy) - (hh - r)
    ox = max(qx, 0.0)
    oy = max(qy, 0.0)
    return math.hypot(ox, oy) + min(max(qx, qy), 0.0) - r


def sd_shield(px: float, py: float, scale: float = 1.0) -> float:
    """Normalized shield SDF centered around (0, 0) in [-1, 1] coordinates.

    Negative inside, positive outside.
    """
    sx = abs(px) / scale
    sy = py / scale

    # Shield profile half-width as a function of y:
    # Top peak at y = -0.88, shoulder at y = -0.63 (width 0.72),
    # straight side to y = -0.07, smooth taper to bottom tip at y = +0.88.
    top_y = -0.88
    shoulder_y = -0.63
    shoulder_x = 0.72
    straight_end_y = -0.07
    bottom_y = 0.88

    # Construct piecewise polyline for exact unsigned distance + even/odd inside test.
    pts = [
        (0.0, top_y),
        (shoulder_x, shoulder_y),
        (shoulder_x, straight_end_y),
        (0.685, 0.16),
        (0.59, 0.36),
        (0.44, 0.56),
        (0.24, 0.74),
        (0.0, bottom_y),
    ]

    min_d = 1e9
    for i in range(len(pts) - 1):
        ax, ay = pts[i]
        bx, by = pts[i + 1]
        d = sd_segment(sx, sy, ax, ay, bx, by)
        if d < min_d:
            min_d = d

    # Determine inside via horizontal half-width lookup for monotonic y.
    if sy < top_y or sy > bottom_y:
        inside = False
    else:
        hw = 0.0
        for i in range(len(pts) - 1):
            ax, ay = pts[i]
            bx, by = pts[i + 1]
            if ay <= sy <= by:
                t = (sy - ay) / max(by - ay, 1e-9)
                hw = lerp(ax, bx, t)
                break
        inside = sx <= hw

    return (-min_d if inside else min_d) * scale


def render_icon_rgba(size: int) -> bytes:
    # Palette
    c_slate_top = (30.0 / 255.0, 41.0 / 255.0, 59.0 / 255.0)     # #1E293B
    c_slate_mid = (15.0 / 255.0, 23.0 / 255.0, 42.0 / 255.0)     # #0F172A
    c_slate_bot = (2.0 / 255.0, 6.0 / 255.0, 23.0 / 255.0)       # #020617
    c_slate_line = (51.0 / 255.0, 65.0 / 255.0, 85.0 / 255.0)    # #334155
    c_sky = (56.0 / 255.0, 189.0 / 255.0, 248.0 / 255.0)         # #38BDF8
    c_green = (34.0 / 255.0, 197.0 / 255.0, 94.0 / 255.0)        # #22C55E
    c_green_hi = (74.0 / 255.0, 222.0 / 255.0, 128.0 / 255.0)    # #4ADE80
    c_sky_hi = (224.0 / 255.0, 242.0 / 255.0, 254.0 / 255.0)     # #E0F2FE
    c_green_pale = (220.0 / 255.0, 252.0 / 255.0, 231.0 / 255.0) # #DCFCE7

    # Pulse polyline segments in normalized [-1, 1] space
    pulse_pts = [
        (-0.525, 0.086),
        (-0.165, 0.086),
        (-0.086, -0.086),
        (0.016, 0.242),
        (0.117, 0.008),
        (0.188, 0.086),
        (0.525, 0.086),
    ]

    # Analytic AA feather proportional to pixel size (slightly wider at tiny sizes for crispness)
    aa = 2.15 / size
    rim_hw = 0.042 if size >= 32 else 0.058
    shackle_r = 0.195
    shackle_cy = -0.312
    shackle_half_t = 0.048 if size >= 32 else 0.062
    lock_cx, lock_cy = 0.0, 0.082
    lock_hw, lock_hh, lock_rad = 0.352, 0.278, 0.105
    lock_stroke_hw = 0.036 if size >= 32 else 0.050
    pulse_half_t = 0.037 if size >= 32 else 0.055
    node_r = 0.058 if size >= 32 else 0.080

    rows = bytearray()
    inv_size = 2.0 / size

    for y in range(size):
        rows.append(0)  # PNG filter type 0 (None)
        ny = (y + 0.5) * inv_size - 1.0
        for x in range(size):
            nx = (x + 0.5) * inv_size - 1.0

            rgb = (0.0, 0.0, 0.0)
            a = 0.0

            d_shield = sd_shield(nx, ny, 1.0)
            if d_shield < rim_hw + aa * 2.0:
                # Diagonal gradient parameter [0, 1]
                diag = clamp((nx + ny + 1.6) / 3.2)

                # Base shield fill (dark slate)
                fill_cov = clamp(0.5 - (d_shield + rim_hw * 0.25) / aa)
                if fill_cov > 0.0:
                    if diag < 0.55:
                        bg = lerp_rgb(c_slate_top, c_slate_mid, diag / 0.55)
                    else:
                        bg = lerp_rgb(c_slate_mid, c_slate_bot, (diag - 0.55) / 0.45)

                    # Subtle radial glow behind lock
                    glow_d = math.hypot(nx, ny + 0.16)
                    glow_strength = (1.0 - smoothstep(0.0, 0.85, glow_d)) * 0.24
                    bg = lerp_rgb(bg, lerp_rgb(c_sky, c_green, clamp((nx + 0.5) * 0.9)), glow_strength)
                    rgb, a = blend_over(rgb, a, bg, fill_cov)

                # Subtle inner keyline
                if size >= 48:
                    d_inner = abs(d_shield + 0.125) - 0.008
                    inner_cov = clamp(0.5 - d_inner / aa)
                    if inner_cov > 0.0:
                        rgb, a = blend_over(rgb, a, c_slate_line, inner_cov * 0.65)

                # Outer gradient rim (sky -> green)
                d_rim = abs(d_shield) - rim_hw
                rim_cov = clamp(0.5 - d_rim / aa)
                if rim_cov > 0.0:
                    rim_rgb = lerp_rgb(c_sky, c_green, diag)
                    rgb, a = blend_over(rgb, a, rim_rgb, rim_cov)

                # Lock shackle (upper arc + vertical legs down to lock body)
                if ny <= -0.14:
                    d_arc = abs(math.hypot(nx, ny - shackle_cy) - shackle_r)
                else:
                    d_arc = 1e9
                d_leg_l = sd_segment(nx, ny, -shackle_r, shackle_cy, -shackle_r, -0.14)
                d_leg_r = sd_segment(nx, ny, shackle_r, shackle_cy, shackle_r, -0.14)
                d_shackle = min(d_arc, d_leg_l, d_leg_r) - shackle_half_t
                shackle_cov = clamp(0.5 - d_shackle / aa)
                if shackle_cov > 0.0:
                    shackle_rgb = lerp_rgb(c_sky, c_green, clamp((nx + shackle_r) / (2.0 * shackle_r)) * 0.25)
                    rgb, a = blend_over(rgb, a, shackle_rgb, shackle_cov)

                # Lock body (dark fill + green border)
                d_lock = sd_rounded_box(nx, ny, lock_cx, lock_cy, lock_hw, lock_hh, lock_rad)
                lock_fill_cov = clamp(0.5 - d_lock / aa)
                if lock_fill_cov > 0.0:
                    lock_bg = lerp_rgb(c_slate_mid, c_slate_bot, clamp((ny - (lock_cy - lock_hh)) / (2.0 * lock_hh)))
                    rgb, a = blend_over(rgb, a, lock_bg, lock_fill_cov * 0.96)

                lock_stroke_cov = clamp(0.5 - (abs(d_lock) - lock_stroke_hw) / aa)
                if lock_stroke_cov > 0.0:
                    rgb, a = blend_over(rgb, a, c_green, lock_stroke_cov)

                # Network pulse waveform across lock body
                min_p = 1e9
                for i in range(len(pulse_pts) - 1):
                    ax, ay = pulse_pts[i]
                    bx, by = pulse_pts[i + 1]
                    d = sd_segment(nx, ny, ax, ay, bx, by)
                    if d < min_p:
                        min_p = d
                pulse_cov = clamp(0.5 - (min_p - pulse_half_t) / aa)
                if pulse_cov > 0.0:
                    pt = clamp((nx + 0.525) / 1.05)
                    if pt < 0.5:
                        p_rgb = lerp_rgb(c_sky, c_green, pt * 2.0)
                    else:
                        p_rgb = lerp_rgb(c_green, c_green_hi, (pt - 0.5) * 2.0)
                    rgb, a = blend_over(rgb, a, p_rgb, pulse_cov)

                # Left and right network endpoint nodes
                d_nl = math.hypot(nx + 0.525, ny - 0.086)
                nl_cov = clamp(0.5 - (d_nl - node_r) / aa)
                if nl_cov > 0.0:
                    rgb, a = blend_over(rgb, a, c_sky, nl_cov)
                if size >= 48:
                    nl_hi = clamp(0.5 - (d_nl - node_r * 0.36) / aa)
                    if nl_hi > 0.0:
                        rgb, a = blend_over(rgb, a, c_sky_hi, nl_hi)

                d_nr = math.hypot(nx - 0.525, ny - 0.086)
                nr_cov = clamp(0.5 - (d_nr - node_r) / aa)
                if nr_cov > 0.0:
                    rgb, a = blend_over(rgb, a, c_green, nr_cov)
                if size >= 48:
                    nr_hi = clamp(0.5 - (d_nr - node_r * 0.36) / aa)
                    if nr_hi > 0.0:
                        rgb, a = blend_over(rgb, a, c_green_pale, nr_hi)

            # Non-premultiplied RGBA bytes
            r_b = int(round(clamp(rgb[0]) * 255.0))
            g_b = int(round(clamp(rgb[1]) * 255.0))
            b_b = int(round(clamp(rgb[2]) * 255.0))
            a_b = int(round(clamp(a) * 255.0))
            rows.extend((r_b, g_b, b_b, a_b))

    return bytes(rows)


def png_chunk(chunk_type: bytes, data: bytes) -> bytes:
    crc = zlib.crc32(chunk_type + data) & 0xFFFFFFFF
    return struct.pack(">I", len(data)) + chunk_type + data + struct.pack(">I", crc)


def encode_png(size: int, raw_scanlines: bytes) -> bytes:
    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)  # 8-bit RGBA
    idat = zlib.compress(raw_scanlines, level=9)
    return b"\x89PNG\r\n\x1a\n" + png_chunk(b"IHDR", ihdr) + png_chunk(b"IDAT", idat) + png_chunk(b"IEND", b"")


def write_ico(out_path: Path, frames: dict[int, bytes]) -> None:
    count = len(ICO_SIZES)
    header = struct.pack("<HHH", 0, 1, count)
    offset = 6 + 16 * count
    entries = bytearray()
    payloads = bytearray()

    for size in ICO_SIZES:
        data = frames[size]
        dim_byte = 0 if size >= 256 else size
        entries.extend(struct.pack("<BBBBHHII", dim_byte, dim_byte, 0, 0, 1, 32, len(data), offset))
        payloads.extend(data)
        offset += len(data)

    out_path.write_bytes(header + bytes(entries) + bytes(payloads))


def write_icns(out_path: Path, frames: dict[int, bytes]) -> None:
    chunks = bytearray()
    for ostype, size in ICNS_ENTRIES:
        data = frames[size]
        chunks.extend(ostype)
        chunks.extend(struct.pack(">I", 8 + len(data)))
        chunks.extend(data)
    total_size = 8 + len(chunks)
    out_path.write_bytes(b"icns" + struct.pack(">I", total_size) + bytes(chunks))


def main() -> None:
    ASSETS_DIR.mkdir(parents=True, exist_ok=True)
    frames: dict[int, bytes] = {}

    for size in PNG_SIZES:
        raw = render_icon_rgba(size)
        png_bytes = encode_png(size, raw)
        frames[size] = png_bytes

        target = HICOLOR_DIR / f"{size}x{size}" / "apps" / "networkmonitor.png"
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(png_bytes)
        print(f"Wrote {target.relative_to(ROOT)} ({len(png_bytes)} bytes)")

    ico_path = ASSETS_DIR / "networkmonitor.ico"
    write_ico(ico_path, frames)
    print(f"Wrote {ico_path.relative_to(ROOT)} ({ico_path.stat().st_size} bytes)")

    icns_path = ASSETS_DIR / "networkmonitor.icns"
    write_icns(icns_path, frames)
    print(f"Wrote {icns_path.relative_to(ROOT)} ({icns_path.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
