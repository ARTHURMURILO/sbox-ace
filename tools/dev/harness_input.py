"""In-engine player input (bind) simulation shared by probe-run and editor-ctl.

"Pressing a bind" means firing the action a real key/mouse press would fire, e.g.
``spawnmenu`` (Q), ``attack1`` (MOUSE1), ``attack2`` (MOUSE2), ``reload`` (R),
``use`` (E), ``Forward`` (W). We land on the engine's own input event entry point,
``Sandbox.Input.OnButton(ButtonCode, keyName, down)`` (internal, reached by
reflection), using the action's configured keyboard code from the live input table.
While the down event is held, ``Input.Down(action)`` stays true across frames and
``Input.Pressed(action)`` fires on the first frame - exactly like a real key.

Why not ``Input.SetAction``: it sets the action for the current input frame only, so
a one-shot call never keeps a held bind (or a Pressed-driven tool action) alive.

The engine's ``OnButton`` takes the *keyboard code* from the action table (e.g.
``Q``, ``mouse1``, ``shift``, ``1``), not the display origin (``Left Shift`` fails).
This module resolves that table at runtime, so custom bindings keep working.

This is deliberately in-engine: the harness never injects OS-level keyboard/mouse
events, never focuses the game window and never touches the user's desktop.
"""

import json
import math

# Resolve an action name to (__kbd, __code, __on) in C#. Placeholders filled by
# _resolve(): __ACTION__ -> JSON string literal of the action name.
_RESOLVE = r'''
var __act = __ACTION__;
var __on = typeof(Sandbox.Input).GetMethod("OnButton", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
var __find = typeof(Sandbox.Input).GetMethod("FindInputActionByName", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
if ( __on == null || __find == null ) return "input-api-missing";
object __ia = null;
try { __ia = __find.Invoke(null, new object[] { __act }); } catch (Exception) { }
if ( __ia == null ) return "unknown-action:" + __act;
var __prop = __ia.GetType().GetProperty("KeyboardCode", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
var __kbd = __prop?.GetValue(__ia) as string;
if ( string.IsNullOrEmpty(__kbd) ) return "no-key-code:" + __act;
string __codeName;
var __kbdLower = __kbd.ToLowerInvariant();
switch ( __kbdLower )
{
    case "space": __codeName = "KEY_SPACE"; break;
    case "shift": __codeName = "KEY_LSHIFT"; break;
    case "alt": __codeName = "KEY_LALT"; break;
    case "ctrl": __codeName = "KEY_LCONTROL"; break;
    case "tab": __codeName = "KEY_TAB"; break;
    case "enter": __codeName = "KEY_ENTER"; break;
    case "escape": __codeName = "KEY_ESCAPE"; break;
    case "backspace": __codeName = "KEY_BACKSPACE"; break;
    case "up": __codeName = "KEY_UP"; break;
    case "down": __codeName = "KEY_DOWN"; break;
    case "left": __codeName = "KEY_LEFT"; break;
    case "right": __codeName = "KEY_RIGHT"; break;
    case "mouse1": __codeName = "MouseLeft"; break;
    case "mouse2": __codeName = "MouseRight"; break;
    case "mouse3": __codeName = "MouseMiddle"; break;
    case "mouse4": __codeName = "MouseBack"; break;
    case "mouse5": __codeName = "MouseForward"; break;
    case "mwheelup": __codeName = "MouseWheelUp"; break;
    case "mwheeldown": __codeName = "MouseWheelDown"; break;
    default: __codeName = "KEY_" + __kbd.ToUpper(); break;
}
var __bcT = typeof(Sandbox.Input).Assembly.GetType("NativeEngine.ButtonCode");
if ( __bcT == null ) return "button-code-type-missing";
object __code;
try { __code = Enum.Parse(__bcT, __codeName); } catch (Exception) { return "unmapped-key:" + __kbd + " (" + __codeName + ")"; }
'''


def _resolve(action):
    return _RESOLVE.replace("__ACTION__", json.dumps(str(action)))


def parse_press_spec(spec):
    """Parse a probe-run --press spec.

    ACTION              tap: hold 150 ms, then release
    ACTION@SECONDS      hold for SECONDS, then release
    ACTION@hold         press now, leave held until the end of the run
    Returns (action, hold_ms, leave_down). Raises ValueError on bad input.
    """
    raw = str(spec).strip()
    if not raw:
        raise ValueError("empty press spec")
    action, sep, opt = raw.partition("@")
    action = action.strip()
    if not action:
        raise ValueError(f"bad press spec '{spec}' (missing action name)")
    if not sep:
        return action, 150, False
    if not opt.strip():
        raise ValueError(f"bad press spec '{spec}' (missing hold time after @)")
    opt = opt.strip().lower()
    if opt == "hold":
        return action, 0, True
    try:
        seconds = float(opt)
    except ValueError:
        raise ValueError(f"bad press spec '{spec}' (use ACTION, ACTION@SECONDS or ACTION@hold)")
    if not math.isfinite(seconds) or seconds < 0 or seconds > 3600:
        raise ValueError(f"bad press spec '{spec}' (hold seconds must be between 0 and 3600)")
    return action, int(round(seconds * 1000)), False


def press_snippet(action, hold_ms=150, leave_down=False):
    """run_csharp body: press one action down, hold, release (or leave down)."""
    hold_ms = int(hold_ms)
    parts = [_resolve(action)]
    parts.append('__on.Invoke(null, new object[] { __code, __kbd, true });')
    if leave_down:
        parts.append('return "pressed " + __act + " (key " + __kbd + ", left held down)";')
    else:
        parts.append(f'await Task.Delay({hold_ms});')
        parts.append('__on.Invoke(null, new object[] { __code, __kbd, false });')
        parts.append(f'return "pressed " + __act + " (key " + __kbd + ", held {hold_ms}ms)";')
    return "\n".join(parts)


def release_snippet(action):
    """run_csharp body: release one action that was left held down."""
    return "\n".join([
        _resolve(action),
        '__on.Invoke(null, new object[] { __code, __kbd, false });',
        'return "released " + __act + " (key " + __kbd + ")";',
    ])


def binds_snippet():
    """run_csharp body: list every input action with its keyboard code and display origin."""
    return r'''
var __sb = new System.Text.StringBuilder();
var __t = typeof(Sandbox.Input).Assembly.GetType("Sandbox.InputAction");
foreach ( var __a in Sandbox.Input.GetActions() )
{
    string __name = __t.GetProperty("Name")?.GetValue(__a)?.ToString() ?? "?";
    string __kbd = __t.GetProperty("KeyboardCode")?.GetValue(__a)?.ToString() ?? "?";
    __sb.AppendLine(__name + " | key=" + __kbd + " | origin=" + Sandbox.Input.GetButtonOrigin(__name));
}
return __sb.ToString();
'''


def dumps(obj):
    """C#-safe JSON string literal for a Python string."""
    return json.dumps(obj)
