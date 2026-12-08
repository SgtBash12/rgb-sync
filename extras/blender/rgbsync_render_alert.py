bl_info = {
    "name": "RgbSync render alert",
    "author": "RgbSync",
    "version": (1, 0, 0),
    "blender": (3, 0, 0),
    "location": "Runs in the background",
    "description": "Pulses the PC lighting green when a render finishes and red when it is cancelled (needs RgbSync running).",
    "category": "Render",
}

# How it works: when a render ends, this writes an empty file into %APPDATA%\RgbSync\signals.
# RgbSync watches that folder and pulses the case. Nothing leaves the PC.

import os
import bpy
from bpy.app.handlers import persistent


def _signal(name):
    folder = os.path.join(os.environ.get("APPDATA", os.path.expanduser("~")), "RgbSync", "signals")
    try:
        os.makedirs(folder, exist_ok=True)
        with open(os.path.join(folder, name), "w") as f:
            f.write("1")
    except OSError:
        pass  # Never interfere with Blender if the folder cannot be written.


@persistent
def _on_complete(scene, *args):
    _signal("render-done")


@persistent
def _on_cancel(scene, *args):
    _signal("render-failed")


def register():
    bpy.app.handlers.render_complete.append(_on_complete)
    bpy.app.handlers.render_cancel.append(_on_cancel)


def unregister():
    for lst, fn in ((bpy.app.handlers.render_complete, _on_complete), (bpy.app.handlers.render_cancel, _on_cancel)):
        if fn in lst:
            lst.remove(fn)
