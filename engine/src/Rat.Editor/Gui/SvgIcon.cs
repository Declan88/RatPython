using System.Globalization;
using System.Numerics;
using ImGuiNET;

namespace Rat.Editor.Gui;

/// <summary>
/// Line icons written like SVG on a 24-unit square (the design mockup's icons, as they are): each part is a path
/// ("M3 7h18v12H3z", with lines, curves and arcs, absolute or relative), a circle ("O cx cy r") or a rounded box
/// ("R x y w h r"), parts separated by '|'. A part starting "~a,b " is dashed (a on, b off). Parsed once into
/// polylines and drawn as strokes.
/// </summary>
public static class SvgIcon
{
    sealed record Stroke(Vector2[] Points, bool Closed, float DashOn, float DashOff);

    static readonly Dictionary<string, Stroke[]> Cache = new();

    /// <summary>Draws <paramref name="spec"/> in a <paramref name="size"/>-pixel square at <paramref name="p"/>.</summary>
    public static void Draw(ImDrawListPtr dl, string spec, Vector2 p, float size, uint col, float width = 1.6f)
    {
        if (!Cache.TryGetValue(spec, out var strokes)) Cache[spec] = strokes = Parse(spec);
        float k = size / 24f;
        float t = MathF.Max(1.1f, width * k);
        var buffer = new List<Vector2>();
        foreach (var s in strokes)
        {
            buffer.Clear();
            foreach (var q in s.Points) buffer.Add(p + q * k);
            if (s.DashOn > 0) Dashed(dl, buffer, s.Closed, s.DashOn * k, s.DashOff * k, col, t);
            else
            {
                var pts = buffer.ToArray();
                dl.AddPolyline(ref pts[0], pts.Length, col, s.Closed ? ImDrawFlags.Closed : ImDrawFlags.None, t);
                // Round the open ends a little (SVG's round caps).
                if (!s.Closed && pts.Length >= 2 && t > 1.6f)
                {
                    dl.AddCircleFilled(pts[0], t * 0.5f, col, 8);
                    dl.AddCircleFilled(pts[^1], t * 0.5f, col, 8);
                }
            }
        }
    }

    static void Dashed(ImDrawListPtr dl, List<Vector2> pts, bool closed, float on, float off, uint col, float t)
    {
        int n = closed ? pts.Count : pts.Count - 1;
        float phase = 0;   // distance into the current on+off period
        for (int i = 0; i < n; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % pts.Count];
            float length = Vector2.Distance(a, b);
            float at = 0;
            while (at < length)
            {
                bool drawing = phase < on;
                float left = drawing ? on - phase : on + off - phase;
                float step = MathF.Min(left, length - at);
                if (drawing) dl.AddLine(Vector2.Lerp(a, b, at / length), Vector2.Lerp(a, b, (at + step) / length), col, t);
                at += step;
                phase += step;
                if (phase >= on + off - 1e-4f) phase = 0;
            }
        }
    }

    /// <summary>The polylines a spec makes, in its 24-unit square (for checks).</summary>
    public static IReadOnlyList<Vector2[]> Polylines(string spec) => Parse(spec).Select(s => s.Points).ToList();

    // ---------------------------------------------------------------- parsing

    static Stroke[] Parse(string spec)
    {
        var result = new List<Stroke>();
        foreach (var raw in spec.Split('|'))
        {
            string part = raw.Trim();
            float on = 0, off = 0;
            if (part.StartsWith('~'))
            {
                int space = part.IndexOf(' ');
                var dash = part[1..space].Split(',');
                on = Num(dash[0]);
                off = Num(dash[1]);
                part = part[(space + 1)..].Trim();
            }
            if (part.Length == 0) continue;
            switch (part[0])
            {
                case 'O':
                {
                    var n = Numbers(part[1..]);
                    result.Add(new Stroke(Ellipse(new Vector2(n[0], n[1]), n[2], 0, MathF.Tau, 20), true, on, off));
                    break;
                }
                case 'R':
                {
                    var n = Numbers(part[1..]);
                    result.Add(new Stroke(RoundBox(n[0], n[1], n[2], n[3], n.Count > 4 ? n[4] : 0), true, on, off));
                    break;
                }
                default:
                    foreach (var (points, closed) in Path(part))
                        if (points.Count >= 2) result.Add(new Stroke(points.ToArray(), closed, on, off));
                    break;
            }
        }
        return result.ToArray();
    }

    static float Num(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    static List<float> Numbers(string s)
    {
        var list = new List<float>();
        int i = 0;
        while (TryNumber(s, ref i, out float v)) list.Add(v);
        return list;
    }

    /// <summary>Reads the next number (SVG style: "-" or a second "." starts a new one), skipping commas and spaces.</summary>
    static bool TryNumber(string s, ref int i, out float value)
    {
        value = 0;
        while (i < s.Length && (s[i] == ' ' || s[i] == ',')) i++;
        if (i >= s.Length || !(char.IsDigit(s[i]) || s[i] is '-' or '+' or '.')) return false;
        int start = i;
        if (s[i] is '-' or '+') i++;
        bool dot = false;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsDigit(c)) i++;
            else if (c == '.' && !dot) { dot = true; i++; }
            else if (c is 'e' or 'E' && i + 1 < s.Length && (char.IsDigit(s[i + 1]) || s[i + 1] == '-')) i += 2;
            else break;
        }
        value = Num(s[start..i]);
        return true;
    }

    static IEnumerable<(List<Vector2>, bool)> Path(string d)
    {
        var points = new List<Vector2>();
        var cur = Vector2.Zero;
        var start = Vector2.Zero;
        var lastControl = Vector2.Zero;
        char lastCommand = ' ';
        char command = ' ';
        int i = 0;
        var done = new List<(List<Vector2>, bool)>();
        void Finish(bool closed)
        {
            if (points.Count >= 2) done.Add((points, closed));
            points = new List<Vector2>();
        }
        while (i < d.Length)
        {
            while (i < d.Length && (d[i] == ' ' || d[i] == ',')) i++;
            if (i >= d.Length) break;
            if (char.IsLetter(d[i]) && d[i] is not ('e' or 'E')) command = d[i++];
            bool rel = char.IsLower(command);
            var origin = rel ? cur : Vector2.Zero;
            float N()
            {
                if (!TryNumber(d, ref i, out float v)) throw new FormatException($"icon path: a number expected at {i} in \"{d}\"");
                return v;
            }
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    Finish(false);
                    cur = origin + new Vector2(N(), N());
                    start = cur;
                    points.Add(cur);
                    command = rel ? 'l' : 'L';   // more pairs after a move are lines
                    break;
                case 'L':
                    cur = origin + new Vector2(N(), N());
                    points.Add(cur);
                    break;
                case 'H':
                    cur = new Vector2((rel ? cur.X : 0) + N(), cur.Y);
                    points.Add(cur);
                    break;
                case 'V':
                    cur = new Vector2(cur.X, (rel ? cur.Y : 0) + N());
                    points.Add(cur);
                    break;
                case 'Z':
                    cur = start;
                    Finish(true);
                    points.Add(cur);
                    break;
                case 'C':
                {
                    var c1 = origin + new Vector2(N(), N());
                    var c2 = origin + new Vector2(N(), N());
                    var e = origin + new Vector2(N(), N());
                    Cubic(points, cur, c1, c2, e);
                    (cur, lastControl) = (e, c2);
                    break;
                }
                case 'S':
                {
                    var c1 = char.ToUpperInvariant(lastCommand) is 'C' or 'S' ? cur * 2 - lastControl : cur;
                    var c2 = origin + new Vector2(N(), N());
                    var e = origin + new Vector2(N(), N());
                    Cubic(points, cur, c1, c2, e);
                    (cur, lastControl) = (e, c2);
                    break;
                }
                case 'Q':
                {
                    var c = origin + new Vector2(N(), N());
                    var e = origin + new Vector2(N(), N());
                    Cubic(points, cur, cur + (c - cur) * (2f / 3f), e + (c - e) * (2f / 3f), e);
                    (cur, lastControl) = (e, c);
                    break;
                }
                case 'A':
                {
                    float rx = N(), ry = N(), rot = N();
                    bool large = N() != 0, sweep = N() != 0;
                    var e = origin + new Vector2(N(), N());
                    Arc(points, cur, e, rx, ry, rot, large, sweep);
                    cur = e;
                    break;
                }
                default:
                    throw new FormatException($"icon path: unknown command '{command}' in \"{d}\"");
            }
            lastCommand = command;
        }
        Finish(false);
        return done;
    }

    static void Cubic(List<Vector2> pts, Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        const int n = 10;
        for (int k = 1; k <= n; k++)
        {
            float t = k / (float)n, u = 1 - t;
            pts.Add(u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d);
        }
    }

    /// <summary>An SVG elliptical arc from its end points (the spec's centre conversion).</summary>
    static void Arc(List<Vector2> pts, Vector2 p0, Vector2 p1, float rx, float ry, float rotDeg, bool large, bool sweep)
    {
        if (rx < 1e-4f || ry < 1e-4f || Vector2.Distance(p0, p1) < 1e-5f)
        {
            pts.Add(p1);
            return;
        }
        float phi = rotDeg * MathF.PI / 180f, cos = MathF.Cos(phi), sin = MathF.Sin(phi);
        var h = (p0 - p1) * 0.5f;
        var q = new Vector2(cos * h.X + sin * h.Y, -sin * h.X + cos * h.Y);
        float lambda = q.X * q.X / (rx * rx) + q.Y * q.Y / (ry * ry);
        if (lambda > 1)
        {
            rx *= MathF.Sqrt(lambda);
            ry *= MathF.Sqrt(lambda);
        }
        float num = rx * rx * ry * ry - rx * rx * q.Y * q.Y - ry * ry * q.X * q.X;
        float den = rx * rx * q.Y * q.Y + ry * ry * q.X * q.X;
        float coef = MathF.Sqrt(MathF.Max(0, num / den)) * (large == sweep ? -1 : 1);
        var cq = new Vector2(coef * rx * q.Y / ry, -coef * ry * q.X / rx);
        var centre = new Vector2(cos * cq.X - sin * cq.Y, sin * cq.X + cos * cq.Y) + (p0 + p1) * 0.5f;
        float Angle(Vector2 v) => MathF.Atan2(v.Y, v.X);
        float a0 = Angle(new Vector2((q.X - cq.X) / rx, (q.Y - cq.Y) / ry));
        float a1 = Angle(new Vector2((-q.X - cq.X) / rx, (-q.Y - cq.Y) / ry));
        float delta = a1 - a0;
        if (sweep && delta < 0) delta += MathF.Tau;
        if (!sweep && delta > 0) delta -= MathF.Tau;
        int n = Math.Max(4, (int)(MathF.Abs(delta) / (MathF.PI / 12)));
        for (int k = 1; k <= n; k++)
        {
            float a = a0 + delta * k / n;
            var e = new Vector2(rx * MathF.Cos(a), ry * MathF.Sin(a));
            pts.Add(centre + new Vector2(cos * e.X - sin * e.Y, sin * e.X + cos * e.Y));
        }
    }

    static Vector2[] Ellipse(Vector2 c, float r, float from, float to, int n)
    {
        var pts = new Vector2[n];
        for (int k = 0; k < n; k++)
        {
            float a = from + (to - from) * k / n;
            pts[k] = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
        }
        return pts;
    }

    static Vector2[] RoundBox(float x, float y, float w, float h, float r)
    {
        if (r <= 0.01f) return [new(x, y), new(x + w, y), new(x + w, y + h), new(x, y + h)];
        var pts = new List<Vector2>();
        void Corner(float cx, float cy, float a0)
        {
            for (int k = 0; k <= 4; k++)
            {
                float a = a0 + MathF.PI * 0.5f * k / 4;
                pts.Add(new Vector2(cx + MathF.Cos(a) * r, cy + MathF.Sin(a) * r));
            }
        }
        Corner(x + w - r, y + r, -MathF.PI * 0.5f);
        Corner(x + w - r, y + h - r, 0);
        Corner(x + r, y + h - r, MathF.PI * 0.5f);
        Corner(x + r, y + r, MathF.PI);
        return pts.ToArray();
    }
}
