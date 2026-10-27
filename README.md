# Floor Planner

A single-file, self-contained WPF app (.NET 8) for sketching floor layouts with boxes
that carry real feet-and-inches dimensions.

## Run it

`FloorPlanner.exe` — one file, no installer, no .NET runtime needed. Copy it anywhere.

## Rebuild

```bash
.\publish.ps1   # -> FloorPlanner.exe
```

Every build is kept: the current one at the top level, and a copy per version in `Versions\Archive` (not in git; each version's program is also on the GitHub Releases page). A version that's already archived is refused, so raise `<Version>` in the csproj first.

## How it works

1. **Drag a rectangle** on the empty canvas, then type the floor's real width and length
   in feet and inches. That rectangle becomes the **parent**.
2. **Drag inside the parent** to add child boxes. A child's real size is whatever fraction
   of the parent you drew — sketch a tiny box and it really is tiny in feet and inches.
3. Children can never overlap each other and never leave the parent. When something is in
   the way they slide along it instead of stopping dead.

## Controls

| Action | Input |
| --- | --- |
| New box | drag on empty space inside the parent |
| Move | drag a box, or arrow keys |
| Nudge step | arrow = 1", Shift+arrow = 1 ft, Ctrl+arrow = 1/4" |
| Resize | **Alt + drag** anywhere inside a box — the nearest corner follows the mouse, the opposite corner stays pinned |
| Resize a group, each keeping its own size | select several, then **Alt + drag** (scales the group proportionally) |
| Make every selected box one identical size | **Alt + Shift + drag** |
| Rotate | **Alt + wheel** — 5° per notch, 45° with Alt+Shift+wheel |
| Box-select | **Alt + drag** on empty space |
| Add/remove one box from the selection | **Ctrl + click** |
| Select all / clear | Ctrl+A / Esc |
| Delete selection | Delete or Backspace |
| Zoom / pan / fit | wheel / middle-drag / F |
| Undo / redo | Ctrl+Z / Ctrl+Y |
| New / open / save / save as | Ctrl+N / Ctrl+O / Ctrl+S / Ctrl+Shift+S |

Rotation and resizing are rejected (with a reason in the top-left readout) whenever the
result would overlap another box or cross a parent wall.

## Typing dimensions

The side panel and the parent dialog accept architectural input:
`12' 6"`, `12'-6 1/2"`, `30"`, `24 ft 6 in`, or a bare `8` (read as feet).
Everything is stored and displayed to the nearest 1/16".

## Files

| File | Contents |
| --- | --- |
| `Geometry.cs` | vectors, oriented bounding boxes, separating-axis overlap test, feet/inch parse + format |
| `Model.cs` | `BoxNode`, `PlanDocument`, placement/arrangement validation, JSON persistence |
| `PlanCanvas.cs` | the drawing surface: world↔screen transform, all mouse/key gestures, rendering |
| `MainWindow.cs` | toolbar, properties panel, status bar, keyboard map, file commands |
| `DimensionDialog.cs` | the feet/inches prompt for the parent floor |

Boxes are stored in real-world inches relative to the parent's top-left corner, so the
view scale is purely presentational — zooming never changes a dimension.

## Download

Download `FloorPlanner.exe` from the [latest release](https://github.com/DontGoToCollege/FloorPlanner/releases/latest). It's a single program: no installer, just run it.

## License

MIT: free for anyone to use, change and share. See [LICENSE](LICENSE).
