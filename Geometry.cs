using System.Globalization;
using System.Text;

namespace FloorPlanner;

/// <summary>Simple 2D vector in world units (inches).</summary>
internal readonly struct Vec
{
    public readonly double X;
    public readonly double Y;

    public Vec(double x, double y) { X = x; Y = y; }

    public static Vec operator +(Vec a, Vec b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec operator *(Vec a, double s) => new(a.X * s, a.Y * s);
    public static Vec operator -(Vec a) => new(-a.X, -a.Y);

    public double Dot(Vec o) => X * o.X + Y * o.Y;
    public double Length => Math.Sqrt(X * X + Y * Y);

    /// <summary>Rotate counter-clockwise in math terms; on a y-down screen this reads as clockwise.</summary>
    public Vec Rotate(double radians)
    {
        double c = Math.Cos(radians), s = Math.Sin(radians);
        return new Vec(X * c - Y * s, X * s + Y * c);
    }

    public override string ToString() => $"({X:0.##}, {Y:0.##})";
}

/// <summary>Axis aligned bounding box in world units.</summary>
internal readonly struct Aabb
{
    public readonly double MinX, MinY, MaxX, MaxY;

    public Aabb(double minX, double minY, double maxX, double maxY)
    {
        MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY;
    }

    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
    public Vec Center => new((MinX + MaxX) / 2, (MinY + MaxY) / 2);

    public static Aabb FromPoints(IEnumerable<Vec> pts)
    {
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in pts)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        return new Aabb(minX, minY, maxX, maxY);
    }

    public static Aabb Union(Aabb a, Aabb b) => new(
        Math.Min(a.MinX, b.MinX), Math.Min(a.MinY, b.MinY),
        Math.Max(a.MaxX, b.MaxX), Math.Max(a.MaxY, b.MaxY));
}

/// <summary>Oriented bounding box: the real shape of a (possibly rotated) box.</summary>
internal readonly struct Obb
{
    public readonly Vec Center;
    public readonly double Width;   // along local X
    public readonly double Height;  // along local Y
    public readonly double AngleRad;

    public Obb(Vec center, double width, double height, double angleRad)
    {
        Center = center; Width = width; Height = height; AngleRad = angleRad;
    }

    public Vec AxisX => new Vec(1, 0).Rotate(AngleRad);
    public Vec AxisY => new Vec(0, 1).Rotate(AngleRad);

    public Vec[] Corners()
    {
        double hw = Width / 2, hh = Height / 2;
        var ax = AxisX; var ay = AxisY;
        return new[]
        {
            Center + ax * -hw + ay * -hh,
            Center + ax *  hw + ay * -hh,
            Center + ax *  hw + ay *  hh,
            Center + ax * -hw + ay *  hh,
        };
    }

    public Aabb Bounds() => Aabb.FromPoints(Corners());

    /// <summary>Is a world point inside this box?</summary>
    public bool Contains(Vec p)
    {
        var d = p - Center;
        var local = d.Rotate(-AngleRad);
        return Math.Abs(local.X) <= Width / 2 && Math.Abs(local.Y) <= Height / 2;
    }

    /// <summary>Point in the box's own frame, relative to its center.</summary>
    public Vec ToLocal(Vec worldPoint) => (worldPoint - Center).Rotate(-AngleRad);

    public Vec ToWorld(Vec localPoint) => Center + localPoint.Rotate(AngleRad);

    /// <summary>
    /// Separating axis test. Boxes that merely touch (shared wall) are NOT considered
    /// overlapping - only real penetration deeper than <paramref name="tolerance"/> counts.
    /// </summary>
    public static bool Overlaps(Obb a, Obb b, double tolerance = 0.002)
    {
        Span<Vec> axes = stackalloc Vec[4];
        axes[0] = a.AxisX; axes[1] = a.AxisY;
        axes[2] = b.AxisX; axes[3] = b.AxisY;

        var ca = a.Corners();
        var cb = b.Corners();

        for (int i = 0; i < 4; i++)
        {
            var ax = axes[i];
            Project(ca, ax, out double aMin, out double aMax);
            Project(cb, ax, out double bMin, out double bMax);
            // A gap (or a contact within tolerance) on any axis means no overlap.
            if (aMax - bMin <= tolerance || bMax - aMin <= tolerance) return false;
        }
        return true;
    }

    private static void Project(Vec[] corners, Vec axis, out double min, out double max)
    {
        min = double.MaxValue; max = double.MinValue;
        foreach (var c in corners)
        {
            double d = c.Dot(axis);
            if (d < min) min = d;
            if (d > max) max = d;
        }
    }
}

/// <summary>Architectural feet/inches parsing and formatting.</summary>
internal static class Dim
{
    public const double MinSizeInches = 3.0;

    /// <summary>Format inches as 12'-6 1/2" (nearest 1/16").</summary>
    public static string Format(double inches)
    {
        bool neg = inches < 0;
        inches = Math.Abs(inches);

        long sixteenths = (long)Math.Round(inches * 16.0, MidpointRounding.AwayFromZero);
        long feet = sixteenths / (12 * 16);
        long rem = sixteenths % (12 * 16);
        long wholeInches = rem / 16;
        long frac = rem % 16;

        var sb = new StringBuilder();
        if (neg) sb.Append('-');
        sb.Append(feet).Append('\'').Append('-').Append(wholeInches);
        if (frac != 0)
        {
            long den = 16;
            while (frac % 2 == 0) { frac /= 2; den /= 2; }
            sb.Append(' ').Append(frac).Append('/').Append(den);
        }
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>Compact form used for on-canvas labels, e.g. 12'-6".</summary>
    public static string FormatShort(double inches) => Format(inches);

    public static string FormatArea(double squareInches)
    {
        double sqft = squareInches / 144.0;
        return sqft >= 100 ? $"{sqft:0} sq ft" : $"{sqft:0.0} sq ft";
    }

    /// <summary>
    /// Parse things like: 12'-6 1/2"   12' 6"   12'   6"   12   12.5'   150in   6 1/2"
    /// A bare number with no unit marks is read as feet.
    /// </summary>
    public static bool TryParse(string? text, out double inches)
    {
        inches = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string s = text.Trim().ToLowerInvariant()
            .Replace("feet", "'").Replace("foot", "'").Replace("ft", "'")
            .Replace("inches", "\"").Replace("inch", "\"").Replace("in", "\"")
            .Replace('’', '\'').Replace('”', '"').Replace("''", "\"");

        int tick = s.IndexOf('\'');
        double total = 0;
        bool any = false;

        if (tick >= 0)
        {
            string feetPart = s.Substring(0, tick).Trim();
            if (feetPart.Length > 0)
            {
                if (!TryNumber(feetPart, out double ft)) return false;
                total += ft * 12.0;
                any = true;
            }
            string inchPart = s.Substring(tick + 1).Trim().TrimStart('-', ' ');
            inchPart = inchPart.Replace("\"", "").Trim();
            if (inchPart.Length > 0)
            {
                if (!TryNumber(inchPart, out double inPart)) return false;
                total += inPart;
            }
            any = true;
        }
        else
        {
            bool inchMark = s.Contains('"');
            string body = s.Replace("\"", "").Trim();
            if (body.Length == 0) return false;
            if (!TryNumber(body, out double v)) return false;
            total = inchMark ? v : v * 12.0;   // bare number == feet
            any = true;
        }

        if (!any) return false;
        inches = total;
        return true;
    }

    /// <summary>Number possibly with an architectural fraction: "6 1/2" or "1/2" or "6.5".</summary>
    private static bool TryNumber(string s, out double value)
    {
        value = 0;
        s = s.Trim();
        if (s.Length == 0) return false;

        var parts = s.Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries);
        double total = 0;
        foreach (var p in parts)
        {
            if (p.Contains('/'))
            {
                var fp = p.Split('/');
                if (fp.Length != 2) return false;
                if (!double.TryParse(fp[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double n)) return false;
                if (!double.TryParse(fp[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || d == 0) return false;
                total += n / d;
            }
            else
            {
                if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)) return false;
                total += n;
            }
        }
        value = total;
        return true;
    }

    /// <summary>Round to the nearest 1/16" so stored geometry stays on clean architectural values.</summary>
    public static double Snap16(double inches) => Math.Round(inches * 16.0, MidpointRounding.AwayFromZero) / 16.0;
}
