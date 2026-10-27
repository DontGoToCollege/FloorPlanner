using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FloorPlanner;

/// <summary>
/// The drawing surface. Everything is stored in real-world inches; the view is a
/// scale + offset on top of that, so a tiny hand-drawn box automatically gets a
/// tiny real-world size relative to the parent shell.
/// </summary>
internal sealed class PlanCanvas : FrameworkElement
{
    // ------------------------------------------------------------------ state

    private enum Mode { None, DrawParent, DrawChild, Move, Resize, Rubber, Pan }

    public PlanDocument Doc { get; private set; } = new();

    private readonly HashSet<int> _sel = new();
    public IReadOnlyCollection<int> SelectedIds => _sel;
    public int SelectionCount => _sel.Count;
    public BoxNode? SingleSelection => _sel.Count == 1 ? Doc.FindById(_sel.First()) : null;

    public double Scale { get; private set; } = 1.0;      // screen px per inch
    private Vec _origin = new(0, 0);                      // screen px of world (0,0)

    public bool ShowGrid { get; set; } = true;
    public bool ShowLabels { get; set; } = true;
    public bool SnapEnabled { get; set; } = true;

    private Mode _mode = Mode.None;
    private bool _pendingFit;

    private Point _startScreen, _curScreen;
    private Vec _startWorld, _curWorld;

    private readonly Dictionary<int, BoxNode> _origs = new();     // geometry at drag start
    private Vec _lastGoodDelta;

    // single-box resize anchor
    private int _refId;
    private double _refAngle;
    private Vec _refAnchor;
    private int _signX = 1, _signY = 1;
    private bool _uniformResize;

    // group resize
    private bool _groupResize;
    private Aabb _groupStart;
    private Vec _groupAnchor;

    private bool _rubberAdditive;
    private Vec _panOriginStart;

    private string _hud = "";

    // undo / redo
    private readonly List<PlanDocument> _undo = new();
    private readonly List<PlanDocument> _redo = new();
    private int _lastUndoTick;

    public event Action? SelectionChanged;
    public event Action? DocumentChanged;
    public event Action? ViewChanged;

    /// <summary>Raised when the user finishes drawing the very first (parent) box.</summary>
    public event Func<double, double, (double w, double h)?>? ParentDimensionsRequested;

    public PlanCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        FocusVisualStyle = null;
    }

    // ------------------------------------------------------------------ transforms

    private Point W2S(Vec w) => new(w.X * Scale + _origin.X, w.Y * Scale + _origin.Y);
    private Point W2S(double x, double y) => new(x * Scale + _origin.X, y * Scale + _origin.Y);
    private Vec S2W(Point p) => new((p.X - _origin.X) / Scale, (p.Y - _origin.Y) / Scale);

    public void FitView()
    {
        if (!Doc.HasParent) { InvalidateVisual(); return; }
        if (ActualWidth < 10 || ActualHeight < 10) { _pendingFit = true; return; }

        const double margin = 70;
        double aw = Math.Max(50, ActualWidth - 2 * margin);
        double ah = Math.Max(50, ActualHeight - 2 * margin);
        Scale = Math.Min(aw / Doc.ParentWidth, ah / Doc.ParentHeight);
        _origin = new Vec((ActualWidth - Doc.ParentWidth * Scale) / 2,
                          (ActualHeight - Doc.ParentHeight * Scale) / 2);
        _pendingFit = false;
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (_pendingFit) FitView();
        InvalidateVisual();
    }

    private void ZoomAt(Point screenPoint, double factor)
    {
        var before = S2W(screenPoint);
        Scale = Math.Clamp(Scale * factor, 0.02, 40.0);
        // keep the world point under the cursor pinned
        _origin = new Vec(screenPoint.X - before.X * Scale, screenPoint.Y - before.Y * Scale);
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ document ops

    public void NewPlan()
    {
        PushUndo(force: true);
        Doc = new PlanDocument();
        _sel.Clear();
        _mode = Mode.None;
        _hud = "";
        RaiseAll();
        InvalidateVisual();
    }

    public void LoadDocument(PlanDocument doc)
    {
        PushUndo(force: true);
        Doc = doc;
        _sel.Clear();
        _mode = Mode.None;
        FitView();
        RaiseAll();
        InvalidateVisual();
    }

    private void RaiseAll()
    {
        SelectionChanged?.Invoke();
        DocumentChanged?.Invoke();
    }

    private void PushUndo(bool force = false, int coalesceMs = 0)
    {
        int now = Environment.TickCount;
        if (!force && coalesceMs > 0 && _undo.Count > 0 && now - _lastUndoTick < coalesceMs) return;
        _lastUndoTick = now;
        _undo.Add(Doc.Clone());
        if (_undo.Count > 200) _undo.RemoveAt(0);
        _redo.Clear();
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Add(Doc.Clone());
        Doc = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _sel.RemoveWhere(id => Doc.FindById(id) == null);
        RaiseAll();
        InvalidateVisual();
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Add(Doc.Clone());
        Doc = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _sel.RemoveWhere(id => Doc.FindById(id) == null);
        RaiseAll();
        InvalidateVisual();
    }

    public void SelectAll()
    {
        _sel.Clear();
        foreach (var c in Doc.Children) _sel.Add(c.Id);
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    public void ClearSelection()
    {
        if (_sel.Count == 0) return;
        _sel.Clear();
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    public void DeleteSelection()
    {
        if (_sel.Count == 0) return;
        PushUndo(force: true);
        Doc.Children.RemoveAll(c => _sel.Contains(c.Id));
        _sel.Clear();
        _hud = "";
        RaiseAll();
        InvalidateVisual();
    }

    /// <summary>Arrow-key nudge, in inches.</summary>
    public void NudgeSelection(double dxIn, double dyIn)
    {
        if (_sel.Count == 0 || !Doc.HasParent) return;

        var originals = new Dictionary<int, BoxNode>();
        foreach (var id in _sel)
        {
            var b = Doc.FindById(id);
            if (b != null) originals[id] = b.Clone();
        }
        if (originals.Count == 0) return;

        var delta = ClampGroupDelta(originals.Values, new Vec(dxIn, dyIn));
        var accepted = FindAcceptableDelta(originals, delta, Vec_Zero);
        if (accepted.Length < 1e-9)
        {
            _hud = "Blocked — another box or the parent wall is in the way";
            InvalidateVisual();
            return;
        }

        PushUndo(coalesceMs: 700);
        foreach (var kv in originals)
        {
            var live = Doc.FindById(kv.Key)!;
            live.CenterX = kv.Value.CenterX + accepted.X;
            live.CenterY = kv.Value.CenterY + accepted.Y;
        }
        _hud = _sel.Count == 1
            ? $"Moved to {Dim.Format(Doc.FindById(_sel.First())!.CenterX)}, {Dim.Format(Doc.FindById(_sel.First())!.CenterY)}"
            : $"Moved {_sel.Count} boxes";
        DocumentChanged?.Invoke();
        InvalidateVisual();
    }

    private static readonly Vec Vec_Zero = new(0, 0);

    /// <summary>Alt + wheel rotation, degrees, about each box's own centre.</summary>
    public void RotateSelection(double degrees)
    {
        if (_sel.Count == 0) return;

        var proposed = new Dictionary<int, BoxNode>();
        foreach (var id in _sel)
        {
            var b = Doc.FindById(id);
            if (b == null) continue;
            var p = b.Clone();
            p.Rotation = Normalize(p.Rotation + degrees);
            proposed[id] = p;
        }
        if (!Doc.IsArrangementValid(proposed))
        {
            _hud = "Rotation blocked (would overlap or leave the parent)";
            InvalidateVisual();
            return;
        }
        PushUndo(coalesceMs: 700);
        foreach (var kv in proposed) Doc.FindById(kv.Key)!.Rotation = kv.Value.Rotation;
        _hud = _sel.Count == 1
            ? $"Rotation {Doc.FindById(_sel.First())!.Rotation:0.#}°"
            : $"Rotated {_sel.Count} boxes";
        DocumentChanged?.Invoke();
        InvalidateVisual();
    }

    private static double Normalize(double deg)
    {
        deg %= 360;
        if (deg < 0) deg += 360;
        return Math.Round(deg, 3);
    }

    /// <summary>Apply typed-in values from the properties panel. Returns false if illegal.</summary>
    public bool TryEditSelected(double? w, double? h, double? cx, double? cy, double? rot, string? name)
    {
        var b = SingleSelection;
        if (b == null) return false;
        var p = b.Clone();
        if (w.HasValue) p.Width = Math.Max(Dim.MinSizeInches, Dim.Snap16(w.Value));
        if (h.HasValue) p.Height = Math.Max(Dim.MinSizeInches, Dim.Snap16(h.Value));
        if (cx.HasValue) p.CenterX = Dim.Snap16(cx.Value);
        if (cy.HasValue) p.CenterY = Dim.Snap16(cy.Value);
        if (rot.HasValue) p.Rotation = Normalize(rot.Value);

        if (!Doc.IsPlacementValid(b.Id, p.ToObb()))
        {
            _hud = "Rejected: that would overlap another box or leave the parent";
            InvalidateVisual();
            return false;
        }
        PushUndo(force: true);
        b.CopyGeometryFrom(p);
        if (name != null) b.Name = name;
        _hud = $"{(string.IsNullOrEmpty(b.Name) ? "Box " + b.Id : b.Name)}: {b.SizeLabel}";
        DocumentChanged?.Invoke();
        InvalidateVisual();
        return true;
    }

    /// <summary>Resize the parent shell. Children that no longer fit block the change.</summary>
    public bool TrySetParentSize(double widthInches, double heightInches)
    {
        widthInches = Dim.Snap16(Math.Max(12, widthInches));
        heightInches = Dim.Snap16(Math.Max(12, heightInches));

        double oldW = Doc.ParentWidth, oldH = Doc.ParentHeight;
        Doc.ParentWidth = widthInches; Doc.ParentHeight = heightInches;
        bool ok = Doc.Children.All(c => Doc.IsInsideParent(c.ToObb()));
        if (!ok)
        {
            Doc.ParentWidth = oldW; Doc.ParentHeight = oldH;
            _hud = "Cannot shrink: existing boxes would fall outside the parent";
            InvalidateVisual();
            return false;
        }
        FitView();
        DocumentChanged?.Invoke();
        return true;
    }

    public void CreateParent(double widthInches, double heightInches)
    {
        PushUndo(force: true);
        Doc = new PlanDocument
        {
            HasParent = true,
            ParentWidth = Dim.Snap16(widthInches),
            ParentHeight = Dim.Snap16(heightInches)
        };
        _sel.Clear();
        FitView();
        _hud = $"Parent {Dim.Format(Doc.ParentWidth)} × {Dim.Format(Doc.ParentHeight)} — now drag inside it to add rooms";
        RaiseAll();
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ mouse

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();

        if (e.ChangedButton == MouseButton.Middle)
        {
            _mode = Mode.Pan;
            _startScreen = e.GetPosition(this);
            _panOriginStart = _origin;
            CaptureMouse();
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left) return;

        _startScreen = _curScreen = e.GetPosition(this);
        _startWorld = _curWorld = S2W(_startScreen);

        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (!Doc.HasParent)
        {
            _mode = Mode.DrawParent;
            CaptureMouse();
            InvalidateVisual();
            return;
        }

        var hit = Doc.HitTest(_startWorld);

        if (alt && hit != null)
        {
            BeginResize(hit, uniform: shift);
        }
        else if (alt && hit == null)
        {
            _mode = Mode.Rubber;
            _rubberAdditive = ctrl || shift;
            if (!_rubberAdditive) { _sel.Clear(); SelectionChanged?.Invoke(); }
            CaptureMouse();
        }
        else if (ctrl && hit != null)
        {
            if (!_sel.Remove(hit.Id)) _sel.Add(hit.Id);
            SelectionChanged?.Invoke();
            InvalidateVisual();
            return;
        }
        else if (hit != null)
        {
            if (!_sel.Contains(hit.Id))
            {
                _sel.Clear();
                _sel.Add(hit.Id);
                SelectionChanged?.Invoke();
            }
            BeginMove();
        }
        else
        {
            // empty space
            if (_sel.Count > 0) { _sel.Clear(); SelectionChanged?.Invoke(); }
            bool insideParent = _startWorld.X >= 0 && _startWorld.Y >= 0 &&
                                _startWorld.X <= Doc.ParentWidth && _startWorld.Y <= Doc.ParentHeight;
            if (insideParent)
            {
                _mode = Mode.DrawChild;
                CaptureMouse();
            }
        }
        InvalidateVisual();
    }

    private void BeginMove()
    {
        _mode = Mode.Move;
        _origs.Clear();
        foreach (var id in _sel)
        {
            var b = Doc.FindById(id);
            if (b != null) _origs[id] = b.Clone();
        }
        _lastGoodDelta = new Vec(0, 0);
        PushUndo(force: true);
        CaptureMouse();
    }

    private void BeginResize(BoxNode hit, bool uniform)
    {
        if (!_sel.Contains(hit.Id))
        {
            _sel.Clear();
            _sel.Add(hit.Id);
            SelectionChanged?.Invoke();
        }

        _mode = Mode.Resize;
        _uniformResize = uniform;
        _groupResize = _sel.Count > 1 && !uniform;
        _origs.Clear();
        foreach (var id in _sel)
        {
            var b = Doc.FindById(id);
            if (b != null) _origs[id] = b.Clone();
        }

        _refId = hit.Id;
        _refAngle = hit.AngleRad;

        // Which corner is the user dragging? Whichever quadrant of the box was clicked.
        var obb = hit.ToObb();
        var local = obb.ToLocal(_startWorld);
        _signX = local.X >= 0 ? 1 : -1;
        _signY = local.Y >= 0 ? 1 : -1;
        // The opposite corner stays pinned.
        _refAnchor = obb.ToWorld(new Vec(-_signX * hit.Width / 2, -_signY * hit.Height / 2));

        if (_groupResize)
        {
            _groupStart = GroupBounds(_origs.Values);
            var gc = _groupStart.Center;
            _signX = _startWorld.X >= gc.X ? 1 : -1;
            _signY = _startWorld.Y >= gc.Y ? 1 : -1;
            _groupAnchor = new Vec(_signX > 0 ? _groupStart.MinX : _groupStart.MaxX,
                                   _signY > 0 ? _groupStart.MinY : _groupStart.MaxY);
        }

        PushUndo(force: true);
        CaptureMouse();
    }

    private static Aabb GroupBounds(IEnumerable<BoxNode> boxes)
    {
        var pts = new List<Vec>();
        foreach (var b in boxes) pts.AddRange(b.ToObb().Corners());
        return Aabb.FromPoints(pts);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _curScreen = e.GetPosition(this);
        _curWorld = S2W(_curScreen);

        switch (_mode)
        {
            case Mode.Pan:
                _origin = new Vec(_panOriginStart.X + (_curScreen.X - _startScreen.X),
                                  _panOriginStart.Y + (_curScreen.Y - _startScreen.Y));
                ViewChanged?.Invoke();
                break;
            case Mode.Move:
                DoMove();
                break;
            case Mode.Resize:
                DoResize();
                break;
        }

        if (_mode == Mode.None) UpdateCursor();
        InvalidateVisual();
    }

    private void UpdateCursor()
    {
        if (!Doc.HasParent) { Cursor = Cursors.Cross; return; }
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        var hit = Doc.HitTest(_curWorld);
        Cursor = hit != null ? (alt ? Cursors.SizeNWSE : Cursors.SizeAll) : Cursors.Cross;
    }

    // ---- move ----------------------------------------------------------------

    private void DoMove()
    {
        var raw = _curWorld - _startWorld;
        var delta = RefineDelta(_origs.Values, ClampGroupDelta(_origs.Values, raw));
        var accepted = FindAcceptableDelta(_origs, delta, _lastGoodDelta);
        _lastGoodDelta = accepted;

        foreach (var kv in _origs)
        {
            var live = Doc.FindById(kv.Key);
            if (live == null) continue;
            live.CenterX = kv.Value.CenterX + accepted.X;
            live.CenterY = kv.Value.CenterY + accepted.Y;
        }

        _hud = _sel.Count == 1 && SingleSelection is { } one
            ? $"{one.SizeLabel}   at {Dim.Format(one.CenterX - one.Width / 2)}, {Dim.Format(one.CenterY - one.Height / 2)}"
            : $"Moving {_sel.Count} boxes   Δ {Dim.Format(accepted.X)}, {Dim.Format(accepted.Y)}";
        DocumentChanged?.Invoke();
    }

    /// <summary>Keep the whole group's bounding box inside the parent.</summary>
    private Vec ClampGroupDelta(IEnumerable<BoxNode> boxes, Vec delta)
    {
        var g = GroupBounds(boxes);
        double dx = delta.X, dy = delta.Y;
        if (g.MinX + dx < 0) dx = -g.MinX;
        if (g.MaxX + dx > Doc.ParentWidth) dx = Doc.ParentWidth - g.MaxX;
        if (g.MinY + dy < 0) dy = -g.MinY;
        if (g.MaxY + dy > Doc.ParentHeight) dy = Doc.ParentHeight - g.MaxY;
        return new Vec(dx, dy);
    }

    /// <summary>Try the full delta, then each axis alone, so boxes slide along walls.</summary>
    private Vec FindAcceptableDelta(Dictionary<int, BoxNode> originals, Vec delta, Vec fallback)
    {
        if (TryDelta(originals, delta)) return delta;
        var xOnly = new Vec(delta.X, fallback.Y);
        if (TryDelta(originals, xOnly)) return xOnly;
        var yOnly = new Vec(fallback.X, delta.Y);
        if (TryDelta(originals, yOnly)) return yOnly;
        return fallback;
    }

    private bool TryDelta(Dictionary<int, BoxNode> originals, Vec delta)
    {
        var proposed = new Dictionary<int, BoxNode>(originals.Count);
        foreach (var kv in originals)
        {
            var p = kv.Value.Clone();
            p.CenterX = p.CenterX + delta.X;
            p.CenterY = p.CenterY + delta.Y;
            proposed[kv.Key] = p;
        }
        return Doc.IsArrangementValid(proposed);
    }

    /// <summary>
    /// Turn a raw drag delta into a clean one: snap the moving group's edges to parent
    /// walls and neighbouring boxes when close, otherwise round the delta to 1/16" so
    /// boxes keep landing on architectural values instead of drifting.
    /// </summary>
    private Vec RefineDelta(IEnumerable<BoxNode> moving, Vec delta)
    {
        var boxes = moving as ICollection<BoxNode> ?? moving.ToList();
        double nx = Dim.Snap16(delta.X), ny = Dim.Snap16(delta.Y);

        if (SnapEnabled)
        {
            double tol = 7.0 / Scale;               // ~7 screen px
            var g = GroupBounds(boxes);

            var xGuides = new List<double> { 0, Doc.ParentWidth, Doc.ParentWidth / 2 };
            var yGuides = new List<double> { 0, Doc.ParentHeight, Doc.ParentHeight / 2 };
            foreach (var c in Doc.Children)
            {
                if (_sel.Contains(c.Id)) continue;
                var b = c.ToObb().Bounds();
                xGuides.Add(b.MinX); xGuides.Add(b.MaxX); xGuides.Add(b.Center.X);
                yGuides.Add(b.MinY); yGuides.Add(b.MaxY); yGuides.Add(b.Center.Y);
            }

            double bestX = 0, bestXd = double.MaxValue;
            foreach (double edge in new[] { g.MinX + delta.X, g.MaxX + delta.X, g.Center.X + delta.X })
                foreach (double guide in xGuides)
                {
                    double d = guide - edge;
                    if (Math.Abs(d) < Math.Abs(bestXd)) { bestXd = d; bestX = d; }
                }
            if (Math.Abs(bestXd) <= tol) nx = delta.X + bestX;   // exact, not rounded

            double bestY = 0, bestYd = double.MaxValue;
            foreach (double edge in new[] { g.MinY + delta.Y, g.MaxY + delta.Y, g.Center.Y + delta.Y })
                foreach (double guide in yGuides)
                {
                    double d = guide - edge;
                    if (Math.Abs(d) < Math.Abs(bestYd)) { bestYd = d; bestY = d; }
                }
            if (Math.Abs(bestYd) <= tol) ny = delta.Y + bestY;
        }

        return ClampGroupDelta(boxes, new Vec(nx, ny));
    }

    // ---- resize --------------------------------------------------------------

    private void DoResize()
    {
        var refOrig = _origs.TryGetValue(_refId, out var r) ? r : null;
        if (refOrig == null) return;

        Dictionary<int, BoxNode> proposed;

        if (_groupResize)
        {
            // Proportional group scale: each box keeps its own size relative to the others.
            double newW = Math.Max(Dim.MinSizeInches, _signX * (_curWorld.X - _groupAnchor.X));
            double newH = Math.Max(Dim.MinSizeInches, _signY * (_curWorld.Y - _groupAnchor.Y));
            double sx = _groupStart.Width > 1e-6 ? newW / _groupStart.Width : 1;
            double sy = _groupStart.Height > 1e-6 ? newH / _groupStart.Height : 1;
            sx = Math.Clamp(sx, 0.05, 40);
            sy = Math.Clamp(sy, 0.05, 40);

            proposed = new Dictionary<int, BoxNode>(_origs.Count);
            foreach (var kv in _origs)
            {
                var p = kv.Value.Clone();
                p.CenterX = Dim.Snap16(_groupAnchor.X + (kv.Value.CenterX - _groupAnchor.X) * sx);
                p.CenterY = Dim.Snap16(_groupAnchor.Y + (kv.Value.CenterY - _groupAnchor.Y) * sy);

                double rot = ((kv.Value.Rotation % 180) + 180) % 180;
                if (rot < 0.5 || rot > 179.5)          // axis aligned
                {
                    p.Width = Dim.Snap16(kv.Value.Width * sx);
                    p.Height = Dim.Snap16(kv.Value.Height * sy);
                }
                else if (Math.Abs(rot - 90) < 0.5)      // quarter turned: local axes swapped
                {
                    p.Width = Dim.Snap16(kv.Value.Width * sy);
                    p.Height = Dim.Snap16(kv.Value.Height * sx);
                }
                else                                    // arbitrary angle: uniform, keeps its shape
                {
                    double s = Math.Sqrt(sx * sy);
                    p.Width = Dim.Snap16(kv.Value.Width * s);
                    p.Height = Dim.Snap16(kv.Value.Height * s);
                }
                p.Width = Math.Max(Dim.MinSizeInches, p.Width);
                p.Height = Math.Max(Dim.MinSizeInches, p.Height);
                proposed[kv.Key] = p;
            }
            _hud = $"Scaling {_origs.Count} boxes   {sx * 100:0}% × {sy * 100:0}%  (each keeps its own size)";
        }
        else
        {
            // Size driven by the box under the cursor, anchored on its opposite corner.
            var local = (_curWorld - _refAnchor).Rotate(-_refAngle);
            double newW = Math.Max(Dim.MinSizeInches, Dim.Snap16(_signX * local.X));
            double newH = Math.Max(Dim.MinSizeInches, Dim.Snap16(_signY * local.Y));

            proposed = new Dictionary<int, BoxNode>(_origs.Count);

            if (_uniformResize)
            {
                // Alt+Shift: everything selected becomes exactly this size, centres unchanged.
                foreach (var kv in _origs)
                {
                    var p = kv.Value.Clone();
                    p.Width = newW;
                    p.Height = newH;
                    proposed[kv.Key] = p;
                }
                _hud = $"Uniform size for {_origs.Count} box(es)   {Dim.Format(newW)} × {Dim.Format(newH)}";
            }
            else
            {
                var p = refOrig.Clone();
                p.Width = newW;
                p.Height = newH;
                // anchor stays pinned, so the size is what changes - no centre rounding
                var center = _refAnchor + new Vec(_signX * newW / 2, _signY * newH / 2).Rotate(_refAngle);
                p.CenterX = center.X;
                p.CenterY = center.Y;
                proposed[_refId] = p;
                _hud = $"{Dim.Format(newW)} × {Dim.Format(newH)}   {Dim.FormatArea(newW * newH)}";
            }
        }

        if (Doc.IsArrangementValid(proposed))
        {
            foreach (var kv in proposed) Doc.FindById(kv.Key)?.CopyGeometryFrom(kv.Value);
            DocumentChanged?.Invoke();
        }
        else
        {
            _hud += "   — blocked";
        }
    }

    // ---- release -------------------------------------------------------------

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        var mode = _mode;
        if (mode == Mode.None) return;

        if (e.ChangedButton == MouseButton.Middle && mode == Mode.Pan)
        {
            _mode = Mode.None;
            ReleaseMouseCapture();
            return;
        }
        if (e.ChangedButton != MouseButton.Left && mode != Mode.Pan) return;

        _curScreen = e.GetPosition(this);
        _curWorld = S2W(_curScreen);
        _mode = Mode.None;
        ReleaseMouseCapture();

        switch (mode)
        {
            case Mode.DrawParent: FinishDrawParent(); break;
            case Mode.DrawChild: FinishDrawChild(); break;
            case Mode.Rubber: FinishRubber(); break;
            case Mode.Move:
            case Mode.Resize:
                _origs.Clear();
                DocumentChanged?.Invoke();
                break;
        }
        UpdateCursor();
        InvalidateVisual();
    }

    private void FinishDrawParent()
    {
        double pw = Math.Abs(_curScreen.X - _startScreen.X);
        double ph = Math.Abs(_curScreen.Y - _startScreen.Y);
        if (pw < 24 || ph < 24)
        {
            _hud = "Drag a larger rectangle to create the parent floor.";
            return;
        }
        // Suggest dimensions with the same proportions as the drawn rectangle.
        double longSide = 20 * 12;   // 20 ft on the longer axis
        double sw, sh;
        if (pw >= ph) { sw = longSide; sh = longSide * ph / pw; }
        else { sh = longSide; sw = longSide * pw / ph; }

        var result = ParentDimensionsRequested?.Invoke(Math.Round(sw), Math.Round(sh));
        if (result == null) { InvalidateVisual(); return; }
        CreateParent(result.Value.w, result.Value.h);
    }

    private void FinishDrawChild()
    {
        double x1 = Math.Min(_startWorld.X, _curWorld.X);
        double x2 = Math.Max(_startWorld.X, _curWorld.X);
        double y1 = Math.Min(_startWorld.Y, _curWorld.Y);
        double y2 = Math.Max(_startWorld.Y, _curWorld.Y);
        // Put the drawn corner on a 1/16" value so every edge lands on a clean dimension.
        x1 = Dim.Snap16(Math.Max(0, x1)); y1 = Dim.Snap16(Math.Max(0, y1));
        x2 = Math.Min(Doc.ParentWidth, x2); y2 = Math.Min(Doc.ParentHeight, y2);

        double w = Math.Min(Dim.Snap16(x2 - x1), Doc.ParentWidth - x1);
        double h = Math.Min(Dim.Snap16(y2 - y1), Doc.ParentHeight - y1);
        if (w < Dim.MinSizeInches || h < Dim.MinSizeInches)
        {
            _hud = "Too small — boxes must be at least 3\" per side.";
            return;
        }

        var node = new BoxNode
        {
            Id = Doc.NextId,
            CenterX = x1 + w / 2,
            CenterY = y1 + h / 2,
            Width = w,
            Height = h,
            ColorIndex = Doc.NextId
        };

        if (!Doc.IsPlacementValid(node.Id, node.ToObb()))
        {
            _hud = "Cannot place there — it would overlap an existing box.";
            return;
        }

        PushUndo(force: true);
        Doc.NextId++;
        Doc.Children.Add(node);
        _sel.Clear();
        _sel.Add(node.Id);
        _hud = $"Added {node.SizeLabel}   {Dim.FormatArea(node.AreaSquareInches)}";
        RaiseAll();
    }

    private void FinishRubber()
    {
        double x1 = Math.Min(_startWorld.X, _curWorld.X), x2 = Math.Max(_startWorld.X, _curWorld.X);
        double y1 = Math.Min(_startWorld.Y, _curWorld.Y), y2 = Math.Max(_startWorld.Y, _curWorld.Y);
        if (Math.Abs(x2 - x1) < 1e-6 || Math.Abs(y2 - y1) < 1e-6) return;

        var band = new Obb(new Vec((x1 + x2) / 2, (y1 + y2) / 2), x2 - x1, y2 - y1, 0);
        if (!_rubberAdditive) _sel.Clear();
        foreach (var c in Doc.Children)
        {
            if (Obb.Overlaps(band, c.ToObb())) _sel.Add(c.Id);
        }
        _hud = $"{_sel.Count} box(es) selected";
        SelectionChanged?.Invoke();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (alt)
        {
            if (_sel.Count == 0)
            {
                _hud = "Select a box first, then Alt + wheel to rotate it.";
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            double step = shift ? 45 : 5;
            RotateSelection(e.Delta > 0 ? step : -step);
        }
        else
        {
            ZoomAt(e.GetPosition(this), e.Delta > 0 ? 1.15 : 1 / 1.15);
        }
        e.Handled = true;
    }

    // ------------------------------------------------------------------ rendering

    private static readonly Brush BgBrush = new SolidColorBrush(Color.FromRgb(0x16, 0x1a, 0x20));
    private static readonly Brush ParentFill = new SolidColorBrush(Color.FromRgb(0x21, 0x27, 0x30));
    private static readonly Brush GridMinor = new SolidColorBrush(Color.FromArgb(0x28, 0xff, 0xff, 0xff));
    private static readonly Brush GridMajor = new SolidColorBrush(Color.FromArgb(0x50, 0xff, 0xff, 0xff));
    private static readonly Brush WallBrush = new SolidColorBrush(Color.FromRgb(0xe8, 0xed, 0xf4));
    private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0xf2, 0xf5, 0xfa));
    private static readonly Brush DimBrush = new SolidColorBrush(Color.FromRgb(0x9a, 0xa7, 0xb8));
    private static readonly Brush AccentBrush = new SolidColorBrush(Color.FromRgb(0x4d, 0xa3, 0xff));
    private static readonly Brush BadBrush = new SolidColorBrush(Color.FromRgb(0xff, 0x6b, 0x6b));
    private static readonly Brush HudBg = new SolidColorBrush(Color.FromArgb(0xd8, 0x0d, 0x11, 0x16));

    private static readonly Color[] Palette =
    {
        Color.FromRgb(0x4f, 0x8a, 0xd8), Color.FromRgb(0x59, 0xb2, 0x8a),
        Color.FromRgb(0xd6, 0x9a, 0x4c), Color.FromRgb(0xa9, 0x7b, 0xd6),
        Color.FromRgb(0xd6, 0x6c, 0x8f), Color.FromRgb(0x4c, 0xb8, 0xc4),
        Color.FromRgb(0xb0, 0xb5, 0x50), Color.FromRgb(0x7d, 0x8f, 0xd6),
    };

    static PlanCanvas()
    {
        BgBrush.Freeze(); ParentFill.Freeze(); GridMinor.Freeze(); GridMajor.Freeze();
        WallBrush.Freeze(); TextBrush.Freeze(); DimBrush.Freeze(); AccentBrush.Freeze();
        BadBrush.Freeze(); HudBg.Freeze();
    }

    private double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private FormattedText Text(string s, double size, Brush brush, bool bold = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"),
                         FontStyles.Normal,
                         bold ? FontWeights.SemiBold : FontWeights.Normal,
                         FontStretches.Normal),
            size, brush, Dpi);

    protected override void OnRender(DrawingContext dc)
    {
        var full = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(BgBrush, null, full);   // also makes the element hit-testable

        if (!Doc.HasParent)
        {
            DrawEmptyState(dc);
            DrawHud(dc);
            return;
        }

        DrawParentShell(dc);
        if (ShowGrid) DrawGrid(dc);
        DrawParentDimensions(dc);

        foreach (var c in Doc.Children) DrawChild(dc, c, _sel.Contains(c.Id));

        if (_mode == Mode.DrawChild) DrawNewChildPreview(dc);
        if (_mode == Mode.Rubber) DrawRubber(dc);
        if (_sel.Count > 1) DrawGroupOutline(dc);

        DrawScaleBar(dc);
        DrawHud(dc);
    }

    private void DrawEmptyState(DrawingContext dc)
    {
        if (_mode == Mode.DrawParent)
        {
            var r = new Rect(_startScreen, _curScreen);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x22, 0x4d, 0xa3, 0xff)),
                             new Pen(AccentBrush, 2) { DashStyle = DashStyles.Dash }, r);
            var t = Text($"{r.Width:0} × {r.Height:0} px — release to set real dimensions", 13, TextBrush);
            dc.DrawText(t, new Point(r.Left, Math.Max(0, r.Top - 20)));
            return;
        }

        string[] lines =
        {
            "Drag a rectangle to create the parent floor,",
            "then type its real length and width in feet and inches.",
            "",
            "Everything you draw inside it is measured against that parent."
        };
        double y = ActualHeight / 2 - 46;
        foreach (var line in lines)
        {
            if (line.Length == 0) { y += 14; continue; }
            var t = Text(line, 15, line.StartsWith("Drag") ? TextBrush : DimBrush, line.StartsWith("Drag"));
            dc.DrawText(t, new Point((ActualWidth - t.Width) / 2, y));
            y += 26;
        }
    }

    private void DrawParentShell(DrawingContext dc)
    {
        var tl = W2S(0, 0);
        var br = W2S(Doc.ParentWidth, Doc.ParentHeight);
        var rect = new Rect(tl, br);
        dc.DrawRectangle(ParentFill, null, rect);
        double wall = Math.Clamp(Scale * 6, 3, 9);   // reads as a wall thickness
        dc.DrawRectangle(null, new Pen(WallBrush, wall), rect);
    }

    private void DrawGrid(DrawingContext dc)
    {
        double footPx = 12 * Scale;
        if (footPx < 5) return;
        var pen1 = new Pen(GridMinor, 1);
        var pen5 = new Pen(GridMajor, 1);
        bool drawMinor = footPx >= 9;

        for (int ft = 1; ft * 12 < Doc.ParentWidth; ft++)
        {
            bool major = ft % 5 == 0;
            if (!major && !drawMinor) continue;
            double x = Math.Round(W2S(ft * 12, 0).X) + 0.5;
            dc.DrawLine(major ? pen5 : pen1, new Point(x, W2S(0, 0).Y), new Point(x, W2S(0, Doc.ParentHeight).Y));
        }
        for (int ft = 1; ft * 12 < Doc.ParentHeight; ft++)
        {
            bool major = ft % 5 == 0;
            if (!major && !drawMinor) continue;
            double y = Math.Round(W2S(0, ft * 12).Y) + 0.5;
            dc.DrawLine(major ? pen5 : pen1, new Point(W2S(0, 0).X, y), new Point(W2S(Doc.ParentWidth, 0).X, y));
        }
    }

    private void DrawParentDimensions(DrawingContext dc)
    {
        var tl = W2S(0, 0);
        var br = W2S(Doc.ParentWidth, Doc.ParentHeight);
        var pen = new Pen(DimBrush, 1);

        // top: width
        double yTick = tl.Y - 26;
        dc.DrawLine(pen, new Point(tl.X, yTick), new Point(br.X, yTick));
        dc.DrawLine(pen, new Point(tl.X, yTick - 4), new Point(tl.X, yTick + 4));
        dc.DrawLine(pen, new Point(br.X, yTick - 4), new Point(br.X, yTick + 4));
        var tw = Text(Dim.Format(Doc.ParentWidth), 13, TextBrush, true);
        var twBg = new Rect(new Point((tl.X + br.X) / 2 - tw.Width / 2 - 5, yTick - tw.Height / 2 - 1),
                            new Size(tw.Width + 10, tw.Height + 2));
        dc.DrawRectangle(BgBrush, null, twBg);
        dc.DrawText(tw, new Point((tl.X + br.X) / 2 - tw.Width / 2, yTick - tw.Height / 2));

        // left: height
        double xTick = tl.X - 26;
        dc.DrawLine(pen, new Point(xTick, tl.Y), new Point(xTick, br.Y));
        dc.DrawLine(pen, new Point(xTick - 4, tl.Y), new Point(xTick + 4, tl.Y));
        dc.DrawLine(pen, new Point(xTick - 4, br.Y), new Point(xTick + 4, br.Y));
        var th = Text(Dim.Format(Doc.ParentHeight), 13, TextBrush, true);
        dc.PushTransform(new RotateTransform(-90, xTick, (tl.Y + br.Y) / 2));
        var thBg = new Rect(new Point(xTick - th.Width / 2 - 5, (tl.Y + br.Y) / 2 - th.Height / 2 - 1),
                            new Size(th.Width + 10, th.Height + 2));
        dc.DrawRectangle(BgBrush, null, thBg);
        dc.DrawText(th, new Point(xTick - th.Width / 2, (tl.Y + br.Y) / 2 - th.Height / 2));
        dc.Pop();

        var area = Text($"{Doc.ParentName}  ·  {Dim.FormatArea(Doc.ParentWidth * Doc.ParentHeight)}  ·  {Doc.Children.Count} box(es)",
                        12, DimBrush);
        dc.DrawText(area, new Point(tl.X, br.Y + 12));
    }

    private void DrawChild(DrawingContext dc, BoxNode box, bool selected)
    {
        var center = W2S(box.Center);
        double w = box.Width * Scale, h = box.Height * Scale;
        var color = Palette[Math.Abs(box.ColorIndex) % Palette.Length];
        var fill = new SolidColorBrush(Color.FromArgb(selected ? (byte)0x8c : (byte)0x62, color.R, color.G, color.B));
        var stroke = new Pen(selected ? AccentBrush : new SolidColorBrush(color), selected ? 2.5 : 1.6);

        dc.PushTransform(new RotateTransform(box.Rotation, center.X, center.Y));
        var rect = new Rect(center.X - w / 2, center.Y - h / 2, w, h);
        dc.DrawRectangle(fill, stroke, rect);

        if (ShowLabels && w > 46 && h > 26)
        {
            // Keep the text upright even when the box is turned past vertical.
            double a = ((box.Rotation % 360) + 360) % 360;
            bool flip = a > 90 && a < 270;
            if (flip) dc.PushTransform(new RotateTransform(180, center.X, center.Y));

            var name = string.IsNullOrWhiteSpace(box.Name) ? null : Text(box.Name, 12, TextBrush, true);
            var size = Text(box.SizeLabel, 12, TextBrush, name == null);
            var area = h > 58 && w > 96 ? Text(Dim.FormatArea(box.AreaSquareInches), 10.5, DimBrush) : null;

            double total = (name?.Height ?? 0) + size.Height + (area?.Height ?? 0);
            double ty = center.Y - total / 2;
            if (name != null) { dc.DrawText(name, new Point(center.X - name.Width / 2, ty)); ty += name.Height; }
            dc.DrawText(size, new Point(center.X - size.Width / 2, ty)); ty += size.Height;
            if (area != null) dc.DrawText(area, new Point(center.X - area.Width / 2, ty));

            if (flip) dc.Pop();
        }
        dc.Pop();

        if (selected)
        {
            foreach (var c in box.ToObb().Corners())
            {
                var p = W2S(c);
                dc.DrawRectangle(AccentBrush, null, new Rect(p.X - 3.5, p.Y - 3.5, 7, 7));
            }
            if (Math.Abs(box.Rotation) > 0.01)
            {
                var t = Text($"{box.Rotation:0.#}°", 11, AccentBrush, true);
                var b = box.ToObb().Bounds();
                var p = W2S(b.MaxX, b.MinY);
                dc.DrawText(t, new Point(p.X + 6, p.Y - t.Height - 2));
            }
            if (!ShowLabels || w <= 46 || h <= 26)
            {
                var t = Text(box.SizeLabel, 11, TextBrush, true);
                var b = box.ToObb().Bounds();
                var p = W2S(b.MinX, b.MinY);
                var bg = new Rect(p.X, p.Y - t.Height - 4, t.Width + 8, t.Height + 2);
                dc.DrawRectangle(HudBg, null, bg);
                dc.DrawText(t, new Point(p.X + 4, p.Y - t.Height - 3));
            }
        }
    }

    private void DrawGroupOutline(DrawingContext dc)
    {
        var boxes = _sel.Select(id => Doc.FindById(id)).Where(b => b != null).Select(b => b!).ToList();
        if (boxes.Count < 2) return;
        var g = GroupBounds(boxes);
        var r = new Rect(W2S(g.MinX, g.MinY), W2S(g.MaxX, g.MaxY));
        r.Inflate(4, 4);
        dc.DrawRectangle(null, new Pen(AccentBrush, 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) }, r);
        var t = Text($"{boxes.Count} selected", 11, AccentBrush, true);
        dc.DrawText(t, new Point(r.Left, r.Top - t.Height - 2));
    }

    private void DrawNewChildPreview(DrawingContext dc)
    {
        double x1 = Math.Clamp(Math.Min(_startWorld.X, _curWorld.X), 0, Doc.ParentWidth);
        double x2 = Math.Clamp(Math.Max(_startWorld.X, _curWorld.X), 0, Doc.ParentWidth);
        double y1 = Math.Clamp(Math.Min(_startWorld.Y, _curWorld.Y), 0, Doc.ParentHeight);
        double y2 = Math.Clamp(Math.Max(_startWorld.Y, _curWorld.Y), 0, Doc.ParentHeight);
        double w = x2 - x1, h = y2 - y1;
        if (w <= 0 || h <= 0) return;

        var candidate = new Obb(new Vec(x1 + w / 2, y1 + h / 2), w, h, 0);
        bool ok = w >= Dim.MinSizeInches && h >= Dim.MinSizeInches && Doc.IsPlacementValid(-1, candidate);
        var brush = ok ? AccentBrush : BadBrush;

        var r = new Rect(W2S(x1, y1), W2S(x2, y2));
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x30, ((SolidColorBrush)brush).Color.R,
                                                                  ((SolidColorBrush)brush).Color.G,
                                                                  ((SolidColorBrush)brush).Color.B)),
                         new Pen(brush, 2) { DashStyle = DashStyles.Dash }, r);

        var t = Text($"{Dim.Format(w)} × {Dim.Format(h)}   {Dim.FormatArea(w * h)}", 12, TextBrush, true);
        var bg = new Rect(r.Left, r.Top - t.Height - 6, t.Width + 10, t.Height + 3);
        dc.DrawRectangle(HudBg, null, bg);
        dc.DrawText(t, new Point(r.Left + 5, r.Top - t.Height - 5));
    }

    private void DrawRubber(DrawingContext dc)
    {
        var r = new Rect(_startScreen, _curScreen);
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x22, 0x4d, 0xa3, 0xff)),
                         new Pen(AccentBrush, 1) { DashStyle = DashStyles.Dash }, r);
    }

    private void DrawScaleBar(DrawingContext dc)
    {
        // pick a round number of feet that renders 60-160 px wide
        int[] steps = { 1, 2, 5, 10, 20, 50, 100 };
        int feet = steps[0];
        foreach (var s in steps) { feet = s; if (s * 12 * Scale >= 60) break; }
        double px = feet * 12 * Scale;
        double x = 16, y = ActualHeight - 22;
        var pen = new Pen(DimBrush, 1.5);
        dc.DrawLine(pen, new Point(x, y), new Point(x + px, y));
        dc.DrawLine(pen, new Point(x, y - 4), new Point(x, y + 4));
        dc.DrawLine(pen, new Point(x + px, y - 4), new Point(x + px, y + 4));
        var t = Text($"{feet} ft", 11, DimBrush);
        dc.DrawText(t, new Point(x + px / 2 - t.Width / 2, y + 4));
    }

    private void DrawHud(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(_hud)) return;
        var t = Text(_hud, 12.5, TextBrush);
        var bg = new Rect(12, 12, t.Width + 18, t.Height + 10);
        dc.DrawRectangle(HudBg, new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0xff, 0xff, 0xff)), 1), bg);
        dc.DrawText(t, new Point(21, 17));
    }

    public string CursorReadout =>
        Doc.HasParent ? $"{Dim.Format(_curWorld.X)}, {Dim.Format(_curWorld.Y)}   ·   1\" = {Scale:0.###} px"
                      : "no parent yet";

    public void SetHud(string text) { _hud = text; InvalidateVisual(); }
}
