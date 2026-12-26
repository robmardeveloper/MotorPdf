using System.Runtime.CompilerServices;
using MotorPdf.Graphics.Color;
using MotorPdf.Graphics.Functions;
using MotorPdf.Graphics.Shadings;

namespace MotorPdf.Graphics;

/// <summary>Entry point of the Graphics part: what the adapter puts in <see cref="EngineParts.Graphics"/>.</summary>
internal sealed class GraphicsFactory(DecodeLimits? limits = null) : IGraphicsFactory
{
    private readonly DecodeLimits _limits = limits ?? DecodeLimits.Default;

    // The same space object is selected again and again (cs, CS, every image). Reading it once per object is enough.
    // The table holds the objects weakly, so it goes away with the document.
    private readonly ConditionalWeakTable<PdfObject, IColorSpace> _spaces = new();
    private readonly ConditionalWeakTable<PdfObject, IPdfFunction> _functions = new();
    private readonly ConditionalWeakTable<PdfObject, IShading> _shadings = new();

    /// <summary>DeviceCMYK through an output intent profile, by profile stream.</summary>
    private readonly ConditionalWeakTable<PdfStream, IColorSpace> _outputSpaces = new();

    /// <summary>Spaces whose nested device spaces stand for others, by space object and then by those others.</summary>
    private readonly ConditionalWeakTable<PdfObject, System.Collections.Concurrent.ConcurrentDictionary<DeviceSpaces, IColorSpace>> _spacesWithDevices = new();

    /// <summary>Shadings built with a page Default space, by shading and then by that space.</summary>
    private readonly ConditionalWeakTable<PdfObject, ConditionalWeakTable<IColorSpace, IShading>> _shadingsWithSpace = new();

    public IColorSpace CreateColorSpace(PdfObject spaceObject, IPdfResolver resolver)
    {
        var resolved = resolver.Resolve(spaceObject);
        if (resolved is PdfName name && ColorSpaceReader.FromName(name.Value) is { } simple) return simple;
        if (_spaces.TryGetValue(resolved, out var cached)) return cached;
        var space = ColorSpaceReader.Read(resolved, resolver, blackPoint: BlackPointCompensation);
        _spaces.AddOrUpdate(resolved, space);
        return space;
    }

    public IColorSpace CreateColorSpace(PdfObject spaceObject, IPdfResolver resolver, DeviceSpaces devices)
    {
        if (devices.IsPlain) return CreateColorSpace(spaceObject, resolver);
        var resolved = resolver.Resolve(spaceObject);
        if (resolved is PdfName name && ColorSpaceReader.FromName(name.Value) is { } simple) return simple;
        var table = _spacesWithDevices.GetOrCreateValue(resolved);
        return table.GetOrAdd(devices, d => ColorSpaceReader.Read(resolved, resolver, blackPoint: BlackPointCompensation, devices: d));
    }

    /// <summary>DeviceGray as the black ink of an output intent, by its DeviceCMYK.</summary>
    private readonly ConditionalWeakTable<IColorSpace, IColorSpace> _grayAsBlack = new();

    public IColorSpace? CreateGrayAsBlack(IColorSpace outputCmyk) =>
        outputCmyk is DeviceCmyk { UsesProfile: true } ? _grayAsBlack.GetValue(outputCmyk, cmyk => new GrayAsBlack(cmyk)) : null;

    public IColorSpace CreateDeviceCmyk(PdfStream profile, IPdfResolver resolver)
    {
        if (_outputSpaces.TryGetValue(profile, out var cached)) return cached;
        var space = DeviceCmyk.WithProfile(ColorSpaceReader.CmykOutputProfile(profile, resolver), BlackPointCompensation);
        _outputSpaces.AddOrUpdate(profile, space);
        return space;
    }

    /// <summary>Throws <see cref="PdfFormatException"/> when the function cannot be built. Once built, it never throws.</summary>
    public IPdfFunction CreateFunction(PdfObject functionObject, IPdfResolver resolver)
    {
        var resolved = resolver.Resolve(functionObject);
        if (_functions.TryGetValue(resolved, out var cached)) return cached;
        var function = FunctionReader.Read(resolved, resolver);
        _functions.AddOrUpdate(resolved, function);
        return function;
    }

    /// <summary>Throws <see cref="PdfFormatException"/> when the shading cannot be built, so Core can skip it.</summary>
    public IShading CreateShading(PdfObject shadingObject, IPdfResolver resolver, IColorSpace? colorSpace = null)
    {
        var resolved = resolver.Resolve(shadingObject);
        var table = colorSpace is null ? null : _shadingsWithSpace.GetOrCreateValue(resolved);
        if (table is null ? _shadings.TryGetValue(resolved, out var cached) : table.TryGetValue(colorSpace!, out cached))
            return cached;
        var shading = ShadingReader.Read(resolved, resolver, BlackPointCompensation, colorSpace);
        if (table is null) _shadings.AddOrUpdate(resolved, shading);
        else table.AddOrUpdate(colorSpace!, shading);
        return shading;
    }

    /// <summary>Simulates overprint on the pages it creates, as an overprint preview does. Off by default.</summary>
    public bool SimulateOverprint { get; init; }

    /// <summary>Converts ICC colours with black point compensation (see <see cref="IccProfile.WithBlackPointCompensation"/>). Off by default.</summary>
    public bool BlackPointCompensation { get; init; }

    /// <summary>False paints whole pixels or nothing, as a RIP does (see <see cref="PageDevice.Antialiasing"/>). On by default.</summary>
    public bool Antialiasing { get; init; } = true;

    public IPageDevice CreatePage(int width, int height, bool transparentBackground)
    {
        if ((long)width * height > _limits.MaxImagePixels)
            throw new PdfLimitException($"Page bitmap of {width} x {height} pixels is over the limit.");
        return new PageDevice(width, height, transparentBackground) { SimulateOverprint = SimulateOverprint, Antialiasing = Antialiasing };
    }
}
