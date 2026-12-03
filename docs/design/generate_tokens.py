#!/usr/bin/env python3
"""Generate the HTML preview token sheet from the WinUI runtime tokens.

App.xaml is the single source of truth. The generated CSS is consumed by the
local preview pages so mockups cannot silently drift away from the shipped UI.
"""

from __future__ import annotations

import re
import xml.etree.ElementTree as ET
from pathlib import Path

SCRIPT_DIR = Path(__file__).resolve().parent
APP_XAML = SCRIPT_DIR.parent.parent / "Netch.App" / "App.xaml"
OUTPUT_CSS = SCRIPT_DIR / "tokens.generated.css"

NS = {"x": "http://schemas.microsoft.com/winfx/2006/xaml"}
P = "{http://schemas.microsoft.com/winfx/2006/xaml/presentation}"
X = "{http://schemas.microsoft.com/winfx/2006/xaml}"

BRUSH_MAP = {
    "--bg": "NetchAppBackground",
    "--sidebar": "NetchSidebarFill",
    "--surface": "NetchSurface",
    "--surface2": "NetchSurfaceHover",
    "--surface3": "NetchInnerFill",
    "--border": "NetchStroke",
    "--border2": "NetchStrokeStrong",
    "--t1": "NetchText1",
    "--t2": "NetchText2",
    "--t3": "NetchText3",
    "--accent": "AccentFillColorDefaultBrush",
    "--accent-h": "NetchAccentHover",
    "--accent-t": "AccentTextFillColorPrimaryBrush",
    "--ok": "NetchSuccess",
    "--warn": "NetchWarning",
    "--danger": "NetchDanger",
    "--nav-active": "NetchNavSelectedFill",
}

FONT_MAP = {
    "--fs-display": "NetchFontSizeDisplay",
    "--fs-title": "NetchFontSizeTitle",
    "--fs-heading": "NetchFontSizeHeading",
    "--fs-body": "NetchFontSizeBody",
    "--fs-caption": "NetchFontSizeCaption",
    "--fs-micro": "NetchFontSizeMicro",
}

HEX = re.compile(r"^#([0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")


def parse_color(value: str) -> tuple[int, int, int, float]:
    """Return (r, g, b, alpha) from a WinUI hex color string."""
    match = HEX.match(value.strip())
    if not match:
        raise ValueError(f"Unsupported color token: {value}")
    digits = match.group(1)
    if len(digits) == 6:
        return tuple(int(digits[i : i + 2], 16) for i in (0, 2, 4)) + (1.0,)  # type: ignore[return-value]
    alpha = int(digits[0:2], 16) / 255.0
    return tuple(int(digits[i : i + 2], 16) for i in (2, 4, 6)) + (alpha,)  # type: ignore[return-value]


def css_color(rgb: tuple[int, ...], alpha: float | None = None) -> str:
    r, g, b = rgb[:3]
    a = rgb[3] if len(rgb) > 3 and alpha is None else (1.0 if alpha is None else alpha)
    rounded = round(a, 3)
    if rounded >= 1:
        return f"#{r:02X}{g:02X}{b:02X}"
    if rounded <= 0:
        return "transparent"
    return f"rgba({r},{g},{b},{rounded:g})"


def scale_alpha(value: tuple[int, int, int, float], factor: float) -> str:
    return css_color(value, value[3] * factor)


def main() -> None:
    root = ET.parse(APP_XAML).getroot()
    resources = root.find(f"{P}Application.Resources/{P}ResourceDictionary")

    brushes: dict[str, dict[str, tuple[int, int, int, float]]] = {}
    theme_dicts = resources.find(f"{P}ResourceDictionary.ThemeDictionaries")
    for dictionary in theme_dicts:
        theme = dictionary.attrib.get(
            "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
        )
        if theme not in ("Light", "Dark"):
            continue
        brushes[theme] = {}
        for brush in dictionary.findall(f"{P}SolidColorBrush"):
            key = brush.attrib.get(
                "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
            )
            color = brush.attrib.get("Color", "")
            if key and HEX.match(color):
                brushes[theme][key] = parse_color(color)

    fonts: dict[str, str] = {}
    for node in resources.findall("x:Double", NS):
        key = node.attrib.get("{http://schemas.microsoft.com/winfx/2006/xaml}Key")
        if key in FONT_MAP.values():
            fonts[key] = node.text.strip()

    lines = [
        "/* GENERATED FILE - do not edit by hand.",
        "   Source: Netch.App/App.xaml",
        "   Regenerate: python docs/design/generate_tokens.py",
        "   Loaded after the inline <style> in preview/ui-2.7*.html. */",
        "",
    ]

    for theme in ("Dark", "Light"):
        values = brushes[theme]
        lines.append(f':root[data-theme="{theme.lower()}"]{{')
        for css_key, xaml_key in BRUSH_MAP.items():
            lines.append(f"  {css_key}:{css_color(values[xaml_key])};")
        lines.append(f"  --accent-soft:{scale_alpha(values['AccentFillColorDefaultBrush'], 0.18 if theme == 'Dark' else 0.11)};")
        lines.append(f"  --accent-line:{scale_alpha(values['AccentFillColorDefaultBrush'], 0.46 if theme == 'Dark' else 0.40)};")
        lines.append(f"  --ok-soft:{scale_alpha(values['NetchSuccess'], 0.13 if theme == 'Dark' else 0.10)};")
        lines.append(f"  --warn-soft:{scale_alpha(values['NetchWarning'], 0.13 if theme == 'Dark' else 0.10)};")
        lines.append(f"  --danger-soft:{scale_alpha(values['NetchDanger'], 0.13 if theme == 'Dark' else 0.10)};")
        lines.append(f"  --track:{css_color(values['NetchInnerFill'])};")
        lines.append(f"  --grid:{scale_alpha(values['NetchStroke'], 0.35)};")
        lines.append(
            "  --shadow:0 8px 28px rgba(0,0,0,.28);"
            if theme == "Dark"
            else "  --shadow:0 10px 30px rgba(16,24,40,.10);"
        )
        lines.append("}")
        lines.append("")

    lines.append(":root{")
    for css_key, xaml_key in FONT_MAP.items():
        lines.append(f"  {css_key}:{fonts[xaml_key]}px;")
    lines.append("}")
    lines.append("")
    lines.extend(
        [
            "/* Runtime typography drives the mockup fonts too. */",
            "body{font-size:var(--fs-body)}",
            ".hero h2{font-size:var(--fs-display)}",
            ".tools h1,.topbar .ttl,.page-title{font-size:var(--fs-title)}",
            ".card-h h3,.kpi .lab,.navitem,.status .st{font-size:var(--fs-heading)}",
            ".tools .sub,.topbar .crumb,.hero .desc,.tag,.pill,.cap{font-size:var(--fs-caption)}",
            ".navgroup .gl,.kpi .sub,.status .sd,.legend,.card-h .hint{font-size:var(--fs-micro)}",
            "",
        ]
    )

    OUTPUT_CSS.write_text("\n".join(lines), encoding="utf-8")
    print(f"wrote {OUTPUT_CSS.relative_to(SCRIPT_DIR.parent.parent.parent)}")


if __name__ == "__main__":
    main()
