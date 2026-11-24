"""Conservative schematic geometry. A crossing is NOT a junction without a dot.

Coordinates are PDF points (72 pt/inch), including OCR/raster detections.
No electrical component is traversed as a conductor.
"""
from __future__ import annotations

import math
from collections import defaultdict
from dataclasses import dataclass


@dataclass(frozen=True)
class Segment:
    a: tuple[float, float]
    b: tuple[float, float]

    @property
    def length(self) -> float:
        return math.dist(self.a, self.b)


def point_distance(p: tuple[float, float], line: Segment) -> float:
    dx, dy = line.b[0] - line.a[0], line.b[1] - line.a[1]
    size = dx * dx + dy * dy
    t = max(0., min(1., ((p[0] - line.a[0]) * dx + (p[1] - line.a[1]) * dy) / size)) if size else 0.
    return math.dist(p, (line.a[0] + t * dx, line.a[1] + t * dy))


def intersection(left: Segment, right: Segment) -> tuple[float, float] | None:
    x, y = left.a
    dx, dy = left.b[0] - x, left.b[1] - y
    u, v = right.a
    ex, ey = right.b[0] - u, right.b[1] - v
    det = dx * ey - dy * ex
    if abs(det) < 1e-8:
        return None
    t = ((u - x) * ey - (v - y) * ex) / det
    s = ((u - x) * dy - (v - y) * dx) / det
    if -1e-6 <= t <= 1 + 1e-6 and -1e-6 <= s <= 1 + 1e-6:
        return (x + t * dx, y + t * dy)
    return None


class Union:
    def __init__(self, count: int):
        self.parent = list(range(count))

    def find(self, value: int) -> int:
        while self.parent[value] != value:
            self.parent[value] = self.parent[self.parent[value]]
            value = self.parent[value]
        return value

    def join(self, a: int, b: int) -> None:
        self.parent[self.find(b)] = self.find(a)


def connected_segments(lines: list[Segment], junctions: list[tuple[float, float]],
                       tolerance: float = 1.5) -> tuple[list[int], list[tuple[float, float]]]:
    """Endpoint contact/T contact/collinear overlap connect; naked X crossings don't.

    Spatial indexing bounds pair comparisons. Raster crossings remain pending until
    a human accepts the detected junction; the extraction stage calls this without dots.
    """
    if len(lines) > 25000:
        raise ValueError("PDF 单页线段超过 25000，请裁剪有效电路区域后重试。")
    bins: dict[tuple[int, int], list[int]] = defaultdict(list)
    union = Union(len(lines))
    crossings: set[tuple[float, float]] = set()
    endpoint_bins: dict[tuple[int, int], list[int]] = defaultdict(list)
    for index, line in enumerate(lines):
        for point in (line.a, line.b):
            endpoint_bins[(round(point[0] / tolerance), round(point[1] / tolerance))].append(index)
    split_crossings = []
    for indexes in endpoint_bins.values():
        if len(set(indexes)) < 4:
            continue
        points = [p for i in set(indexes) for p in (lines[i].a, lines[i].b)]
        for point in points:
            rays = set()
            for i in set(indexes):
                for near, far in ((lines[i].a, lines[i].b), (lines[i].b, lines[i].a)):
                    if math.dist(near, point) <= tolerance:
                        rays.add(round(math.atan2(far[1] - near[1], far[0] - near[0]), 2))
            if len(rays) >= 4 and not any(math.dist(point, dot) <= tolerance + 1 for dot in junctions):
                split_crossings.append(point)
    for i, line in enumerate(lines):
        low_x, high_x = sorted((line.a[0], line.b[0]))
        low_y, high_y = sorted((line.a[1], line.b[1]))
        cells = [(x, y) for x in range(math.floor((low_x - tolerance) / 32), math.floor((high_x + tolerance) / 32) + 1)
                 for y in range(math.floor((low_y - tolerance) / 32), math.floor((high_y + tolerance) / 32) + 1)]
        neighbors = {j for cell in cells for j in bins[cell]}
        for j in neighbors:
            other = lines[j]
            contact = any(point_distance(p, other) <= tolerance for p in (line.a, line.b)) or any(
                point_distance(p, line) <= tolerance for p in (other.a, other.b))
            cross = intersection(line, other)
            dotted = cross is not None and any(math.dist(cross, dot) <= tolerance + 1 for dot in junctions)
            split = next((p for p in split_crossings if point_distance(p, line) <= tolerance and
                          point_distance(p, other) <= tolerance), None)
            if split is not None:
                # A vector export can split an X into four endpoint-touching strokes.
                # Preserve each collinear axis, but require a dot before joining axes.
                dx, dy = line.b[0] - line.a[0], line.b[1] - line.a[1]
                ex, ey = other.b[0] - other.a[0], other.b[1] - other.a[1]
                collinear = abs(dx * ey - dy * ex) < 1e-6
                contact = contact and collinear
                crossings.add((round(split[0], 2), round(split[1], 2)))
            if contact or dotted:
                union.join(i, j)
            elif cross is not None:
                crossings.add((round(cross[0], 2), round(cross[1], 2)))
        for cell in cells:
            bins[cell].append(i)
    return [union.find(i) for i in range(len(lines))], sorted(crossings)


def nearest_segment(point: tuple[float, float], lines: list[Segment], distance: float,
                    roots: list[int] | None = None) -> int | None:
    if not lines:
        return None
    ranked = sorted((point_distance(point, line), i) for i, line in enumerate(lines))
    if ranked[0][0] > distance:
        return None
    # A label/pin close to different crossing wires is ambiguous, never pick arbitrarily.
    if len(ranked) > 1 and abs(ranked[1][0] - ranked[0][0]) < .25:
        distinct = roots is None or roots[ranked[0][1]] != roots[ranked[1][1]]
        if distinct:
            return None
    return ranked[0][1]
