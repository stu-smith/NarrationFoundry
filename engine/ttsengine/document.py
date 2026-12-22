"""Builds engine Documents from plain text plus annotated regions.

The studio stores a sample as plain text and a list of regions (character ranges with
properties). Regions may overlap freely, which the brace markup in markup.py cannot express,
so this module builds the Documents directly:

  * prosody properties become Spans (the engine sums overlapping spans),
  * pronunciation / stress become misaki links in the G2P text ([word](/IPA/), [word](+1)),
  * say-as respellings are kept for engines without phoneme input,
  * pause before / after become Pauses.

Each text line becomes one Document. Whitespace runs collapse to a single space as in
markup.parse, and every Document keeps a map back to offsets in the original text so token
timings can be reported against the text the user edited.
"""

from __future__ import annotations

import re
from bisect import bisect_left
from dataclasses import dataclass, field

from .markup import DEFAULT_CONTOUR_SEMITONES, Contour, Controls, Document, Pause, Span


@dataclass
class Region:
    start: int
    end: int
    pronunciation: str | None = None
    say_as: str | None = None  # a respelling, for engines without phoneme input
    stress: float | None = None
    pitch: float | None = None
    rate: float | None = None
    contour: str | None = None  # "rise" | "fall"
    contour_semitones: float | None = None
    range: float | None = None
    volume: float | None = None
    energy: float | None = None
    pause_before_ms: float | None = None
    pause_after_ms: float | None = None

    @classmethod
    def from_json(cls, d: dict) -> "Region":
        return cls(
            start=int(d["start"]),
            end=int(d["end"]),
            pronunciation=(d.get("pronunciation") or None),
            say_as=((d.get("sayAs") or "").strip() or None),
            stress=d.get("stress"),
            pitch=d.get("pitch"),
            rate=d.get("rate"),
            contour=(d.get("contour") or None),
            contour_semitones=d.get("contourSemitones"),
            range=d.get("pitchRange"),
            volume=d.get("volume"),
            energy=d.get("energy"),
            pause_before_ms=d.get("pauseBeforeMs"),
            pause_after_ms=d.get("pauseAfterMs"),
        )

    def controls(self) -> Controls | None:
        if all(v is None for v in (self.pitch, self.rate, self.contour, self.range, self.volume, self.energy)):
            return None
        contour = None
        if self.contour in ("rise", "fall"):
            contour = Contour(self.contour, self.contour_semitones if self.contour_semitones is not None
                              else DEFAULT_CONTOUR_SEMITONES)
        rate = self.rate if self.rate and self.rate > 0 else 1.0
        return Controls(pitch=self.pitch or 0.0, rate=rate, contour=contour, range=self.range,
                        vol=self.volume or 0.0, energy=self.energy or 0.0)


@dataclass
class Line:
    doc: Document
    orig: list[int] = field(default_factory=list)  # original text offset of each visible char

    def vis_offset(self, offset: int) -> int:
        """Visible offset for an original-text offset (number of visible chars before it)."""
        return bisect_left(self.orig, offset)

    def orig_range(self, vis: tuple[int, int]) -> tuple[int, int]:
        a, b = vis
        return self.orig[a], self.orig[b - 1] + 1


def _is_word(ch: str) -> bool:
    return ch.isalnum() or ch in "'’-"


def _link_feature(r: Region) -> str | None:
    if r.pronunciation:
        ps = r.pronunciation.strip().strip("/").replace(")", "").replace("(", "")
        return f"/{ps}/" if ps else None
    if r.stress is not None and r.stress != 0:
        s = float(r.stress)
        return f"{int(s):+d}" if s.is_integer() else f"{s:+g}"
    return None


SENTENCE_END = ".!?…"
CLOSERS = "\"')]”’»"


def sentence_breaks(visible: str) -> list[tuple[int, int]]:
    """(start, end) of each sentence-ending punctuation run (closing quotes included) that has more
    of the line after it. Abbreviations such as "e.g. this" are skipped by requiring the next
    sentence to start with a capital, digit or opening quote."""
    breaks = []
    for m in re.finditer(rf"[{re.escape(SENTENCE_END)}]+[{re.escape(CLOSERS)}]*(?= +(\S))", visible):
        nxt = visible[m.end():].lstrip()[:1]
        if nxt and (nxt.isupper() or nxt.isdigit() or nxt in "\"'“‘(«"):
            breaks.append((m.start(), m.end()))
    return breaks


def add_sentence_pauses(doc: Document, seconds: float, breath: bool) -> None:
    """A pause at the end of each sentence but the line's last. A pause the regions already put at
    that point is lengthened (and gets the breath) rather than adding a second one."""
    for a, b in sentence_breaks(doc.visible):
        # The word before the punctuation ends at a; a region pause there or just after counts.
        existing = [p for p in doc.pauses if a <= p.offset <= b + 1]
        if existing:
            for p in existing:
                p.seconds = max(p.seconds, seconds)
                p.breath = p.breath or breath
        else:
            doc.pauses.append(Pause(b, seconds, breath))
    doc.pauses.sort(key=lambda p: p.offset)


def build(text: str, regions: list[Region], sentence_pause_ms: float = 0.0,
          breaths: bool = False) -> tuple[list[Line], list[str]]:
    """Split text into lines and apply regions. Returns (lines, warnings). With sentence_pause_ms,
    extra silence goes between sentences within a line; with breaths, those pauses are marked as
    places for a breath (the engine lengthens them to fit one)."""
    warnings: list[str] = []
    lines: list[Line] = []
    pos = 0
    for raw in text.split("\n"):
        ls, le = pos, pos + len(raw)
        pos = le + 1
        vis: list[str] = []
        orig: list[int] = []
        for i in range(ls, le):
            ch = text[i]
            if ch.isspace():
                if vis and vis[-1] != " ":
                    vis.append(" ")
                    orig.append(i)
                continue
            # misaki treats [..](..) as link syntax and has no escape, so neutralise brackets.
            vis.append({"[": "(", "]": ")"}.get(ch, ch))
            orig.append(i)
        if vis and vis[-1] == " ":
            vis.pop()
            orig.pop()
        if not vis:
            continue
        line = Line(Document("", "".join(vis)), orig)
        visible = line.doc.visible

        def clip(r: Region) -> tuple[int, int] | None:
            a, b = max(r.start, ls), min(r.end, le)
            if a >= b:
                return None
            va, vb = line.vis_offset(a), line.vis_offset(b)
            return (va, vb) if va < vb else None

        def whole_words(r: Region) -> tuple[int, int] | None:
            rng = clip(r)
            if not rng:
                return None
            a, b = rng
            while a > 0 and _is_word(visible[a - 1]) and _is_word(visible[a]):
                a -= 1
            while b < len(visible) and _is_word(visible[b]) and _is_word(visible[b - 1]):
                b += 1
            while a < b and visible[a] == " ":
                a += 1
            while b > a and visible[b - 1] == " ":
                b -= 1
            return (a, b) if a < b else None

        # Pronunciation and stress links: whole words only, no overlaps (first one wins).
        links: list[tuple[int, int, str]] = []
        for r in sorted(regions, key=lambda r: (r.start, -r.end)):
            feature = _link_feature(r)
            rng = whole_words(r) if feature else None
            if not rng:
                continue
            a, b = rng
            if links and a < links[-1][1]:
                warnings.append(f"Pronunciation for '{visible[a:b]}' overlaps another pronunciation and was ignored")
                continue
            if r.end > le:
                warnings.append(f"Pronunciation for '{visible[a:b]}' crosses a line break; only this line's part is used")
            links.append((a, b, feature))

        g2p, cursor = [], 0
        for a, b, feature in links:
            g2p.append(visible[cursor:a])
            g2p.append(f"[{visible[a:b]}]({feature})")
            cursor = b
        g2p.append(visible[cursor:])
        line.doc.g2p_text = "".join(g2p)

        # Respellings: whole words, no overlaps (first one wins).
        for r in sorted(regions, key=lambda r: (r.start, -r.end)):
            rng = whole_words(r) if r.say_as else None
            if not rng:
                continue
            if line.doc.respellings and rng[0] < line.doc.respellings[-1][1]:
                warnings.append(f"Say-as for '{visible[rng[0]:rng[1]]}' overlaps another and was ignored")
                continue
            line.doc.respellings.append((rng[0], rng[1], r.say_as))

        for r in regions:
            controls = r.controls()
            rng = clip(r) if controls else None
            if rng:
                line.doc.spans.append(Span(rng[0], rng[1], controls))
            if r.pause_before_ms and ls <= r.start <= le:
                line.doc.pauses.append(Pause(line.vis_offset(r.start), r.pause_before_ms / 1000))
            if r.pause_after_ms and ls <= r.end <= le:
                line.doc.pauses.append(Pause(line.vis_offset(r.end), r.pause_after_ms / 1000))
        if sentence_pause_ms > 0 or breaths:
            add_sentence_pauses(line.doc, max(sentence_pause_ms, 0.0) / 1000, breaths)
        else:
            line.doc.pauses.sort(key=lambda p: p.offset)
        lines.append(line)
    return lines, warnings
