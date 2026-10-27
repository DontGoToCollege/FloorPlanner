using System.Text.Json;
using System.Text.Json.Serialization;

namespace FloorPlanner;

/// <summary>
/// A child box. All values are real-world inches in the parent's coordinate space,
/// where (0,0) is the parent's top-left corner and Y grows downward.
/// </summary>
internal sealed class BoxNode
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public double CenterX { get; set; }
    public double CenterY { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    /// <summary>Degrees, clockwise on screen.</summary>
    public double Rotation { get; set; }
    public int ColorIndex { get; set; }

    [JsonIgnore] public double AngleRad => Rotation * Math.PI / 180.0;
    [JsonIgnore] public Vec Center => new(CenterX, CenterY);
    [JsonIgnore] public double AreaSquareInches => Width * Height;

    public Obb ToObb() => new(Center, Width, Height, AngleRad);

    public BoxNode Clone() => new()
    {
        Id = Id, Name = Name, CenterX = CenterX, CenterY = CenterY,
        Width = Width, Height = Height, Rotation = Rotation, ColorIndex = ColorIndex
    };

    public void CopyGeometryFrom(BoxNode other)
    {
        CenterX = other.CenterX; CenterY = other.CenterY;
        Width = other.Width; Height = other.Height; Rotation = other.Rotation;
    }

    public string SizeLabel => $"{Dim.FormatShort(Width)} × {Dim.FormatShort(Height)}";
}

/// <summary>The plan: one parent box (the outer shell) plus its children.</summary>
internal sealed class PlanDocument
{
    public bool HasParent { get; set; }
    /// <summary>Parent interior width in inches (X extent).</summary>
    public double ParentWidth { get; set; }
    /// <summary>Parent interior height/length in inches (Y extent).</summary>
    public double ParentHeight { get; set; }
    public string ParentName { get; set; } = "Floor";
    public List<BoxNode> Children { get; set; } = new();
    public int NextId { get; set; } = 1;

    [JsonIgnore] public Aabb ParentBounds => new(0, 0, ParentWidth, ParentHeight);

    public BoxNode? FindById(int id) => Children.FirstOrDefault(c => c.Id == id);

    public PlanDocument Clone() => new()
    {
        HasParent = HasParent,
        ParentWidth = ParentWidth,
        ParentHeight = ParentHeight,
        ParentName = ParentName,
        NextId = NextId,
        Children = Children.Select(c => c.Clone()).ToList()
    };

    // ---------------------------------------------------------------- validation

    private const double Tol = 0.002;

    /// <summary>Is every corner of the box inside the parent shell?</summary>
    public bool IsInsideParent(Obb box)
    {
        foreach (var c in box.Corners())
        {
            if (c.X < -Tol || c.Y < -Tol || c.X > ParentWidth + Tol || c.Y > ParentHeight + Tol)
                return false;
        }
        return true;
    }

    /// <summary>Would this box (identified by id, so it can ignore itself) be legal?</summary>
    public bool IsPlacementValid(int id, Obb candidate)
    {
        if (candidate.Width < Dim.MinSizeInches - Tol || candidate.Height < Dim.MinSizeInches - Tol) return false;
        if (!IsInsideParent(candidate)) return false;
        foreach (var other in Children)
        {
            if (other.Id == id) continue;
            if (Obb.Overlaps(candidate, other.ToObb())) return false;
        }
        return true;
    }

    /// <summary>
    /// Validate a whole proposed arrangement (used for multi-select moves/resizes):
    /// every proposed box must sit inside the parent and not penetrate any other box,
    /// proposed or untouched.
    /// </summary>
    public bool IsArrangementValid(IReadOnlyDictionary<int, BoxNode> proposed)
    {
        // Build the effective set of boxes.
        var effective = new List<(int Id, Obb Box)>(Children.Count);
        foreach (var child in Children)
        {
            var node = proposed.TryGetValue(child.Id, out var p) ? p : child;
            if (node.Width < Dim.MinSizeInches - Tol || node.Height < Dim.MinSizeInches - Tol) return false;
            var obb = node.ToObb();
            if (proposed.ContainsKey(child.Id) && !IsInsideParent(obb)) return false;
            effective.Add((child.Id, obb));
        }

        for (int i = 0; i < effective.Count; i++)
        {
            for (int j = i + 1; j < effective.Count; j++)
            {
                // Only pairs where at least one side moved can newly conflict.
                if (!proposed.ContainsKey(effective[i].Id) && !proposed.ContainsKey(effective[j].Id)) continue;
                if (Obb.Overlaps(effective[i].Box, effective[j].Box)) return false;
            }
        }
        return true;
    }

    /// <summary>Topmost box containing the point (last drawn wins).</summary>
    public BoxNode? HitTest(Vec worldPoint)
    {
        for (int i = Children.Count - 1; i >= 0; i--)
        {
            if (Children[i].ToObb().Contains(worldPoint)) return Children[i];
        }
        return null;
    }

    // ---------------------------------------------------------------- persistence

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);

    public static PlanDocument? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<PlanDocument>(json); }
        catch { return null; }
    }
}
