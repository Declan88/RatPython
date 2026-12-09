"""
The player options (Modules/settings.py) as UI controls - shared by the main menu's settings card and the pause menu,
so both always offer the same options. Changes apply immediately and are saved. They're split into categories, one
tab each (see _CATEGORIES), and the page area is as big as the biggest tab's, so switching tabs never resizes or
moves the card.

Every option reads the same way: a slider has its name on the left, its current value on the right and a line on
what it does under it; a checkbox has a line under it saying what turning it off (or on) changes.
"""

from . import theme
from .controls import Checkbox, Slider
from .widgets import Anchor, Button, Label, Panel

_WIDTH = 440              # every row's width (logical px)
_TAB_GAP = 8
_CHECK_SIZE = 34          # a checkbox row's height - its box is this square
_TEXT = 24                # option names
_NOTE = 18                # the explanation line under an option
_HEADING = 18             # section headings within a tab


class _Pages(Panel):
    """Holds every tab's page in the same spot, one shown at a time, and measures as the BIGGEST of them (hidden
    ones too), so the card keeps one size whichever tab is open."""

    def measure(self, parent_w, parent_h):
        w, h = 0.0, 0.0
        for page in self.children:
            pw, ph = page.measure(parent_w, parent_h)
            w, h = max(w, pw), max(h, ph)
        return w, h


def add_settings_options(card):
    """Adds the options to `card` (a vertical Panel): a title, a row of category tabs, and under them the chosen
    category's page (the first one's to begin with)."""
    card.add(Label("SETTINGS", font_size=30, color=theme.ACCENT, font=theme.title_font_path()))
    tabs = card.add(Panel(layout="horizontal", spacing=_TAB_GAP, fit_content=True))
    card.add(Panel(size=(_WIDTH, 2), color=theme.CARD_BORDER))
    pages = card.add(_Pages())
    tab_width = (_WIDTH - _TAB_GAP * (len(_CATEGORIES) - 1)) / len(_CATEGORIES)
    buttons = []

    def show(index):
        for i, (page, button) in enumerate(zip(pages.children, buttons)):
            page.visible = i == index
            button.normal_color = theme.ACCENT_DIM if i == index else theme.BUTTON["color"]

    for i, (title, build) in enumerate(_CATEGORIES):
        buttons.append(tabs.add(Button(title, on_click=lambda i=i: show(i), size=(tab_width, 44), font_size=21,
                                       **theme.BUTTON)))
        page = pages.add(Panel(layout="vertical", spacing=10, fit_content=True))
        build(page)
    show(0)


# ---- building blocks ----------------------------------------------------------------------------------------------

def _heading(page, text):
    """A small section title within a tab, with a little room above it when it starts a later section."""
    if page.children:
        page.add(Panel(size=(1, 6)))
    page.add(Label(text.upper(), font_size=_HEADING, color=theme.ACCENT))


def _note(parent, text, indent=0):
    """The muted explanation line under an option."""
    return parent.add(Label(text, font_size=_NOTE, color=theme.MUTED, offset=(indent, 0)))


def _option(page, text, name, note=None):
    """A checkbox bound to settings.<name>, with its explanation (`note`) under its label."""
    from Modules.settings import settings

    def changed(checked):
        setattr(settings, name, checked)
        settings.save()
    row = page.add(Panel(layout="vertical", spacing=0, fit_content=True))
    row.add(Checkbox(text, checked=getattr(settings, name), on_toggle=changed, font_size=_TEXT,
                     size=(_WIDTH, _CHECK_SIZE)))
    if note:
        _note(row, note, indent=_CHECK_SIZE + 10)
    return row


def _slider_row(page, text, note=None, **slider_kw):
    """A named slider: its name on the left and its value (returned, for the caller to keep up to date) on the
    right, the slider under them and, given a `note`, what it does under that. Returns (slider, value label)."""
    head = page.add(Panel(size=(_WIDTH, 30)))
    head.add(Label(text, font_size=_TEXT, anchor=Anchor.MIDDLE_LEFT))
    value = head.add(Label("", font_size=_TEXT, color=theme.ACCENT, anchor=Anchor.MIDDLE_RIGHT))
    slider = page.add(Slider(size=(_WIDTH, 28), **slider_kw))
    if note:
        _note(page, note)
    return slider, value


# ---- the categories -----------------------------------------------------------------------------------------------

_FPS_MIN, _FPS_MAX, _FPS_STEP = 30, 300, 10
_FPS_UNCAPPED_STOP = _FPS_MAX + _FPS_STEP     # the slider's last stop, past 300: no limit


def _video(page):
    _heading(page, "Frame rate")
    _frame_rate(page)
    _heading(page, "Graphics")
    _option(page, "Reflections (SSR)", "ssr", "Off: water uses a cheap reflection.")
    _option(page, "Gibs on death", "gibs", "Off: deaths are a blood burst instead.")
    _option(page, "Bloom", "bloom", "Off: lights and bright effects don't glow.")


def _frame_rate(page):
    """The frame rate the game shows: a slider from 30 to 300 (its last stop: uncapped) and a "match the monitor"
    box - the default, the monitor's refresh rate. The value at the slider is what you'll see; the game loop runs
    FPS_HEADROOM above it without drawing the extra frames (window.frame_rate_limit)."""
    from Modules.settings import settings
    from Modules.Window.window import monitor_refresh_rate

    controls = {}

    def monitor_rate():
        return min(_FPS_MAX, max(_FPS_MIN, monitor_refresh_rate()))

    def show_value():
        limit = settings.fps_limit
        controls["value"].text = ("Uncapped" if limit < 0 else f"Monitor ({monitor_rate()} FPS)" if limit == 0
                                  else f"{limit} FPS")

    def slider_changed(position):
        settings.fps_limit = -1 if position >= _FPS_UNCAPPED_STOP else int(position)
        controls["match"].checked = False
        show_value()
        settings.save()

    def match_toggled(checked):
        # Ticking it goes back to the monitor's rate; unticking keeps that rate, now as a fixed choice.
        settings.fps_limit = 0 if checked else monitor_rate()
        controls["slider"].set_value(monitor_rate(), notify=False)
        show_value()
        settings.save()

    value = settings.fps_limit
    start = _FPS_UNCAPPED_STOP if value < 0 else (value or monitor_rate())
    controls["slider"], controls["value"] = _slider_row(
        page, "Max frame rate",
        value=start, min_value=_FPS_MIN, max_value=_FPS_UNCAPPED_STOP, step=_FPS_STEP, on_change=slider_changed)
    controls["match"] = page.add(Checkbox("Match monitor refresh rate", checked=value == 0, on_toggle=match_toggled,
                                          font_size=_TEXT, size=(_WIDTH, _CHECK_SIZE)))
    show_value()


def _hud(page):
    _heading(page, "Damage numbers")
    _option(page, "Show damage numbers", "damage_numbers", "The damage each hit does, over the player hit.")
    _option(page, "Combine hit + explosion damage", "combine_explosion_damage",
            "One total for a hit and its blast, not two numbers.")


def _controller(page):
    from Modules.settings import settings

    def sensitivity_changed(value):
        settings.controller_sensitivity = round(value, 2)
        value_label.text = f"{settings.controller_sensitivity:.2f}x"
        settings.save()

    _heading(page, "Aiming")
    _, value_label = _slider_row(page, "Look sensitivity", "How fast the right stick turns the view.",
                                 value=settings.controller_sensitivity, min_value=0.3, max_value=2.5, step=0.05,
                                 on_change=sensitivity_changed)
    value_label.text = f"{settings.controller_sensitivity:.2f}x"
    _option(page, "Invert look up/down", "controller_invert_y", "Pushing the stick up looks down.")
    _option(page, "Aim assist", "aim_assist", "Pulls your aim onto players near the crosshair.")
    _heading(page, "Feedback")
    _option(page, "Vibration", "controller_vibration", "Rumble when you shoot, hit, get hit and die.")


# The settings' categories, one tab each, in order: (tab title, what fills its page).
_CATEGORIES = (
    ("VIDEO", _video),
    ("HUD", _hud),
    ("CONTROLLER", _controller),
)
