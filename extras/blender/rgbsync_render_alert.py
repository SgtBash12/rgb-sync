bl_info = {
    "name": "Control Center render alert",
    "author": "Control Center",
    "version": (2, 0, 0),
    "blender": (3, 0, 0),
    "location": "Runs in the background",
    "description": "Pulses the PC lighting when a render finishes or is cancelled, and lists renders in Control Center (needs Control Center running).",
    "category": "Render",
}

# How it works: when a render starts or ends, this writes a small file into %APPDATA%\RgbSync\signals. The file for a
# start holds the name of the .blend file. Control Center watches that folder, pulses the case and keeps the render's
# temperatures and power under History. Nothing leaves the PC.

import os
import bpy
from bpy.app.handlers import persistent


def _signal(name, text="1"):
    folder = os.path.join(os.environ.get("APPDATA", os.path.expanduser("~")), "RgbSync", "signals")
    try:
        os.makedirs(folder, exist_ok=True)
        with open(os.path.join(folder, name), "w", encoding="utf-8") as f:
            f.write(text)
    except OSError:
        pass  # Never interfere with Blender if the folder cannot be written.


@persistent
def _on_start(scene, *args):
    # Once per render or animation, not once per frame.
    name = os.path.splitext(os.path.basename(bpy.data.filepath))[0]
    _signal("render-started", name or "Untitled")


@persistent
def _on_complete(scene, *args):
    _signal("render-done")


@persistent
def _on_cancel(scene, *args):
    _signal("render-failed")


def register():
    bpy.app.handlers.render_init.append(_on_start)
    bpy.app.handlers.render_complete.append(_on_complete)
    bpy.app.handlers.render_cancel.append(_on_cancel)


def unregister():
    for lst, fn in ((bpy.app.handlers.render_init, _on_start), (bpy.app.handlers.render_complete, _on_complete), (bpy.app.handlers.render_cancel, _on_cancel)):
        if fn in lst:
            lst.remove(fn)
