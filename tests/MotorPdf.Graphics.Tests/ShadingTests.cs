using System.Text;
using MotorPdf.Graphics.Color;
using static MotorPdf.Graphics.Tests.Pdf;
using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

public class ShadingTests
{
    private static readonly PdfBoolean T = PdfBoolean.True, F = PdfBoolean.False;

    private static PdfArray Nums(params double[] v) => A([.. v.Select(x => (PdfObject)R(x))]);

    /// <summary>Gray from 0 to 1 as t goes from 0 to 1.</summary>
    private static PdfDictionary Ramp => D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(0)), ("C1", Nums(1)), ("N", I(1)));

    private static IShading Make(PdfObject obj) => new GraphicsFactory().CreateShading(obj, new FakeResolver());

    private static PdfDictionary Axial(double x0, double y0, double x1, double y1, bool e0 = false, bool e1 = false,
        params (string, PdfObject)[] extra) =>
        D([("ShadingType", I(2)), ("ColorSpace", N("DeviceGray")), ("Coords", Nums(x0, y0, x1, y1)), ("Function", Ramp),
            ("Extend", A(e0 ? T : F, e1 ? T : F)), .. extra]);

    private static PageDevice Sh(int w, int h, IShading s, Matrix? ctm = null)
    {
        var d = Page(w, h);
        d.FillShading(s, ctm ?? Matrix.Identity, Compositing.Normal, null);
        return d;
    }

    private static byte[] Px(PageDevice d, int x, int y)
    {
        var rgba = d.GetRgba();
        int o = (y * d.Width + x) * 4;
        return rgba[o..(o + 4)];
    }

    private static void Gray(int expected, byte[] px, int tolerance = 2)
    {
        Assert.Equal(255, px[3]);
        Assert.InRange(px[0], expected - tolerance, expected + tolerance);
    }

    // ---- Axial ----

    [Fact]
    public void Axial_goes_from_one_end_to_the_other()
    {
        var d = Sh(10, 1, Make(Axial(0, 0, 10, 0)));
        for (int x = 0; x < 10; x++) Gray((int)Math.Round((x + 0.5) / 10 * 255), Px(d, x, 0));
    }

    [Fact]
    public void Axial_paints_past_its_ends_only_when_extended()
    {
        var plain = Sh(10, 1, Make(Axial(2, 0, 8, 0)));
        Assert.Equal(0, Px(plain, 1, 0)[3]);
        Assert.Equal(0, Px(plain, 8, 0)[3]);
        Assert.Equal(255, Px(plain, 2, 0)[3]);

        var extended = Sh(10, 1, Make(Axial(2, 0, 8, 0, true, true)));
        Gray(0, Px(extended, 0, 0));
        Gray(255, Px(extended, 9, 0));
    }

    [Fact]
    public void Axial_follows_the_ctm_and_the_domain()
    {
        // Shading space is scaled by 2: the axis 0..5 covers 10 pixels. Domain [1 0] runs the function backwards.
        var s = Make(Axial(0, 0, 5, 0, extra: ("Domain", Nums(1, 0))));
        var d = Sh(10, 1, s, new Matrix(2, 0, 0, 1, 0, 0));
        Gray(242, Px(d, 0, 0), 3);
        Gray(13, Px(d, 9, 0), 3);
    }

    [Fact]
    public void An_axis_of_zero_length_paints_nothing()
    {
        Assert.Equal(0, Area(Sh(4, 4, Make(Axial(1, 1, 1, 1, true, true)))));
    }

    // ---- Radial ----

    private static PdfDictionary Radial(double x0, double y0, double r0, double x1, double y1, double r1, bool e0 = false, bool e1 = false) =>
        D(("ShadingType", I(3)), ("ColorSpace", N("DeviceGray")), ("Coords", Nums(x0, y0, r0, x1, y1, r1)), ("Function", Ramp),
            ("Extend", A(e0 ? T : F, e1 ? T : F)));

    [Fact]
    public void Radial_grows_from_the_centre()
    {
        var d = Sh(20, 20, Make(Radial(10, 10, 0, 10, 10, 10)));
        Gray(18, Px(d, 10, 10), 3); // centre pixel: distance 0.7
        Gray(242, Px(d, 19, 10), 4); // near the rim
        Assert.Equal(0, Px(d, 0, 0)[3]); // corner, outside the last circle
        Assert.Equal(0, Px(Sh(20, 20, Make(Radial(10, 10, 0, 10, 10, 10, e1: false))), 19, 19)[3]);
        Gray(255, Px(Sh(20, 20, Make(Radial(10, 10, 0, 10, 10, 10, e1: true))), 0, 0));
    }

    [Fact]
    public void Radial_between_two_circles_paints_only_the_cone()
    {
        // Two circles of radius 2 side by side: a band from x = 2 to x = 18, 4 pixels high.
        var d = Sh(20, 10, Make(Radial(2, 5, 2, 18, 5, 2)));
        // At (9.5, 5.5) two circles pass through the point, s = 0.35 and s = 0.59: the later one wins.
        Gray(150, Px(d, 9, 5), 2);
        Assert.Equal(0, Px(d, 9, 0)[3]);
        Assert.Equal(0, Px(d, 9, 9)[3]);
        Assert.Equal(255, Px(d, 9, 4)[3]);
    }

    [Fact]
    public void Radial_picks_the_later_circle_where_they_overlap()
    {
        // A small circle inside a big one, centres apart: inside the small one the colour comes from larger s.
        var d = Sh(20, 20, Make(Radial(8, 10, 1, 10, 10, 9, true, true)));
        Gray(255, Px(d, 0, 0));
        Assert.True(Px(d, 8, 10)[0] < 60);
    }

    [Fact]
    public void A_negative_radius_is_refused()
    {
        Assert.Throws<PdfFormatException>(() => Make(Radial(0, 0, -1, 1, 1, 1)));
    }

    // ---- Function-based ----

    [Fact]
    public void Function_shading_maps_its_domain_through_the_matrix()
    {
        var f = Stream(D(("FunctionType", I(4)), ("Domain", Nums(0, 1, 0, 1)), ("Range", Nums(0, 1))), Encoding.ASCII.GetBytes("{ pop }"));
        var s = Make(D(("ShadingType", I(1)), ("ColorSpace", N("DeviceGray")), ("Function", f), ("Matrix", Nums(10, 0, 0, 10, 0, 0))));
        var d = Sh(12, 10, s);
        Gray(13, Px(d, 0, 5));
        Gray(242, Px(d, 9, 0));
        Assert.Equal(0, Px(d, 10, 5)[3]); // outside the domain
    }

    // ---- Area, clip, BBox and Background ----

    [Fact]
    public void Sh_fills_the_clip()
    {
        var d = Page(10, 10);
        d.Clip(Rect(2, 2, 5, 5), FillRule.NonZero);
        d.FillShading(Make(Axial(0, 0, 10, 0, true, true)), Matrix.Identity, Compositing.Normal, null);
        Assert.Equal(9, Area(d), 3);
    }

    [Fact]
    public void BBox_limits_the_shading()
    {
        var s = Make(Axial(0, 0, 10, 0, true, true, ("BBox", Nums(0, 0, 4, 10))));
        Assert.Equal(40, Area(Sh(10, 10, s)), 3);
    }

    [Fact]
    public void Sh_ignores_the_background_but_a_pattern_fill_uses_it()
    {
        var s = Make(Axial(4, 0, 6, 0, extra: ("Background", Nums(0.5))));
        Assert.Equal(2 * 10, Area(Sh(10, 10, s)), 3);

        var d = Page(10, 10);
        d.FillPath(Rect(0, 0, 10, 10), FillRule.NonZero, new ShadingPaint(s, Matrix.Identity), Compositing.Normal, null);
        Assert.Equal(100, Area(d), 3);
        Gray(128, Px(d, 0, 0), 1);
    }

    [Fact]
    public void A_pattern_fill_paints_the_background_only_inside_the_bbox()
    {
        // 8.7.4.5.1: outside the /BBox nothing is painted, not even the /Background. The pattern matrix doubles the
        // shading, so the box (0, 0)-(3.5, 5) covers device pixels 0 to 7 across and the ramp runs from 4 to 6.
        var s = Make(Axial(2, 0, 3, 0, extra: [("BBox", Nums(0, 0, 3.5, 5)), ("Background", Nums(0.5))]));
        var d = Page(10, 10);
        d.FillPath(Rect(0, 0, 10, 10), FillRule.NonZero, new ShadingPaint(s, new Matrix(2, 0, 0, 2, 0, 0)), Compositing.Normal, null);
        Assert.Equal(70, Area(d), 3);
        Gray(128, Px(d, 1, 5), 1);
        Gray(128, Px(d, 6, 5), 1);
        Gray(64, Px(d, 4, 5));
        Assert.Equal(0, Px(d, 7, 5)[3]);
        Assert.Equal(0, Px(d, 9, 0)[3]);
    }

    [Fact]
    public void Shading_patterns_fill_and_stroke_paths()
    {
        var s = Make(Axial(0, 0, 10, 0, true, true));
        var paint = new ShadingPaint(s, Matrix.Identity);
        var fill = Page(10, 10);
        fill.FillPath(Rect(5, 0, 10, 10), FillRule.NonZero, paint, Compositing.Normal, null);
        Assert.Equal(50, Area(fill), 3);
        Gray(242, Px(fill, 9, 3));

        var stroke = Page(10, 10);
        stroke.StrokePath(Open(0, 5, 10, 5), Matrix.Identity, Style(2), paint, Compositing.Normal, null);
        Assert.Equal(20, Area(stroke), 3);
        Gray(13, Px(stroke, 0, 5));
    }

    [Fact]
    public void Constant_alpha_applies_to_shadings()
    {
        var d = Page(4, 1);
        d.FillShading(Make(Axial(0, 0, 4, 0, true, true)), Matrix.Identity, new Compositing(0.5, BlendMode.Normal), null);
        Assert.InRange(Px(d, 0, 0)[3], 127, 128);
    }

    // ---- Meshes ----

    /// <summary>Mesh stream with 8 bits per flag, coordinate and component, and Decode that keeps the raw values.</summary>
    private static PdfStream Mesh(int type, int comps, byte[] data, params (string, PdfObject)[] extra)
    {
        var decode = new List<double> { 0, 255, 0, 255 };
        for (int i = 0; i < comps; i++) decode.AddRange([0, 1]);
        string space = comps switch { 1 => "DeviceGray", _ => "DeviceRGB" };
        (string, PdfObject)[] basic = [("ShadingType", I(type)), ("ColorSpace", N(space)), ("BitsPerCoordinate", I(8)),
            ("BitsPerComponent", I(8)), ("BitsPerFlag", I(8)), ("Decode", Nums([.. decode]))];
        return Stream(D([.. basic.Where(b => !extra.Any(e => e.Item1 == b.Item1)), .. extra]), data);
    }

    [Fact]
    public void Free_form_triangles_interpolate_their_corners()
    {
        // Red, green and blue corners on the lower-left half of a 10 x 10 square, then a strip triangle closing it.
        byte[] data = [0, 0, 0, 255, 0, 0, 0, 10, 0, 0, 255, 0, 0, 0, 10, 0, 0, 255, 1, 10, 10, 255, 255, 255];
        var d = Sh(10, 10, Make(Mesh(4, 3, data)));
        Assert.Equal(100, Area(d), 3);
        var corner = Px(d, 0, 0);
        Assert.True(corner[0] > 200 && corner[1] < 40 && corner[2] < 40, string.Join(",", corner));
        var far = Px(d, 9, 9);
        Assert.True(far[0] > 200 && far[1] > 200 && far[2] > 200, string.Join(",", far));
    }

    [Fact]
    public void Free_form_fans_keep_the_first_vertex()
    {
        // A fan around (0,0): (0,0) (10,0) (10,10), then flag 2 with (0,10).
        byte[] data = [0, 0, 0, 0, 0, 10, 0, 0, 0, 10, 10, 0, 2, 0, 10, 0];
        Assert.Equal(100, Area(Sh(10, 10, Make(Mesh(4, 1, data)))), 3);
    }

    [Fact]
    public void Truncated_mesh_data_keeps_what_was_read()
    {
        byte[] data = [0, 0, 0, 0, 0, 10, 0, 0, 0, 0, 10, 0, 1, 10];
        // Pixels whose centre lies on the diagonal count as inside: 55 of them.
        Assert.Equal(55, Area(Sh(10, 10, Make(Mesh(4, 1, data)))), 1);
    }

    [Fact]
    public void Lattice_meshes_cut_rows_into_triangles()
    {
        // 2 x 2 vertices: black at the top, white at the bottom (device y grows downwards).
        byte[] data = [0, 0, 0, 10, 0, 0, 0, 10, 255, 10, 10, 255];
        var d = Sh(10, 10, Make(Mesh(5, 1, data, ("VerticesPerRow", I(2)))));
        Assert.Equal(100, Area(d), 3);
        Gray(13, Px(d, 5, 0), 3);
        Gray(242, Px(d, 5, 9), 3);
    }

    [Fact]
    public void Meshes_with_a_function_interpolate_the_parameter()
    {
        var s = Mesh(5, 1, [0, 0, 0, 10, 0, 0, 0, 10, 255, 10, 10, 255], ("VerticesPerRow", I(2)), ("Function", Ramp));
        Gray(242, Px(Sh(10, 10, Make(s)), 5, 9), 3);
    }

    /// <summary>A flat 30 x 30 Coons patch, black on the left and white on the right.</summary>
    private static readonly byte[] CoonsSquare =
    [
        0,
        0, 0, 0, 10, 0, 20, 0, 30, // P00 P01 P02 P03: left edge, upwards in v
        10, 30, 20, 30, 30, 30, // P13 P23 P33
        30, 20, 30, 10, 30, 0, // P32 P31 P30
        20, 0, 10, 0, // P20 P10
        0, 0, 255, 255, // c00 c03 c33 c30
    ];

    [Fact]
    public void Coons_patches_fill_their_outline()
    {
        var d = Sh(30, 30, Make(Mesh(6, 1, CoonsSquare)));
        Assert.Equal(900, Area(d), 3);
        Gray(4, Px(d, 0, 15), 4);
        Gray(251, Px(d, 29, 15), 4);
        Gray(128, Px(d, 15, 15), 6);
    }

    [Fact]
    public void A_patch_with_flag_1_continues_from_the_top_edge()
    {
        // The second patch shares P03 P13 P23 P33 (the line y = 30) and its colours c03, c33, and goes on to y = 60.
        byte[] second =
        [
            1,
            30, 40, 30, 50, 30, 60, // P13 P23 P33
            20, 60, 10, 60, 0, 60, // P32 P31 P30
            0, 50, 0, 40, // P20 P10
            255, 0, // c33 c30
        ];
        var d = Sh(30, 60, Make(Mesh(6, 1, [.. CoonsSquare, .. second])));
        Assert.Equal(1800, Area(d), 3);
        Gray(4, Px(d, 0, 45), 4);
        Gray(251, Px(d, 29, 45), 4);
    }

    [Fact]
    public void A_tensor_patch_with_its_inner_points_on_thirds_matches_the_coons_patch()
    {
        byte[] inner = [10, 10, 10, 20, 20, 20, 20, 10]; // P11 P12 P22 P21
        byte[] tensor = [.. CoonsSquare[..25], .. inner, .. CoonsSquare[25..]];
        var coons = Sh(30, 30, Make(Mesh(6, 1, CoonsSquare))).GetRgba();
        var t = Sh(30, 30, Make(Mesh(7, 1, tensor))).GetRgba();
        for (int i = 0; i < coons.Length; i++) Assert.InRange(t[i] - coons[i], -2, 2);
    }

    // ---- Reading ----

    /// <summary>A white triangle over the lower-left half of a 10 x 10 square: its long edge crosses pixels diagonally.</summary>
    private static readonly byte[] HalfSquare = [0, 0, 0, 255, 0, 10, 0, 255, 0, 0, 10, 255];

    [Fact]
    public void Without_AntiAlias_a_mesh_edge_is_hard()
    {
        foreach (var flag in new[] { Array.Empty<(string, PdfObject)>(), [("AntiAlias", F)] })
        {
            var rgba = Sh(10, 10, Make(Mesh(4, 1, HalfSquare, flag))).GetRgba();
            for (int i = 3; i < rgba.Length; i += 4) Assert.True(rgba[i] is 0 or 255, $"alpha {rgba[i]} at pixel {i / 4}");
        }
    }

    [Fact]
    public void AntiAlias_smooths_the_outer_edge_of_a_mesh()
    {
        var d = Sh(10, 10, Make(Mesh(4, 1, HalfSquare, ("AntiAlias", T))));
        // The diagonal x + y = 10 halves the pixels it crosses, so the area is the true one.
        Assert.Equal(50, Area(d), 1.5);
        Assert.InRange(Px(d, 4, 5)[3], 90, 170);
        Assert.Equal(255, Px(d, 4, 4)[3]);
        Assert.Equal(0, Px(d, 6, 6)[3]);
        // The colour on the edge is still the mesh colour: only its coverage is partial.
        Gray(255, [.. Px(d, 4, 5)[..3], 255], 0);
    }

    [Fact]
    public void AntiAlias_leaves_no_seam_between_triangles()
    {
        // Two triangles sharing the diagonal of the square, and a 30 x 30 patch cut into many small triangles.
        var lattice = Sh(10, 10, Make(Mesh(5, 1, [0, 0, 0, 10, 0, 0, 0, 10, 255, 10, 10, 255], ("VerticesPerRow", I(2)), ("AntiAlias", T))));
        var patch = Sh(30, 30, Make(Mesh(6, 1, CoonsSquare, ("AntiAlias", T))));
        foreach (var d in new[] { lattice, patch })
        {
            var rgba = d.GetRgba();
            for (int i = 3; i < rgba.Length; i += 4) Assert.Equal(255, rgba[i]);
        }
    }

    [Fact]
    public void Broken_shadings_are_refused()
    {
        Assert.Throws<PdfFormatException>(() => Make(D(("ShadingType", I(9)), ("ColorSpace", N("DeviceGray")))));
        Assert.Throws<PdfFormatException>(() => Make(D(("ShadingType", I(2)), ("ColorSpace", N("DeviceGray")), ("Coords", Nums(0, 0, 1, 0)))));
        Assert.Throws<PdfFormatException>(() => Make(D(("ShadingType", I(2)), ("ColorSpace", N("Pattern")), ("Coords", Nums(0, 0, 1, 0)), ("Function", Ramp))));
        Assert.Throws<PdfFormatException>(() => Make(D(("ShadingType", I(2)), ("ColorSpace", N("DeviceGray")), ("Function", Ramp))));
        Assert.Throws<PdfFormatException>(() => Make(D(("ShadingType", I(4)), ("ColorSpace", N("DeviceGray")))));
        Assert.Throws<PdfFormatException>(() => Make(Mesh(4, 1, [], ("BitsPerFlag", I(3)))));
        Assert.Throws<PdfFormatException>(() => Make(Mesh(5, 1, [], ("VerticesPerRow", I(1)))));
        Assert.Throws<PdfFormatException>(() => Make(N("Nothing")));
    }

    [Fact]
    public void Shadings_report_what_core_needs()
    {
        var s = Make(Axial(0, 0, 1, 0, extra: [("BBox", Nums(4, 4, 0, 0)), ("Background", Nums(0.25))]));
        Assert.Equal(2, s.Type);
        Assert.Same(DeviceGray.Instance, s.ColorSpace);
        Assert.Equal(new Rect(0, 0, 4, 4), s.BoundingBox);
        Assert.Equal([0.25], s.Background!);
    }

    [Fact]
    public void The_factory_reads_each_shading_object_once()
    {
        var obj = Axial(0, 0, 1, 0);
        var factory = new GraphicsFactory();
        var r = new FakeResolver();
        Assert.Same(factory.CreateShading(obj, r), factory.CreateShading(obj, r));
    }

    [Fact]
    public void A_page_default_space_replaces_the_shading_space_and_is_cached_apart()
    {
        var obj = Axial(0, 0, 1, 0);
        var factory = new GraphicsFactory();
        var r = new FakeResolver();
        var calGray = factory.CreateColorSpace(A(N("CalGray"), D(("WhitePoint", Nums(0.9505, 1, 1.089)), ("Gamma", R(2.2)))), r);
        var withDefault = factory.CreateShading(obj, r, calGray);
        Assert.Same(calGray, withDefault.ColorSpace);
        Assert.Same(withDefault, factory.CreateShading(obj, r, calGray));
        // The same shading without a default keeps its own space.
        Assert.Same(DeviceGray.Instance, factory.CreateShading(obj, r).ColorSpace);
    }

    [Fact]
    public void A_shading_with_a_singular_matrix_paints_nothing()
    {
        Assert.Equal(0, Area(Sh(4, 4, Make(Axial(0, 0, 4, 0, true, true)), new Matrix(0, 0, 0, 0, 0, 0))));
    }
}
