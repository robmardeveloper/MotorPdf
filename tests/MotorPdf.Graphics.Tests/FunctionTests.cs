using System.Text;
using static MotorPdf.Graphics.Tests.Pdf;

namespace MotorPdf.Graphics.Tests;

public class FunctionTests
{
    private readonly FakeResolver _r = new();
    private readonly GraphicsFactory _f = new();

    private IPdfFunction Function(PdfObject o) => _f.CreateFunction(o, _r);

    private static double[] Eval(IPdfFunction f, params double[] input)
    {
        var o = new double[f.Outputs];
        f.Evaluate(input, o);
        return o;
    }

    private static void Near(double[] expected, double[] actual, double tolerance = 1e-9)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], tolerance);
    }

    private static PdfArray Nums(params double[] v) => A([.. v.Select(x => (PdfObject)R(x))]);

    private static PdfStream PostScript(string program, double[] domain, double[] range) =>
        Stream(D(("FunctionType", I(4)), ("Domain", Nums(domain)), ("Range", Nums(range))), Encoding.ASCII.GetBytes(program));

    private IPdfFunction Ps(string program, int inputs = 1, int outputs = 1)
    {
        var domain = Enumerable.Range(0, inputs).SelectMany(_ => new[] { -1000.0, 1000 }).ToArray();
        var range = Enumerable.Range(0, outputs).SelectMany(_ => new[] { -1000.0, 1000 }).ToArray();
        return Function(PostScript(program, domain, range));
    }

    // ---- Type 2

    [Fact]
    public void Exponential_linear_and_squared()
    {
        var lin = Function(D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(1, 0, 0)), ("C1", Nums(0, 0, 1)), ("N", I(1))));
        Assert.Equal(1, lin.Inputs);
        Assert.Equal(3, lin.Outputs);
        Near([0.75, 0, 0.25], Eval(lin, 0.25));

        var sq = Function(D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("N", I(2))));
        Near([0.25], Eval(sq, 0.5));     // C0 = [0] and C1 = [1] by default
        Near([1], Eval(sq, 7));           // input clipped to the domain
    }

    [Fact]
    public void Exponential_with_range_and_bad_powers()
    {
        var f = Function(D(("FunctionType", I(2)), ("Domain", Nums(-1, 1)), ("Range", Nums(0, 0.5)), ("N", R(0.5))));
        Near([0.5], Eval(f, 1));      // sqrt(1) = 1, clipped to 0.5
        Near([0], Eval(f, -1));       // (-1)^0.5 is not a number: 0
        Near([0], Eval(f, double.NaN));
    }

    // ---- Type 0

    [Fact]
    public void Sampled_one_input_interpolates_between_samples()
    {
        // 3 samples, 8 bits: 0, 255, 0 over [0 1], so a tent.
        var f = Function(Stream(D(("FunctionType", I(0)), ("Domain", Nums(0, 1)), ("Range", Nums(0, 1)),
            ("Size", A(I(3))), ("BitsPerSample", I(8))), [0, 255, 0]));
        Near([0], Eval(f, 0));
        Near([0.5], Eval(f, 0.25));
        Near([1], Eval(f, 0.5));
        Near([0.5], Eval(f, 0.75));
        Near([0], Eval(f, 1));
    }

    [Fact]
    public void Sampled_two_inputs_is_bilinear()
    {
        // 2 x 2 grid, first input varies fastest: (0,0)=0, (1,0)=100, (0,1)=200, (1,1)=255.
        var f = Function(Stream(D(("FunctionType", I(0)), ("Domain", Nums(0, 1, 0, 1)), ("Range", Nums(0, 255)),
            ("Size", A(I(2), I(2))), ("BitsPerSample", I(8)), ("Decode", Nums(0, 255))), [0, 100, 200, 255]));
        Near([100], Eval(f, 1, 0));
        Near([200], Eval(f, 0, 1));
        Near([(0 + 100 + 200 + 255) / 4.0], Eval(f, 0.5, 0.5));
    }

    [Fact]
    public void Sampled_reads_every_sample_size()
    {
        foreach (var (bits, data, last) in new (int, byte[], double)[]
                 {
                     (1, [0b0100_0000], 1), (2, [0b0011_0000], 3), (4, [0x0F], 15), (12, [0x00, 0x0F, 0xFF], 4095),
                     (16, [0, 0, 0xFF, 0xFF], 65535), (24, [0, 0, 0, 0xFF, 0xFF, 0xFF], 16777215),
                     (32, [0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF], uint.MaxValue),
                 })
        {
            var f = Function(Stream(D(("FunctionType", I(0)), ("Domain", Nums(0, 1)), ("Range", Nums(0, 1)),
                ("Size", A(I(2))), ("BitsPerSample", I(bits)), ("Decode", Nums(0, last))), data));
            Near([0], Eval(f, 0));
            Near([1], Eval(f, 1));
        }
    }

    [Fact]
    public void Sampled_with_two_outputs_and_encode()
    {
        // 2 samples with 2 outputs each. /Encode [1 0] reverses the table.
        var f = Function(Stream(D(("FunctionType", I(0)), ("Domain", Nums(0, 1)), ("Range", Nums(0, 1, 0, 1)),
            ("Size", A(I(2))), ("BitsPerSample", I(8)), ("Encode", Nums(1, 0))), [0, 255, 255, 0]));
        Near([1, 0], Eval(f, 0));
        Near([0, 1], Eval(f, 1));
    }

    [Fact]
    public void Sampled_short_data_reads_zeros_and_huge_grids_are_refused()
    {
        var f = Function(Stream(D(("FunctionType", I(0)), ("Domain", Nums(0, 1)), ("Range", Nums(0, 1)),
            ("Size", A(I(4))), ("BitsPerSample", I(8))), [255]));
        Near([1], Eval(f, 0));
        Near([0], Eval(f, 1));

        var huge = Stream(D(("FunctionType", I(0)), ("Domain", Nums(0, 1, 0, 1)), ("Range", Nums(0, 1)),
            ("Size", A(I(100000), I(100000))), ("BitsPerSample", I(8))), []);
        Assert.Throws<PdfLimitException>(() => Function(huge));
    }

    // ---- Type 3

    [Fact]
    public void Stitching_picks_the_piece_and_maps_it()
    {
        var up = D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(0)), ("C1", Nums(1)), ("N", I(1)));
        var f = Function(D(("FunctionType", I(3)), ("Domain", Nums(0, 1)), ("Functions", A(up, up)),
            ("Bounds", Nums(0.5)), ("Encode", Nums(0, 1, 1, 0))));
        Near([0], Eval(f, 0));
        Near([0.5], Eval(f, 0.25));
        Near([1], Eval(f, 0.5));    // the bound belongs to the second piece, which starts at 1
        Near([0.5], Eval(f, 0.75));
        Near([0], Eval(f, 1));
    }

    [Fact]
    public void Stitching_with_a_bound_on_the_domain_start()
    {
        var zero = D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(0)), ("C1", Nums(0)), ("N", I(1)));
        var one = D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(1)), ("C1", Nums(1)), ("N", I(1)));
        var f = Function(D(("FunctionType", I(3)), ("Domain", Nums(0, 1)), ("Functions", A(zero, one)), ("Bounds", Nums(0)), ("Encode", Nums(0, 1, 0, 1))));
        Near([0], Eval(f, 0));
        Near([1], Eval(f, 0.1));
    }

    [Fact]
    public void Stitching_cycles_are_refused()
    {
        _r.Objects[1] = D(("FunctionType", I(3)), ("Domain", Nums(0, 1)), ("Functions", A(new PdfReference(1, 0))), ("Encode", Nums(0, 1)));
        Assert.Throws<PdfFormatException>(() => Function(new PdfReference(1, 0)));
    }

    // ---- Type 4

    [Theory]
    [InlineData("{ 2 mul 1 add }", 3, 7)]
    [InlineData("{ dup mul }", -3, 9)]
    [InlineData("{ 7 exch sub }", 2, 5)]
    [InlineData("{ 2 div }", 3, 1.5)]
    [InlineData("{ cvi 4 idiv }", 9, 2)]
    [InlineData("{ cvi -7 exch mod }", 3, -1)]
    [InlineData("{ abs neg }", 4, -4)]
    [InlineData("{ round }", 2.5, 3)]
    [InlineData("{ round }", -2.5, -2)]
    [InlineData("{ truncate }", -2.7, -2)]
    [InlineData("{ floor }", -2.2, -3)]
    [InlineData("{ ceiling }", 2.2, 3)]
    [InlineData("{ sqrt }", 16, 4)]
    [InlineData("{ 90 add sin }", 0, 1)]
    [InlineData("{ cos }", 180, -1)]
    [InlineData("{ 1 atan }", 1, 45)]
    [InlineData("{ -1 atan }", 0, 180)]
    [InlineData("{ 2 exch exp }", 8, 256)]
    [InlineData("{ ln }", 1, 0)]
    [InlineData("{ log }", 100, 2)]
    [InlineData("{ cvi 3 bitshift }", 1, 8)]
    [InlineData("{ cvi -1 bitshift }", 8, 4)]
    [InlineData("{ cvi 6 and }", 3, 2)]
    [InlineData("{ cvi 4 or }", 3, 7)]
    [InlineData("{ cvi 1 xor }", 3, 2)]
    [InlineData("{ cvi not }", 0, -1)]
    public void PostScript_operators(string program, double x, double expected)
    {
        Near([expected], Eval(Ps(program), x), 1e-9);
    }

    [Theory]
    [InlineData("{ 0.5 gt { 1 } { 0 } ifelse }", 0.7, 1)]
    [InlineData("{ 0.5 gt { 1 } { 0 } ifelse }", 0.3, 0)]
    [InlineData("{ dup 0.5 lt { pop 9 } if }", 0.2, 9)]
    [InlineData("{ dup 0.5 lt { pop 9 } if }", 0.8, 0.8)]
    [InlineData("{ dup 0 ge exch 1 le and { 1 } { 0 } ifelse }", 0.5, 1)]
    [InlineData("{ 1 eq true eq { 5 } { 6 } ifelse }", 1, 5)]
    [InlineData("{ 0 ne not { 3 } if }", 0, 3)]
    [InlineData("{ dup 0 gt { dup 1 gt { pop 2 } { pop 1 } ifelse } { pop 0 } ifelse }", 5, 2)]
    [InlineData("{ dup 0 gt { dup 1 gt { pop 2 } { pop 1 } ifelse } { pop 0 } ifelse }", 0.5, 1)]
    [InlineData("{ dup 0 gt { dup 1 gt { pop 2 } { pop 1 } ifelse } { pop 0 } ifelse }", -1, 0)]
    public void PostScript_conditionals(string program, double x, double expected)
    {
        Near([expected], Eval(Ps(program), x));
    }

    [Fact]
    public void PostScript_stack_operators()
    {
        Near([1, 2, 3], Eval(Ps("{ pop 1 2 3 3 1 roll 3 -1 roll }", 1, 3), 0));     // roll twice returns to 1 2 3
        Near([3, 1, 2], Eval(Ps("{ pop 1 2 3 3 1 roll }", 1, 3), 0));
        Near([1, 2, 1, 2], Eval(Ps("{ pop 1 2 2 copy }", 1, 4), 0));
        Near([1, 2, 1], Eval(Ps("{ pop 1 2 1 index }", 1, 3), 0));
        Near([2, 1], Eval(Ps("{ exch }", 2, 2), 1, 2));
    }

    [Fact]
    public void PostScript_tint_transform_to_cmyk()
    {
        // A typical Separation tint transform: tint to CMYK of a spot colour.
        var f = Ps("{ dup 0.2 mul exch dup 0.8 mul exch dup 0 mul exch 0.1 mul }", 1, 4);
        Near([0.2, 0.8, 0, 0.1], Eval(f, 1));
        Near([0.1, 0.4, 0, 0.05], Eval(f, 0.5));
    }

    [Fact]
    public void PostScript_clips_inputs_and_outputs()
    {
        var f = Function(PostScript("{ 10 mul }", [0, 1], [0, 5]));
        Near([5], Eval(f, 1));   // 10 clipped to 5
        Near([0], Eval(f, -3));  // input clipped to 0
    }

    [Theory]
    [InlineData("{ pop }")]                         // nothing left for the output
    [InlineData("{ 0 div }")]                       // division by zero
    [InlineData("{ neg sqrt }")]                    // negative square root
    [InlineData("{ 1.5 2 idiv }")]                  // idiv needs integers
    [InlineData("{ true add }")]                    // type mismatch
    [InlineData("{ pop pop }")]                     // underflow
    [InlineData("{ 1 { 2 } if }")]                  // if needs a boolean
    public void PostScript_errors_give_zeros(string program)
    {
        Near([0], Eval(Ps(program), 2));
    }

    [Fact]
    public void PostScript_overflow_and_endless_programs_give_zeros()
    {
        var grow = Ps("{ " + string.Concat(Enumerable.Repeat("dup ", 120)) + "}");
        Near([0], Eval(grow, 2));

        var r = new FakeResolver { Limits = new DecodeLimits { MaxType4Operations = 50 } };
        var f = new GraphicsFactory().CreateFunction(PostScript("{ " + string.Concat(Enumerable.Repeat("1 add ", 40)) + "}", [0, 100], [0, 100]), r);
        Near([0], Eval(f, 1));   // 80 steps, over the limit of 50
    }

    [Theory]
    [InlineData("2 mul")]                // no braces
    [InlineData("{ 2 mul")]              // not closed
    [InlineData("{ 2 frobnicate }")]     // unknown operator
    [InlineData("{ { 1 } }")]            // procedure without if
    [InlineData("{ { 1 } { 2 } if }")]   // two procedures need ifelse
    public void PostScript_text_that_cannot_be_read_is_refused(string program)
    {
        Assert.Throws<PdfFormatException>(() => Ps(program));
    }

    [Fact]
    public void PostScript_comments_and_odd_spacing()
    {
        Near([6], Eval(Ps("{%comment\n2\tmul}"), 3));
        Near([6], Eval(Ps("{2 mul}"), 3));
    }

    [Fact]
    public void Broken_function_objects_are_refused()
    {
        Assert.Throws<PdfFormatException>(() => Function(I(3)));
        Assert.Throws<PdfFormatException>(() => Function(D(("FunctionType", I(7)), ("Domain", Nums(0, 1)))));
        Assert.Throws<PdfFormatException>(() => Function(D(("FunctionType", I(2)), ("N", I(1)))));                       // no domain
        Assert.Throws<PdfFormatException>(() => Function(D(("FunctionType", I(2)), ("Domain", Nums(1, 0)), ("N", I(1))))); // reversed
        Assert.Throws<PdfFormatException>(() => Function(D(("FunctionType", I(0)), ("Domain", Nums(0, 1)), ("Range", Nums(0, 1))))); // not a stream
    }

    [Fact]
    public void The_same_object_gives_the_same_function()
    {
        var obj = D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("N", I(1)));
        Assert.Same(Function(obj), Function(obj));
    }
}
