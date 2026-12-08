// WPF names win over the WinForms/System.Drawing ones this project also imports.
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using FontFamily = System.Windows.Media.FontFamily;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static AppMover.Branding.Animator;

namespace AppMover.Branding;

// ============================================================================================
// App Mover: amber→orange squircle, an app tile hopping along an arc into a dashed target slot.
// ============================================================================================
public sealed class AppMoverLogo : BrandLogo
{
    public override string Name => "App Mover";
    public override string Subtitle => "MOVE INSTALLED APPS BETWEEN DRIVES";
    public override string Tagline => "Free up space without reinstalling.";
    public override Color A => C(0xFFF59E0B);
    public override Color B => C(0xFFC2410C);

    static readonly Rect Src = new(36, 116, 78, 78), Dst = new(142, 116, 78, 78);
    static readonly Point P0 = new(75, 100), Pc = new(128, 30), P1 = new(178, 96);
    Brush Mini => Grad(0xFFF59E0B, 0xFFC2410C);
    static Brush White => Solid(0xF5FFFFFF);

    static Geometry Arc => F(new PathGeometry([new PathFigure(P0, [new QuadraticBezierSegment(Pc, P1, true)], false)]));
    static Geometry Head
    {
        get
        {
            var d = P1 - Pc; d.Normalize();
            var n = new Vector(-d.Y, d.X);
            var tip = P1 + d * 16;
            return Poly(tip, P1 + n * 15 - d * 4, P1 - n * 15 - d * 4);
        }
    }
    static Geometry Tile(Rect r) => RR(r.X, r.Y, r.Width, r.Height, 18);
    static IEnumerable<Geometry> MiniGrid(Rect r)
    {
        double s = 20, gap = 8, ox = r.X + (r.Width - 2 * s - gap) / 2, oy = r.Y + (r.Height - 2 * s - gap) / 2;
        for (int i = 0; i < 4; i++) yield return RR(ox + i % 2 * (s + gap), oy + i / 2 * (s + gap), s, s, 5);
    }
    static Pen Dashed => P(White, 6, PenLineCap.Round, new DashStyle([1.6, 2.0], 0));

    protected override void DrawGlyph(DrawingGroup g, bool detailed)
    {
        if (!detailed)
        {
            Fill(g, White, RR(28, 108, 92, 92, 20));
            Fill(g, Brushes.Transparent, RR(140, 112, 84, 84, 18), P(White, 12));
            Fill(g, Brushes.Transparent, Arc, P(White, 16));
            return;
        }
        Fill(g, White, Tile(Src));
        foreach (var m in MiniGrid(Src)) Fill(g, Mini, m);
        Fill(g, Brushes.Transparent, Tile(Dst), Dashed);
        Fill(g, Brushes.Transparent, Arc, P(White, 10));
        Fill(g, White, Head, P(White, 4));
    }

    public override void BuildGlyph(Canvas c, Animator a)
    {
        var slot = Shape(c, Tile(Dst), null, White, 6, null, 0);
        slot.StrokeDashArray = new DoubleCollection([1.6, 2.0]);
        a.Add(slot, "Opacity", 0, 1, 0.45, 0.3);
        var flash = Shape(c, Tile(Dst), Solid(0x66FFFFFF), null, 0, null, 0);

        var src = Layer(c, new ScaleTransform(0, 0, Src.X + Src.Width / 2, Src.Y + Src.Height / 2));
        Shape(src, Tile(Src), White);
        foreach (var m in MiniGrid(Src)) Shape(src, m, Mini);
        a.Add(src, "RenderTransform.ScaleX", 0, 1, 0.30, 0.45, Back(0.8));
        a.Add(src, "RenderTransform.ScaleY", 0, 1, 0.30, 0.45, Back(0.8));

        // the arc draws itself, then the arrowhead snaps on
        var arc = Shape(c, Arc, null, White, 10);
        double len = 150 / 10.0;
        arc.StrokeDashArray = new DoubleCollection([len, len]);
        arc.StrokeDashOffset = len;
        a.Add(arc, "StrokeDashOffset", len, 0, 0.60, 0.4, InOut);
        var head = Shape(c, Head, White, White, 4, new ScaleTransform(0, 0, P1.X, P1.Y));
        a.Add(head, "RenderTransform.ScaleX", 0, 1, 0.95, 0.3, Back(1.2));
        a.Add(head, "RenderTransform.ScaleY", 0, 1, 0.95, 0.3, Back(1.2));

        // a ghost copy of the app hops along the arc into the slot
        var ghost = Layer(c, new TranslateTransform(0, 0), 0);
        Shape(ghost, Tile(Src), Solid(0xCCFFFFFF));
        foreach (var m in MiniGrid(Src)) Shape(ghost, m, Mini);
        a.Add(ghost, "Opacity", 0, 1, 1.00, 0.08);
        a.Add(ghost, "RenderTransform.X", 0, Dst.X - Src.X, 1.00, 0.5, InOut);
        a.Add(ghost, "RenderTransform.Y", 0, -64, 1.00, 0.25, Out);
        a.Add(ghost, "RenderTransform.Y", -64, 0, 1.25, 0.25, In);
        a.Add(flash, "Opacity", 0, 1, 1.48, 0.06);
        a.Add(ghost, "Opacity", null, 0, 1.50, 0.3);
        a.Add(flash, "Opacity", null, 0, 1.55, 0.4);
    }
}
