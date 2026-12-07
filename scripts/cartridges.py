#!/usr/bin/env python3
"""
Draws the cartridge, card and case templates that Scarlett puts an emulated game's art into.

Each template is an original drawing with the proportions and details of the real thing (measured from
photos), without any maker's logo or lettering. It becomes one transparent PNG with a hole where the game's
art shows through, plus an entry in CartridgeTemplates.cs that says where the hole is and how to draw the
focus ring around the outline.

Usage:  python3 scripts/cartridges.py            writes Scarlett/Assets/Cartridges and CartridgeTemplates.cs
        python3 scripts/cartridges.py --svg DIR   also keeps the intermediate SVG files in DIR
Needs rsvg-convert (librsvg).
"""
import math
import os
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_PNG = os.path.join(ROOT, "Scarlett", "Assets", "Cartridges")
OUT_CS = os.path.join(ROOT, "Scarlett", "Services", "Library", "Emulation", "CartridgeTemplates.cs")

PAD = 32          # empty space around the outline, for the shadow and the focus ring
LONG_SIDE = 640   # the outline's longer side in pixels
RING_GAP = 15     # distance from the outline to the middle of the focus ring


# ── Colour ──────────────────────────────────────────────────────────────

def rgb(c):
    c = c.lstrip("#")
    return tuple(int(c[i:i + 2], 16) for i in (0, 2, 4))


def hexc(t):
    return "#%02x%02x%02x" % tuple(max(0, min(255, round(v))) for v in t)


def mix(a, b, t):
    a, b = rgb(a), rgb(b)
    return hexc(tuple(a[i] + (b[i] - a[i]) * t for i in range(3)))


def lighten(c, t):
    return mix(c, "#ffffff", t)


def darken(c, t):
    return mix(c, "#000000", t)


def luminance(c):
    r, g, b = rgb(c)
    return (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255


# ── Geometry ────────────────────────────────────────────────────────────

def f(v):
    return ("%.2f" % v).rstrip("0").rstrip(".")


def rect_pts(x, y, w, h, r=0):
    """A rectangle as outline points (clockwise on screen). r is one radius or four: tl, tr, br, bl."""
    tl, tr, br, bl = (r, r, r, r) if isinstance(r, (int, float)) else r
    return [(x, y, tl), (x + w, y, tr), (x + w, y + h, br), (x, y + h, bl)]


def arc_pts(cx, cy, rx, ry, a0, a1, n=24):
    """Points along an ellipse from angle a0 to a1 (degrees, 0 = right, 90 = down)."""
    return [(cx + rx * math.cos(math.radians(a0 + (a1 - a0) * i / n)),
             cy + ry * math.sin(math.radians(a0 + (a1 - a0) * i / n)), 0) for i in range(n + 1)]


def path(pts):
    """SVG path for a closed outline whose corners are rounded by each point's radius."""
    n = len(pts)
    out = []
    for i in range(n):
        px, py, _ = pts[i - 1]
        x, y, r = pts[i]
        nx, ny, _ = pts[(i + 1) % n]
        ax, ay, bx, by = px - x, py - y, nx - x, ny - y
        la, lb = math.hypot(ax, ay), math.hypot(bx, by)
        if r <= 0 or la == 0 or lb == 0:
            out.append(("L", x, y))
            continue
        cos = max(-1, min(1, (ax * bx + ay * by) / (la * lb)))
        angle = math.acos(cos)
        if angle < 1e-3 or abs(angle - math.pi) < 1e-3:
            out.append(("L", x, y))
            continue
        t = min(r / math.tan(angle / 2), la / 2, lb / 2)
        r = t * math.tan(angle / 2)
        sweep = 1 if ax * by - ay * bx < 0 else 0
        out.append(("L", x + ax / la * t, y + ay / la * t))
        out.append(("A", r, sweep, x + bx / lb * t, y + by / lb * t))
    d = []
    for k, step in enumerate(out):
        if step[0] == "L":
            d.append(("M" if k == 0 else "L") + f(step[1]) + "," + f(step[2]))
        else:
            d.append("A%s,%s 0 0 %d %s,%s" % (f(step[1]), f(step[1]), step[2], f(step[3]), f(step[4])))
    return " ".join(d) + " Z"


def rr(x, y, w, h, r=0):
    return path(rect_pts(x, y, w, h, r))


def offset(pts, d):
    """The outline moved outwards by d (inwards when negative). Corner radii grow or shrink with it."""
    n = len(pts)
    area = sum(pts[i][0] * pts[(i + 1) % n][1] - pts[(i + 1) % n][0] * pts[i][1] for i in range(n))
    sign = 1 if area > 0 else -1   # clockwise on screen has positive area in y-down coordinates
    out = []
    for i in range(n):
        px, py, _ = pts[i - 1]
        x, y, r = pts[i]
        nx, ny, _ = pts[(i + 1) % n]
        e1 = (x - px, y - py)
        e2 = (nx - x, ny - y)
        l1, l2 = math.hypot(*e1), math.hypot(*e2)
        if l1 == 0 or l2 == 0:
            continue
        n1 = (e1[1] / l1 * sign, -e1[0] / l1 * sign)
        n2 = (e2[1] / l2 * sign, -e2[0] / l2 * sign)
        bx, by = n1[0] + n2[0], n1[1] + n2[1]
        bl = math.hypot(bx, by)
        if bl < 1e-6:
            out.append((x + n1[0] * d, y + n1[1] * d, r))
            continue
        cos_half = (n1[0] * bx + n1[1] * by) / bl
        scale = d / max(cos_half, 0.3)
        convex = (e1[0] * e2[1] - e1[1] * e2[0]) * sign > 0
        out.append((x + bx / bl * scale, y + by / bl * scale, max(0, r + d if convex else r - d)))
    return out


def bounds(pts):
    xs = [p[0] for p in pts]
    ys = [p[1] for p in pts]
    return min(xs), min(ys), max(xs) - min(xs), max(ys) - min(ys)


# ── A template being drawn ──────────────────────────────────────────────

class Template:
    """
    Coordinates are millimetres of the real object, with (0, 0) at the outline's top-left corner; they come out
    scaled so the longer side is LONG_SIDE pixels. Draw from the bottom layer up.
    """

    def __init__(self, id, width, height, label=("#2b2d31", "#ffffff")):
        self.id = id
        self.s = LONG_SIDE / max(width, height)
        self.w = round(width * self.s) + PAD * 2
        self.h = round(height * self.s) + PAD * 2
        self.defs, self.body, self.over = [], [], []
        self.n = 0
        self.outline = None
        self.window = None
        self.art_radius = 0  # corner radius to trim the art's rectangle by, where its corners would show outside the outline
        self.label = label   # colours for the label when a game has no art: background, text

    # Units
    def P(self, pts):
        return [(PAD + x * self.s, PAD + y * self.s, r * self.s) for x, y, r in pts]

    def R(self, x, y, w, h, r=0):
        if not isinstance(r, (int, float)):
            return self.P(rect_pts(x, y, w, h, tuple(r)))
        return self.P(rect_pts(x, y, w, h, r))

    def uid(self, prefix):
        self.n += 1
        return "%s%d" % (prefix, self.n)

    def clip(self, d):
        cid = self.uid("c")
        self.defs.append('<clipPath id="%s"><path d="%s"/></clipPath>' % (cid, d))
        return cid

    def gradient(self, stops, x1=0, y1=0, x2=0, y2=1):
        gid = self.uid("g")
        s = "".join('<stop offset="%s" stop-color="%s" stop-opacity="%s"/>' % (o, c, a) for o, c, a in
                    [(st + (1,))[:3] for st in stops])
        self.defs.append('<linearGradient id="%s" x1="%s" y1="%s" x2="%s" y2="%s">%s</linearGradient>' % (gid, x1, y1, x2, y2, s))
        return "url(#%s)" % gid

    # Surfaces
    def shell(self, pts, colour, grain=0.06, edge=3.0, shade=0.12, layer=None):
        """A moulded plastic surface lit from the top left: a soft gradient, grain, and a bevel along its edge."""
        layer = self.body if layer is None else layer
        d = path(pts)
        cid = self.clip(d)
        fill = self.gradient([(0, lighten(colour, shade * 0.8)), (0.45, colour), (1, darken(colour, shade))])
        layer.append('<path d="%s" fill="%s"/>' % (d, fill))
        if grain:
            layer.append('<g clip-path="url(#%s)"><rect width="%d" height="%d" filter="url(#grain)" opacity="%s"/></g>' % (cid, self.w, self.h, grain))
        if edge:
            light = 0.5 if luminance(colour) < 0.5 else 0.75
            layer.append('<g clip-path="url(#%s)" fill="none" stroke-width="%s">'
                         '<path d="%s" stroke="#000" stroke-opacity="0.42" transform="translate(-%s,-%s)"/>'
                         '<path d="%s" stroke="#fff" stroke-opacity="%s" transform="translate(%s,%s)"/></g>'
                         % (cid, f(edge * 2), d, f(edge * 0.55), f(edge * 0.75), d, light * 0.6, f(edge * 0.55), f(edge * 0.75)))
        return d

    def well(self, pts, colour, depth=2.5, layer=None, grain=0.05):
        """A surface set into the one around it: shaded along its top and left, lit along its bottom and right."""
        layer = self.body if layer is None else layer
        d = path(pts)
        cid = self.clip(d)
        fill = self.gradient([(0, darken(colour, 0.10)), (1, lighten(colour, 0.04))])
        layer.append('<path d="%s" fill="%s"/>' % (d, fill))
        if grain:
            layer.append('<g clip-path="url(#%s)"><rect width="%d" height="%d" filter="url(#grain)" opacity="%s"/></g>' % (cid, self.w, self.h, grain))
        layer.append('<g clip-path="url(#%s)" fill="none" stroke-width="%s">'
                     '<path d="%s" stroke="#fff" stroke-opacity="0.30" transform="translate(-%s,-%s)"/>'
                     '<path d="%s" stroke="#000" stroke-opacity="0.50" transform="translate(%s,%s)"/></g>'
                     % (cid, f(depth * 2), d, f(depth * 0.5), f(depth * 0.7), d, f(depth * 0.5), f(depth * 0.7)))
        return d

    def line(self, x1, y1, x2, y2, width=0.5, dark=0.45, light=0.3, layer=None):
        """A seam or groove: a dark line with a lit edge under it."""
        layer = self.body if layer is None else layer
        (ax, ay, _), (bx, by, _) = self.P([(x1, y1, 0), (x2, y2, 0)])
        w = width * self.s
        horizontal = abs(by - ay) < abs(bx - ax)
        dx, dy = (0, w * 0.8) if horizontal else (w * 0.8, 0)
        layer.append('<path d="M%s,%s L%s,%s" stroke="#fff" stroke-opacity="%s" stroke-width="%s" stroke-linecap="round"/>'
                     % (f(ax + dx), f(ay + dy), f(bx + dx), f(by + dy), light, f(w)))
        layer.append('<path d="M%s,%s L%s,%s" stroke="#000" stroke-opacity="%s" stroke-width="%s" stroke-linecap="round"/>'
                     % (f(ax), f(ay), f(bx), f(by), dark, f(w)))

    def ridges(self, x, y, w, count, pitch, height=None, colour="#000", layer=None):
        """Grip ridges: a column of grooves."""
        height = height or pitch * 0.42
        for i in range(count):
            self.groove(x, y + i * pitch, w, height, layer=layer)

    def groove(self, x, y, w, h, layer=None, radius=None):
        layer = self.body if layer is None else layer
        pts = self.R(x, y, w, h, h / 2 if radius is None else radius)
        d = path(pts)
        cid = self.clip(d)
        layer.append('<path d="%s" fill="#000" fill-opacity="0.34"/>' % d)
        layer.append('<g clip-path="url(#%s)" fill="none" stroke-width="%s"><path d="%s" stroke="#000" stroke-opacity="0.5" transform="translate(0,%s)"/></g>'
                     % (cid, f(h * self.s * 0.9), d, f(h * self.s * 0.45)))
        layer.append('<path d="%s" fill="none" stroke="#fff" stroke-opacity="0.22" stroke-width="1.6" transform="translate(0,%s)" clip-path="url(#%s)"/>'
                     % (d, f(-1.2), self.clip(path(self.R(x - 1, y + h * 0.5, w + 2, h, 0)))))

    def arrow(self, cx, cy, w, h, colour, layer=None):
        """The moulded insertion arrow, pointing at the connector."""
        pts = self.P([(cx - w / 2, cy - h / 2, 0.3), (cx + w / 2, cy - h / 2, 0.3), (cx, cy + h / 2, 0.3)])
        self.well(pts, darken(colour, 0.16), depth=1.4, layer=layer, grain=0)

    def seam(self, pts, width=0.45, dark=0.45, light=0.3, layer=None):
        """A moulded line along a path (millimetres), lit from above."""
        layer = self.body if layer is None else layer
        px = self.P([(x, y, 0) for x, y in pts])
        d = "M" + " L".join(f(x) + "," + f(y) for x, y, _ in px)
        w = width * self.s
        layer.append('<path d="%s" fill="none" stroke="#fff" stroke-opacity="%s" stroke-width="%s" stroke-linecap="round" stroke-linejoin="round" transform="translate(0,%s)"/>' % (d, light, f(w), f(w * 0.8)))
        layer.append('<path d="%s" fill="none" stroke="#000" stroke-opacity="%s" stroke-width="%s" stroke-linecap="round" stroke-linejoin="round"/>' % (d, dark, f(w)))

    def screw(self, cx, cy, r=1.6, layer=None):
        layer = self.body if layer is None else layer
        (x, y, _), = self.P([(cx, cy, 0)])
        rad = r * self.s
        layer.append('<circle cx="%s" cy="%s" r="%s" fill="#000" fill-opacity="0.45"/>' % (f(x), f(y), f(rad)))
        layer.append('<circle cx="%s" cy="%s" r="%s" fill="none" stroke="#fff" stroke-opacity="0.25" stroke-width="1.5"/>' % (f(x), f(y + 1), f(rad)))
        layer.append('<circle cx="%s" cy="%s" r="%s" fill="#000" fill-opacity="0.35"/>' % (f(x), f(y), f(rad * 0.45)))

    def raw(self, svg, layer=None):
        (self.body if layer is None else layer).append(svg)

    # The label window
    def art(self, pts, sunk=True, gloss=0.10):
        """Where the game's art shows. Adds the label's shading on top of it."""
        self.window = pts
        d = path(pts)
        cid = self.clip(d)
        if sunk:
            self.over.append('<g clip-path="url(#%s)" fill="none"><path d="%s" stroke="#000" stroke-opacity="0.55" stroke-width="7" filter="url(#soft)" transform="translate(1.5,2.5)"/></g>' % (cid, d))
        if gloss:
            sheen = self.gradient([(0, "#fff", gloss), (0.42, "#fff", gloss * 0.25), (0.43, "#fff", 0), (1, "#fff", 0)], 0, 0, 0.55, 1)
            self.over.append('<path d="%s" fill="%s"/>' % (d, sheen))
        self.over.append('<path d="%s" fill="none" stroke="#000" stroke-opacity="0.35" stroke-width="1.5"/>' % d)

    # Output
    def svg(self):
        assert self.outline and self.window, self.id
        outline_d, window_d = path(self.outline), path(self.window)
        defs = "".join(self.defs)
        return (
            '<svg xmlns="http://www.w3.org/2000/svg" width="%d" height="%d" viewBox="0 0 %d %d">'
            '<defs>'
            '<filter id="grain" x="0" y="0" width="100%%" height="100%%"><feTurbulence type="fractalNoise" baseFrequency="0.85" numOctaves="2" seed="7"/>'
            '<feColorMatrix type="matrix" values="0 0 0 0 0.5  0 0 0 0 0.5  0 0 0 0 0.5  2.4 0 0 0 -0.75"/></filter>'
            '<filter id="soft" x="-20%%" y="-20%%" width="140%%" height="140%%"><feGaussianBlur stdDeviation="3"/></filter>'
            '<filter id="shadow" x="-20%%" y="-20%%" width="140%%" height="140%%"><feGaussianBlur stdDeviation="7"/></filter>'
            '<mask id="hole"><rect width="%d" height="%d" fill="#fff"/><path d="%s" fill="#000"/></mask>'
            '%s</defs>'
            '<g mask="url(#hole)">'
            '<path d="%s" fill="#000" fill-opacity="0.5" filter="url(#shadow)" transform="translate(0,7)"/>'
            '%s</g>%s</svg>'
            % (self.w, self.h, self.w, self.h, self.w, self.h, window_d, defs, outline_d, "".join(self.body), "".join(self.over)))

    def ring(self):
        return path(offset(self.outline, RING_GAP))


# ── The drawings ────────────────────────────────────────────────────────

def snes(id="snes", body="#b4b5ba"):
    """Super NES Game Pak, North American shell: 135 x 87 mm."""
    t = Template(id, 135, 87, label=("#3c3a55", "#ffffff"))
    # The middle section stands a little above the ridged shoulders.
    t.outline = t.P([(0, 3.5, 2), (17.5, 3.5, 0.5), (17.5, 0, 1.5), (117.5, 0, 1.5), (117.5, 3.5, 0.5), (135, 3.5, 2),
                     (135, 87, 1.5), (0, 87, 1.5)])
    t.shell(t.outline, body)
    # Shoulders: slightly lower than the middle, with five grooves each.
    for x in (0, 117.5):
        t.shell(t.P([(x + 0.01, 3.5, 2 if x == 0 else 0), (x + 17.5, 3.5, 0 if x == 0 else 2), (x + 17.5, 87, 0 if x == 0 else 1.5), (x, 87, 1.5 if x == 0 else 0)]),
                darken(body, 0.05), edge=2)
        t.ridges(x + 2.2, 12.5, 13.1, 5, 7.6, 3.0)
        # The locking slot at the bottom of each shoulder.
        t.well(t.R(x + 3.2, 76.5, 11.1, 6.2, 0.8), darken(body, 0.55), depth=2)
    # Raised middle panel with the label well.
    t.shell(t.R(17.5, 0, 100, 87, (1.5, 1.5, 0, 0)), body, edge=2.5)
    t.well(t.R(21.5, 6.5, 92, 53.5, 3), darken(body, 0.10), depth=2.5)
    t.art(t.R(23.5, 8.5, 88, 49.5, 2.2))
    # The plain band under the label, and the finger recess at the bottom edge.
    t.line(21.5, 66.5, 113.5, 66.5, 0.45)
    t.well(t.P([(40, 87.01, 0), (44, 80, 3), (91, 80, 3), (95, 87.01, 0)]), darken(body, 0.08), depth=2)
    return t


def n64(id="n64", body="#8f9196"):
    """Nintendo 64 Game Pak: 116 x 75 mm, arched top, narrower connector end."""
    t = Template(id, 116, 75, label=("#34363b", "#ffffff"))
    arch = arc_pts(58, 118, 131, 118, 244.0, 296.0, 28)  # top edge: a shallow arc across the full width
    top = [(x, y, 0) for x, y, _ in arch]
    t.outline = t.P(top + [(116, 52, 1.0), (112.6, 54.5, 1.0), (112.6, 75, 1.8), (3.4, 75, 1.8), (3.4, 54.5, 1.0), (0, 52, 1.0)])
    t.shell(t.outline, body)
    # The grip step where the shell narrows, and the seam above the connector end.
    t.line(1.5, 52.8, 114.5, 52.8, 0.5)
    t.line(4.2, 69.5, 111.8, 69.5, 0.4, dark=0.3, light=0.2)
    # Label well: follows the arch along its top.
    inner = [(x, y + 5.2, 0) for x, y, _ in arc_pts(58, 118, 131, 118, 249.5, 290.5, 24)]
    well = [(inner[0][0], inner[0][1], 3.5)] + inner[1:-1] + [(inner[-1][0], inner[-1][1], 3.5), (103.9, 49, 3.5), (12.1, 49, 3.5)]
    t.well(t.P(well), darken(body, 0.10), depth=2.5)
    label = offset(t.P(well), -2 * t.s)
    t.art(label)
    for x in (8, 108):
        t.groove(x - 2.6, 59, 5.2, 7.5, radius=1.2)
    return t


def gameboy(id="gb", body="#a8aaa6", label=("#3a3c40", "#ffffff")):
    """Game Boy Game Pak: 57 x 65 mm, notched top-right corner."""
    t = Template(id, 57, 65, label=label)
    t.outline = t.P([(0, 0, 2.2), (50.2, 0, 1.2), (50.2, 3.6, 0.6), (57, 3.6, 1.6), (57, 65, 1.6), (0, 65, 1.6)])
    t.shell(t.outline, body)
    # Grip ridges at the top of both sides.
    for i in range(4):
        t.groove(-0.4, 5.2 + i * 2.6, 3.6, 1.1, radius=0.3)
        t.groove(53.8, 6.6 + i * 2.6, 3.6, 1.1, radius=0.3)
    # The moulded band across the top, where the maker's name sits on the real one.
    t.well(t.R(6.2, 3.4, 40.6, 8.2, 4.1), darken(body, 0.03), depth=1.6)
    # The label well and the lower step.
    t.well(t.R(5.2, 14.6, 46.6, 41.6, 2.6), darken(body, 0.10), depth=2.5)
    t.art(t.R(7.4, 16.8, 42.2, 37.2, 1.6))
    t.arrow(28.5, 60.2, 5.6, 3.4, body)
    return t


def case(id, plastic, spine=None, clear=0.0):
    """Keep case for a disc: 135 x 190 mm. The printed sleeve fills the front under clear film."""
    t = Template(id, 135, 190, label=(darken(plastic, 0.35) if luminance(plastic) > 0.4 else lighten(plastic, 0.12), "#ffffff"))
    spine = spine or plastic
    t.outline = t.R(0, 0, 135, 190, (3.2, 2.6, 2.6, 3.2))
    t.shell(t.outline, plastic, grain=0.04, shade=0.16)
    # The hinge side: a rounded spine edge with a highlight running down it.
    edge = t.gradient([(0, darken(spine, 0.35)), (0.35, lighten(spine, 0.22)), (0.7, spine), (1, darken(spine, 0.3))], 0, 0, 1, 0)
    t.raw('<path d="%s" fill="%s"/>' % (path(t.R(0, 0, 5.4, 190, (3.2, 0, 0, 3.2))), edge))
    t.line(5.4, 1.2, 5.4, 188.8, 0.35, dark=0.5, light=0.25)
    # The film pocket's edge, a hair inside the case.
    t.raw('<path d="%s" fill="none" stroke="#000" stroke-opacity="0.35" stroke-width="2"/>' % path(t.R(6.6, 1.6, 126.8, 186.8, 1.6)))
    t.art(t.R(7.2, 2.2, 125.6, 185.6, 1.2), sunk=False, gloss=0)
    # Film over the sleeve: a soft band of reflected light and a bright top edge.
    d = path(t.window)
    cid = t.clip(d)
    band = t.gradient([(0, "#fff", 0), (0.30, "#fff", 0), (0.44, "#fff", 0.16), (0.52, "#fff", 0.05), (0.62, "#fff", 0.12), (0.70, "#fff", 0), (1, "#fff", 0)], 0, 0, 1, 0.55)
    t.over.append('<path d="%s" fill="%s"/>' % (d, band))
    t.over.append('<g clip-path="url(#%s)" fill="none"><path d="%s" stroke="#fff" stroke-opacity="0.35" stroke-width="3" transform="translate(1,1.5)"/>'
                  '<path d="%s" stroke="#000" stroke-opacity="0.45" stroke-width="5" filter="url(#soft)" transform="translate(-1,-2)"/></g>' % (cid, d, d))
    return t


def gba(id="gba", body="#4a4c51"):
    """Game Boy Advance Game Pak: 57 x 35 mm, with shoulders below a narrower top."""
    t = Template(id, 57, 35, label=("#24262a", "#ffffff"))
    t.outline = t.P([(1.7, 0, 1.6), (55.3, 0, 1.6), (55.3, 7.2, 0.4), (57, 7.2, 0.7), (57, 35, 1.4), (0, 35, 1.4), (0, 7.2, 0.7), (1.7, 7.2, 0.4)])
    t.shell(t.outline, body)
    # The arched lip across the top.
    lip = [(x, y) for x, y, _ in arc_pts(28.5, 60, 62, 55.5, 246.5, 293.5, 20)]
    t.seam(lip, 0.5)
    t.well(t.R(4.6, 8.8, 47.8, 19.8, 1.9), darken(body, 0.12), depth=2.2)
    t.art(t.R(5.9, 10.1, 45.2, 17.2, 1.2))
    t.arrow(28.5, 31.9, 4.2, 2.2, body)
    return t


def nes(id="nes", body="#808286"):
    """NES Game Pak: 120 x 134 mm. Ridged column on the left, the label to its right, a narrower connector end."""
    t = Template(id, 120, 134, label=("#3a3d42", "#ffffff"))
    t.outline = t.P([(0, 0, 1.2), (120, 0, 1.2), (120, 116, 0.8), (113.2, 116, 0.6), (113.2, 134, 1.2), (6.8, 134, 1.2), (6.8, 116, 0.6), (0, 116, 0.8)])
    t.shell(t.outline, body)
    # The ridged grip column, with a plain square at its top.
    t.well(t.R(19.6, 2.2, 25.6, 14.6, 0.6), darken(body, 0.06), depth=1.8)
    for i in range(21):
        t.groove(19.6, 19.4 + i * 3.86, 25.6, 1.5, radius=0.2)
    # The label well, open towards the top edge as on the real one.
    t.well(t.R(47.4, 1.6, 58.4, 90.8, 1.0), darken(body, 0.10), depth=2.2)
    t.art(t.R(48.6, 2.8, 56.0, 88.4, 0.8))
    t.arrow(59.5, 104.4, 7.2, 4.6, body)
    t.line(7.6, 116.2, 112.4, 116.2, 0.4, dark=0.3, light=0.2)
    return t


def card(id="ds", body="#36383c", notch=True):
    """Nintendo DS game card: 33 x 35 mm."""
    t = Template(id, 33, 35, label=("#202225" if luminance(body) < 0.5 else "#3a3d42", "#ffffff"))
    t.outline = t.P([(0, 0, 1.4), (29.8, 0, 0.5), (33, 3.2, 0.5), (33, 35, 1.4), (0, 35, 1.4)] if notch else rect_pts(0, 0, 33, 35, 1.4))
    t.shell(t.outline, body, edge=2.4)
    # The raised grip along the top edge.
    t.shell(t.R(2.0, 1.4, 25.4, 4.2, 1.0), lighten(body, 0.05), edge=1.6)
    for i in range(6):
        t.line(4.6 + i * 4.0, 2.4, 4.6 + i * 4.0, 4.6, 0.35, dark=0.4, light=0.2)
    t.well(t.R(1.9, 7.4, 29.2, 25.0, 1.5), darken(body, 0.14), depth=2.0)
    t.art(t.R(2.7, 8.2, 27.6, 23.4, 1.0))
    return t


def switch_card(id="switch", body="#2b2c30"):
    """Nintendo Switch game card: 21 x 31 mm."""
    t = Template(id, 21, 31, label=("#3a1512", "#ffffff"))
    t.outline = t.P([(0, 0, 1.3), (18.6, 0, 0.5), (21, 2.4, 0.5), (21, 31, 1.3), (0, 31, 1.3)])
    t.shell(t.outline, body, edge=2.4)
    t.well(t.R(1.3, 2.9, 18.4, 21.8, 1.1), darken(body, 0.14), depth=2.0)
    t.art(t.R(1.9, 3.5, 17.2, 20.6, 0.8))
    # The thumb recess under the label.
    t.well(t.R(7.4, 26.4, 6.2, 2.6, 1.3), darken(body, 0.12), depth=1.6)
    return t


def jewel(id="jewel", spine="#16171a"):
    """Jewel case for a CD: 142 x 125 mm. A ridged spine on the left, the booklet under a clear lid."""
    t = Template(id, 142, 125, label=("#2b2d31", "#ffffff"))
    t.outline = t.R(0, 0, 142, 125, 1.4)
    lid = "#aeb2b9"
    t.shell(t.outline, lid, grain=0.03, shade=0.10, edge=2.2)
    # Spine: the tray's edge, with the grip teeth at the top and bottom.
    t.shell(t.R(0, 0, 13.6, 125, (1.4, 0, 0, 1.4)), spine, grain=0.04, edge=2.2)
    for y0 in (4.5, 106.5):
        for i in range(6):
            t.groove(2.2, y0 + i * 2.5, 9.2, 1.0, radius=0.3)
    t.line(13.6, 1, 13.6, 124, 0.35, dark=0.55, light=0.3)
    t.art(t.R(15.6, 2.3, 124.2, 120.4, 0.6), sunk=False, gloss=0)
    d = path(t.window)
    cid = t.clip(d)
    band = t.gradient([(0, "#fff", 0), (0.22, "#fff", 0), (0.36, "#fff", 0.17), (0.45, "#fff", 0.05), (0.56, "#fff", 0.13), (0.66, "#fff", 0), (1, "#fff", 0)], 0, 0, 1, 0.7)
    t.over.append('<path d="%s" fill="%s"/>' % (d, band))
    t.over.append('<g clip-path="url(#%s)" fill="none"><path d="%s" stroke="#fff" stroke-opacity="0.4" stroke-width="3" transform="translate(1,1.5)"/>'
                  '<path d="%s" stroke="#000" stroke-opacity="0.4" stroke-width="5" filter="url(#soft)" transform="translate(-1,-2)"/></g>' % (cid, d, d))
    # The lid's tabs that hold the booklet: two at the top, two at the bottom, one on the right.
    for x, y, w, h in ((45, 2.3, 16, 2.6), (95, 2.3, 16, 2.6), (45, 120.1, 16, 2.6), (95, 120.1, 16, 2.6), (137.2, 54, 2.6, 17)):
        t.over.append('<path d="%s" fill="#fff" fill-opacity="0.16" stroke="#fff" stroke-opacity="0.28" stroke-width="1.2"/>' % path(t.R(x, y, w, h, 0.8)))
    return t


def umd(id="umd", body="#e4e6e9"):
    """UMD: 65 x 64 mm. The disc shows through the round window in its shell."""
    t = Template(id, 65, 64, label=("#3a3d42", "#ffffff"))
    t.outline = t.R(0, 0, 65, 64, (7, 24, 24, 7))
    t.shell(t.outline, body, shade=0.10)
    cx, cy, r = 33.6, 32, 28.6
    t.well(t.R(cx - r - 1.2, cy - r - 1.2, (r + 1.2) * 2, (r + 1.2) * 2, r + 1.2), darken(body, 0.14), depth=2.2)
    t.art(t.R(cx - r, cy - r, r * 2, r * 2, r), gloss=0)
    t.art_radius = r * t.s
    (px, py, _), = t.P([(cx, cy, 0)])
    k = t.s
    # The disc's clear hub and centre hole, and light across its surface.
    t.over.append('<circle cx="%s" cy="%s" r="%s" fill="#dfe3e8" fill-opacity="0.30" stroke="#fff" stroke-opacity="0.45" stroke-width="1.5"/>' % (f(px), f(py), f(10.5 * k)))
    t.over.append('<circle cx="%s" cy="%s" r="%s" fill="none" stroke="#000" stroke-opacity="0.25" stroke-width="2"/>' % (f(px), f(py), f(7.2 * k)))
    t.over.append('<circle cx="%s" cy="%s" r="%s" fill="#15161a"/>' % (f(px), f(py), f(4.0 * k)))
    t.over.append('<circle cx="%s" cy="%s" r="%s" fill="none" stroke="#fff" stroke-opacity="0.35" stroke-width="1.5"/>' % (f(px), f(py + 1), f(4.0 * k)))
    sheen = t.gradient([(0, "#fff", 0.22), (0.35, "#fff", 0.04), (0.36, "#fff", 0), (1, "#fff", 0)], 0, 0, 0.7, 1)
    t.over.append('<path d="%s" fill="%s"/>' % (path(t.window), sheen))
    # The shell's grip notches on the straight side.
    for y in (22, 42):
        t.groove(1.0, y - 1.6, 2.6, 3.2, radius=0.8)
    return t


def genesis(id="genesis", body="#232428"):
    """Genesis / Mega Drive cartridge: 100 x 70 mm, round shoulders, ridged finger grips at the sides."""
    t = Template(id, 100, 70, label=("#3b1513", "#ffffff"))
    t.outline = t.P([(0, 0, 11), (100, 0, 11), (100, 59.5, 0.8), (97.4, 61.5, 0.8), (97.4, 70, 1.4), (2.6, 70, 1.4), (2.6, 61.5, 0.8), (0, 59.5, 0.8)])
    t.shell(t.outline, body, shade=0.18)
    for x in (4.0, 84.2):
        t.well(t.R(x, 11.5, 11.8, 37, 2.2), darken(body, 0.10), depth=1.8)
        for i in range(7):
            t.groove(x + 1.4, 14.4 + i * 4.6, 9.0, 1.7, radius=0.5)
    t.well(t.R(19.6, 3.0, 60.8, 46.6, 2.2), darken(body, 0.2), depth=2.4)
    t.art(t.R(20.9, 4.3, 58.2, 44.0, 1.5))
    t.line(4, 54.6, 96, 54.6, 0.45, dark=0.6, light=0.22)
    t.line(3.4, 61.6, 96.6, 61.6, 0.4, dark=0.5, light=0.16)
    return t


def master_system(id="sms", body="#1f2024"):
    """Master System cartridge: 107 x 70 mm. The label runs across the top; the rest is plain glossy plastic."""
    t = Template(id, 107, 70, label=("#7a1f1b", "#ffffff"))
    t.outline = t.P([(0, 0, 1.8), (107, 0, 1.8), (107, 58, 0.8), (104.2, 60, 0.8), (104.2, 70, 1.2), (2.8, 70, 1.2), (2.8, 60, 0.8), (0, 58, 0.8)])
    t.shell(t.outline, body, shade=0.2)
    t.well(t.R(2.6, 2.6, 101.8, 37.4, 1.2), darken(body, 0.2), depth=2.0)
    t.art(t.R(3.6, 3.6, 99.8, 35.4, 0.8))
    # A band of light across the glossy lower half.
    gloss = t.gradient([(0, "#fff", 0), (0.3, "#fff", 0.07), (0.5, "#fff", 0.02), (1, "#fff", 0)], 0, 0, 1, 0.4)
    t.raw('<path d="%s" fill="%s"/>' % (path(t.R(2.6, 42.5, 101.8, 14.5, 0.6)), gloss))
    t.line(1.2, 58.2, 105.8, 58.2, 0.45, dark=0.6, light=0.2)
    return t


def small(id="mini", body="#232428", label=("#2b2d31", "#ffffff")):
    """A small handheld cartridge (Game Gear and its kind): 67 x 43 mm."""
    t = Template(id, 67, 43, label=label)
    t.outline = t.P([(0, 0, 4), (67, 0, 4), (67, 43, 1.6), (0, 43, 1.6)])
    t.shell(t.outline, body, shade=0.16)
    t.well(t.R(6.6, 4.6, 53.8, 27.2, 1.8), darken(body, 0.16), depth=2.0)
    t.art(t.R(7.7, 5.7, 51.6, 25.0, 1.2))
    for x in (2.2, 58.6):
        for i in range(3):
            t.groove(x, 34.6 + i * 2.4, 6.2, 1.0, radius=0.3)
    t.arrow(33.5, 37.6, 4.6, 2.6, body)
    return t


def hucard(id="hucard", body="#e6e6e8"):
    """HuCard: 54 x 86 mm, credit-card thin, with the dark contact end at the bottom."""
    t = Template(id, 54, 86, label=("#3a3d42", "#ffffff"))
    t.outline = t.R(0, 0, 54, 86, 3)
    t.shell(t.outline, body, edge=2.0, shade=0.07)
    t.well(t.R(2.6, 2.6, 48.8, 52.8, 1.6), darken(body, 0.10), depth=1.6)
    t.art(t.R(3.4, 3.4, 47.2, 51.2, 1.1))
    # The contact end: a dark laminate with the traces showing as fine lines.
    dark = "#1b1c20"
    t.shell(t.R(0, 60, 54, 20, 0), dark, edge=1.4, shade=0.14)
    for i in range(19):
        x = 4.5 + i * 2.5
        t.raw('<path d="%s" fill="#c9a34a" fill-opacity="0.55"/>' % path(t.R(x, 70.5, 1.1, 8.2, 0.2)))
    t.arrow(27, 64.4, 5.0, 3.0, dark)
    return t


def atari(id="atari", body="#222327"):
    """Atari 2600 cartridge: 81 x 98 mm, the label on its face and a narrower connector end."""
    t = Template(id, 81, 98, label=("#5a3413", "#ffffff"))
    t.outline = t.P([(0, 0, 2), (81, 0, 2), (81, 84.5, 1.2), (75.6, 86.5, 0.8), (75.6, 98, 1.2), (5.4, 98, 1.2), (5.4, 86.5, 0.8), (0, 84.5, 1.2)])
    t.shell(t.outline, body, shade=0.18, grain=0.09)
    t.well(t.R(4.4, 4.4, 72.2, 73.6, 2.0), darken(body, 0.2), depth=2.2)
    t.art(t.R(5.6, 5.6, 69.8, 71.2, 1.4))
    t.line(1.2, 84.6, 79.8, 84.6, 0.45, dark=0.6, light=0.2)
    for i in range(3):
        t.line(9, 89.6 + i * 2.4, 72, 89.6 + i * 2.4, 0.35, dark=0.5, light=0.14)
    return t


def cabinet(id="arcade", body="#20232b", trim="#d2a531"):
    """An upright arcade cabinet, seen from the front. The game shows on its screen."""
    t = Template(id, 84, 122, label=("#101114", "#ffffff"))
    t.outline = t.P([(3, 0, 2.5), (81, 0, 2.5), (81, 20, 0.8), (84, 24, 0.8), (84, 122, 1.6), (0, 122, 1.6), (0, 24, 0.8), (3, 20, 0.8)])
    t.shell(t.outline, body, shade=0.16)
    # The side panels' trim.
    for x in (1.0, 83.0):
        t.raw('<path d="M%s,%s L%s,%s" stroke="%s" stroke-opacity="0.85" stroke-width="%s"/>' % (f(PAD + x * t.s), f(PAD + 26 * t.s), f(PAD + x * t.s), f(PAD + 120 * t.s), trim, f(0.7 * t.s)))
    # The lit marquee.
    marquee = path(t.R(6.4, 3.4, 71.2, 13.2, 1.2))
    glow = t.gradient([(0, lighten(trim, 0.6)), (0.5, lighten(trim, 0.25)), (1, trim)])
    t.raw('<path d="%s" fill="%s"/><path d="%s" fill="none" stroke="#000" stroke-opacity="0.5" stroke-width="2"/>' % (marquee, glow, marquee))
    for i in range(3):
        t.raw('<path d="%s" fill="#fff" fill-opacity="0.55"/>' % path(t.R(25.5 + i * 12, 8.4, 9, 3.2, 1.6)))
    # Screen and bezel.
    t.well(t.R(5.0, 21.4, 74, 60.2, 1.6), "#0c0d10", depth=2.6)
    t.art(t.R(8.6, 24.6, 66.8, 53.8, 2.4), gloss=0.12)
    # Control panel: a stick and three buttons.
    panel = t.gradient([(0, lighten(body, 0.2)), (1, lighten(body, 0.06))])
    t.raw('<path d="%s" fill="%s"/>' % (path(t.P([(1.8, 84.4, 0.8), (82.2, 84.4, 0.8), (84, 98.4, 0.8), (0, 98.4, 0.8)])), panel))
    t.line(1.6, 84.5, 82.4, 84.5, 0.4, dark=0.6, light=0.3)
    t.line(0.8, 98.4, 83.2, 98.4, 0.5, dark=0.6, light=0.2)
    (sx, sy, _), = t.P([(21, 91.6, 0)])
    k = t.s
    t.raw('<ellipse cx="%s" cy="%s" rx="%s" ry="%s" fill="#000" fill-opacity="0.55"/>' % (f(sx), f(sy + 1.6 * k), f(4.4 * k), f(1.9 * k)))
    t.raw('<path d="M%s,%s L%s,%s" stroke="#9a9da3" stroke-width="%s" stroke-linecap="round"/>' % (f(sx), f(sy + 1.2 * k), f(sx), f(sy - 3.0 * k), f(1.4 * k)))
    ball = t.uid("r")
    t.defs.append('<radialGradient id="%s" cx="0.35" cy="0.3" r="0.8"><stop offset="0" stop-color="#ff8f85"/><stop offset="0.5" stop-color="#d2322a"/><stop offset="1" stop-color="#7c1511"/></radialGradient>' % ball)
    t.raw('<circle cx="%s" cy="%s" r="%s" fill="url(#%s)"/>' % (f(sx), f(sy - 4.2 * k), f(3.2 * k), ball))
    for i, colour in enumerate(("#d2322a", "#e0b93a", "#3d7fd6")):
        (bx, by, _), = t.P([(46 + i * 10.5, 92.2 - (i % 2) * 2.2, 0)])
        t.raw('<ellipse cx="%s" cy="%s" rx="%s" ry="%s" fill="#000" fill-opacity="0.5"/>' % (f(bx), f(by + 0.9 * k), f(3.6 * k), f(2.5 * k)))
        t.raw('<ellipse cx="%s" cy="%s" rx="%s" ry="%s" fill="%s"/>' % (f(bx), f(by), f(3.2 * k), f(2.2 * k), colour))
        t.raw('<ellipse cx="%s" cy="%s" rx="%s" ry="%s" fill="#fff" fill-opacity="0.35"/>' % (f(bx - 0.6 * k), f(by - 0.7 * k), f(1.6 * k), f(0.9 * k)))
    # Coin door and kick plate.
    t.well(t.R(29, 102.6, 26, 14.6, 1.2), darken(body, 0.25), depth=2.0)
    for x in (34.2, 44.8):
        t.raw('<path d="%s" fill="#e8742c" fill-opacity="0.9"/>' % path(t.R(x, 105.6, 5, 7, 0.8)))
        t.raw('<path d="%s" fill="#000" fill-opacity="0.6"/>' % path(t.R(x + 2.0, 107.3, 1.0, 3.6, 0.4)))
    t.line(1.2, 118.6, 82.8, 118.6, 0.45, dark=0.6, light=0.2)
    return t


def generic(id="cart", body="#5a5d63"):
    """A plain cartridge, for platforms without a drawing of their own: 108 x 72 mm."""
    t = Template(id, 108, 72, label=("#2b2d31", "#ffffff"))
    t.outline = t.P([(0, 4, 0.8), (4, 0, 1.2), (104, 0, 1.2), (108, 4, 0.8), (108, 72, 1.6), (0, 72, 1.6)])
    t.shell(t.outline, body)
    t.well(t.R(7.4, 5.4, 93.2, 44.2, 2.2), darken(body, 0.12), depth=2.4)
    t.art(t.R(8.8, 6.8, 90.4, 41.4, 1.5))
    for x in (4.4, 93.4):
        for i in range(4):
            t.groove(x, 54.5 + i * 3.4, 10.2, 1.4, radius=0.4)
    t.arrow(54, 60.8, 6.4, 3.8, body)
    return t


TEMPLATES = [
    nes, snes, n64,
    gameboy, lambda: gameboy("gbc", "#6f5fa6", ("#33285c", "#ffffff")), gba,
    card, lambda: card("3ds", "#d5d7da"), switch_card,
    lambda: case("case-black", "#1d1f23"),
    lambda: case("case-white", "#eceef0"),
    lambda: case("case-blue", "#3b9fd8"),
    lambda: case("case-clear", "#8a8e96"),
    lambda: case("case-green", "#7fbf3f"),
    lambda: case("case-darkgreen", "#2e5a33"),
    jewel, lambda: jewel("jewel-white", "#e4e5e8"), umd,
    genesis, master_system, small, lambda: small("mini-grey", "#b9bbc0", ("#3a3d42", "#ffffff")),
    hucard, atari, cabinet, generic,
]


# ── Build ───────────────────────────────────────────────────────────────

def render(template, svg_dir=None):
    svg = template.svg()
    os.makedirs(OUT_PNG, exist_ok=True)
    target = os.path.join(OUT_PNG, template.id + ".png")
    source = os.path.join(svg_dir or tempfile.gettempdir(), template.id + ".svg")
    with open(source, "w") as fh:
        fh.write(svg)
    subprocess.run(["rsvg-convert", source, "-o", target], check=True)
    if not svg_dir:
        os.remove(source)
    return target


def table(templates):
    rows = []
    for t in templates:
        ax, ay, aw, ah = bounds(t.window)
        bx, by, bw, bh = bounds(t.outline)
        rows.append('            new("%s", %d, %d, new(%s, %s, %s, %s), %s, new(%s, %s, %s, %s), 0x%s, 0x%s,\n                "%s"),'
                    % (t.id, t.w, t.h, f(ax), f(ay), f(aw), f(ah), f(t.art_radius), f(bx), f(by), f(bw), f(bh),
                       t.label[0].lstrip("#").upper(), t.label[1].lstrip("#").upper(), t.ring()))
    return ("// Written by scripts/cartridges.py together with Assets/Cartridges/*.png. Change the drawings there, not here.\n"
            "using System.Collections.Generic;\n\n"
            "namespace Scarlett.Services.Library\n{\n"
            "    internal static partial class CartridgeTemplates\n    {\n"
            "        public static readonly IReadOnlyList<CartridgeTemplate> All = new CartridgeTemplate[]\n        {\n"
            + "\n".join(rows) + "\n        };\n    }\n}\n")


def main():
    svg_dir = sys.argv[sys.argv.index("--svg") + 1] if "--svg" in sys.argv else None
    if svg_dir:
        os.makedirs(svg_dir, exist_ok=True)
    templates = [make() for make in TEMPLATES]
    for t in templates:
        print(render(t, svg_dir))
    if svg_dir:
        import json
        with open(os.path.join(svg_dir, "templates.json"), "w") as fh:
            json.dump([{"id": t.id, "w": t.w, "h": t.h, "art": bounds(t.window), "radius": t.art_radius, "box": bounds(t.outline), "ring": t.ring()} for t in templates], fh)
    with open(OUT_CS, "w") as fh:
        fh.write(table(templates))
    print(len(templates), "templates")


if __name__ == "__main__":
    main()
