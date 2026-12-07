"""
Spawn virtual DualShock 4 pads (via ViGEmBus) to test up to 8 human players in Boomerang Fu.
All players are virtual pads; the keyboard drives whichever pad is selected (P1 by default).

Setup (once):
    pip install vgamepad keyboard
    (vgamepad's install launches the ViGEmBus driver installer -> accept the UAC prompt)
In game: Options -> turn XInput OFF (DS4 pads are HID, so Rewired sees all of them via Raw Input).

Usage:
    python fake_pads.py [--pads 8] [--dash cross] [--melee square] [--throw r2] [--invert-y]

Controls (global; the keys below are hidden from the game while a pad is selected):
    W A S D      left stick + d-pad of the selected pad
    J / K / L    dash / melee / throw (held while the key is held)
    Enter        options (Start / pause)
    Backspace    circle (back)
    1..8         tap dash (= lobby join) on pad 1..8 without selecting it
    alt+1..8     select pad 1..8 for keyboard control
    alt+0        deselect (keyboard goes back to the game)
    ctrl+alt+q   unplug all pads and quit

Rewired assigns joysticks to players in connection order; pads are connected 1..8 in order,
so pad N should become lobby player N if no other controller is plugged in.
"""
import argparse
import threading
import time

import keyboard
import vgamepad as vg

BUTTONS = {
    "cross": vg.DS4_BUTTONS.DS4_BUTTON_CROSS,
    "circle": vg.DS4_BUTTONS.DS4_BUTTON_CIRCLE,
    "square": vg.DS4_BUTTONS.DS4_BUTTON_SQUARE,
    "triangle": vg.DS4_BUTTONS.DS4_BUTTON_TRIANGLE,
    "l1": vg.DS4_BUTTONS.DS4_BUTTON_SHOULDER_LEFT,
    "r1": vg.DS4_BUTTONS.DS4_BUTTON_SHOULDER_RIGHT,
    "options": vg.DS4_BUTTONS.DS4_BUTTON_OPTIONS,
    "share": vg.DS4_BUTTONS.DS4_BUTTON_SHARE,
}
TRIGGERS = ("l2", "r2")
CHOICES = list(BUTTONS) + list(TRIGGERS)

DPAD = {
    (0, 1): vg.DS4_DPAD_DIRECTIONS.DS4_BUTTON_DPAD_NORTH,
    (1, 1): vg.DS4_DPAD_DIRECTIONS.DS4_BUTTON_DPAD_NORTHEAST,
    (1, 0): vg.DS4_DPAD_DIRECTIONS.DS4_BUTTON_DPAD_EAST,
    (1, -1): vg.DS4_DPAD_DIRECTIONS.DS4_BUTTON_DPAD_SOUTHEAST,
    (0, -1): vg.DS4_DPAD_DIRECTIONS.DS4_BUTTON_DPAD_SOUTH,
    (-1, -1): vg.DS4_DPAD_DIRECTIONS.DS4_BUTTON_DPAD_SOUTHWEST,
    (-1, 0): vg.DS4_DPAD_DIRECTIONS.DS4_BUTTON_DPAD_WEST,
    (-1, 1): vg.DS4_DPAD_DIRECTIONS.DS4_BUTTON_DPAD_NORTHWEST,
}


def set_control(pad, name, pressed):
    """Press/release a button or trigger by name (no pad.update())."""
    if name == "l2":
        pad.left_trigger_float(value_float=1.0 if pressed else 0.0)
    elif name == "r2":
        pad.right_trigger_float(value_float=1.0 if pressed else 0.0)
    elif pressed:
        pad.press_button(button=BUTTONS[name])
    else:
        pad.release_button(button=BUTTONS[name])


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--pads", type=int, default=8, choices=range(1, 9), help="number of virtual pads (default 8)")
    ap.add_argument("--dash", choices=CHOICES, default="cross", help="pad control for J / lobby join (default cross)")
    ap.add_argument("--melee", choices=CHOICES, default="square", help="pad control for K (default square)")
    ap.add_argument("--throw", choices=CHOICES, default="r2", help="pad control for L (default r2)")
    ap.add_argument("--invert-y", action="store_true", help="flip W/S if up/down are reversed")
    args = ap.parse_args()

    pads = []
    for _ in range(args.pads):
        pads.append(vg.VDS4Gamepad())
        time.sleep(0.3)  # connect one at a time so Rewired assigns them in order
    print(f"Connected {len(pads)} virtual DS4 pads. J={args.dash} K={args.melee} L={args.throw}")

    # keyboard key -> pad control (held for as long as the key is held)
    action_keys = {"j": args.dash, "k": args.melee, "l": args.throw, "enter": "options", "backspace": "circle"}
    move_keys = "wasd"
    up_sign = -1.0 if args.invert_y else 1.0

    lock = threading.Lock()
    state = {"pad": None, "index": None, "held": set()}
    captured = set(move_keys) | set(action_keys)

    def push():
        pad, held = state["pad"], state["held"]
        if pad is None:
            return
        x = ("d" in held) - ("a" in held)
        y = ("w" in held) - ("s" in held)
        pad.left_joystick_float(x_value_float=float(x), y_value_float=up_sign * float(y))
        pad.directional_pad(direction=DPAD.get((x, y), vg.DS4_DPAD_DIRECTIONS.DS4_BUTTON_DPAD_NONE))
        for key, control in action_keys.items():
            set_control(pad, control, key in held)
        pad.update()

    # One permanent suppressing hook (the keyboard lib can't reliably unhook per-key hooks that share
    # a callback). Returning False blocks the event from the game; True lets it through.
    def on_key(e):
        name = (e.name or "").lower()
        if name not in captured or state["pad"] is None:
            return True
        with lock:
            if e.event_type == keyboard.KEY_DOWN:
                state["held"].add(name)
            else:
                state["held"].discard(name)
            push()
        return False

    keyboard.hook(on_key, suppress=True)

    def select(index):
        with lock:
            # release everything on the previously selected pad
            state["held"].clear()
            push()
            state["index"] = index
            state["pad"] = pads[index] if index is not None else None
        print(f"Keyboard -> P{index + 1}" if index is not None else "Keyboard -> game")

    def tap_dash(index):
        def run():
            pad = pads[index]
            print(f"P{index + 1}: dash/join")
            with lock:
                set_control(pad, args.dash, True)
                pad.update()
            time.sleep(0.1)
            with lock:
                # don't release if the keyboard is currently holding J on this pad
                held = state["index"] == index and "j" in state["held"]
                set_control(pad, args.dash, held)
                pad.update()
        threading.Thread(target=run, daemon=True).start()

    for i in range(len(pads)):
        keyboard.add_hotkey(str(i + 1), lambda i=i: tap_dash(i))
        keyboard.add_hotkey(f"alt+{i + 1}", lambda i=i: select(i))
    keyboard.add_hotkey("alt+0", lambda: select(None))

    select(0)
    print("Ready. ctrl+alt+q to unplug pads and quit.")
    keyboard.wait("ctrl+alt+q")
    select(None)
    for pad in pads:
        pad.reset()
        pad.update()
    del pads  # VDS4Gamepad disconnects on garbage collection
    print("Pads removed.")


if __name__ == "__main__":
    main()
