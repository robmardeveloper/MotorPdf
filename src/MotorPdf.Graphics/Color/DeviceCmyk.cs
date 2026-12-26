// The coefficients in this file come from pdf.js (src/core/colorspace.js, DeviceCmykCS),
// Copyright 2012 Mozilla Foundation, licensed under the Apache License, Version 2.0.
// Only the numbers were taken. See THIRD-PARTY-NOTICES.md at the root of the repository.

namespace MotorPdf.Graphics.Color;

/// <summary>
/// DeviceCMYK. <see cref="Instance"/> has no colour profile. Readers that follow the specification use a printing
/// profile, so the simple formula R = (1 - C)(1 - K) gives colours that are too bright and too saturated next to
/// theirs. Instead each channel is a second-degree polynomial in C, M, Y and K, fitted by pdf.js to the sampled table
/// of the US Web Coated (SWOP) profile. Values outside 0..255 are clamped.
/// </summary>
/// <remarks>
/// A document with an output intent (14.11.5) says which printing condition its CMYK is for. <see cref="WithProfile"/>
/// gives a DeviceCMYK that goes to RGB through that profile instead. It is still DeviceCMYK in every other way:
/// overprint mode 1 and CMYK groups treat it as the device space, because the output intent only describes the
/// device and does not change the colour space (8.6.5.7).
/// </remarks>
internal sealed class DeviceCmyk : ColorSpaceBase
{
    public static readonly DeviceCmyk Instance = new(null, false);

    private readonly IccProfile? _profile;
    private readonly IccProfile? _plain;
    private readonly bool _blackPoint;

    private DeviceCmyk(IccProfile? profile, bool blackPoint) : base("DeviceCMYK", 4, [0, 0, 0, 1])
    {
        _plain = profile;
        _blackPoint = blackPoint;
        _profile = blackPoint ? profile?.WithBlackPointCompensation() : profile;
    }

    /// <summary>
    /// DeviceCMYK converted through <paramref name="profile"/>, or <see cref="Instance"/> when the profile is null or
    /// is not a CMYK one.
    /// </summary>
    public static DeviceCmyk WithProfile(IccProfile? profile, bool blackPoint) =>
        profile is { Components: 4 } ? new DeviceCmyk(profile, blackPoint) : Instance;

    /// <summary>True when colours go through an output intent profile.</summary>
    public bool UsesProfile => _profile is not null;

    /// <summary>The output intent profile, before any intent or black point change, or null.</summary>
    public IccProfile? Profile => _plain;

    /// <summary>The profile colours go to the screen through, with black point compensation if it is on. Else null.</summary>
    public IccProfile? ShownProfile => _profile;

    public override IColorSpace ForIntent(RenderingIntent intent)
    {
        if (_plain is null) return this;
        var profile = _plain.ForIntent(intent);
        if (ReferenceEquals(profile, _plain)) return this;
        return Variant(intent, () => new DeviceCmyk(profile, _blackPoint));
    }

    public override IColorSpace ForBlackPoint(bool on) =>
        _plain is null || on == _blackPoint ? this : BlackPointVariant(on, () => new DeviceCmyk(_plain, on));

    public override void ToRgb(ReadOnlySpan<double> s, Span<double> rgb)
    {
        if (_profile is not null)
        {
            Span<double> unit = stackalloc double[4];
            for (int i = 0; i < 4; i++) unit[i] = Unit(s, i);
            _profile.ToRgb(unit, rgb);
            return;
        }

        double c = Unit(s, 0), m = Unit(s, 1), y = Unit(s, 2), k = Unit(s, 3);

        double r = 255
            + c * (-4.387332384609988 * c + 54.48615194189176 * m + 18.82290502165302 * y + 212.25662451639585 * k - 285.2331026137004)
            + m * (1.7149763477362134 * m - 5.6096736904047315 * y - 17.873870861415444 * k - 5.497006427196366)
            + y * (-2.5217340131683033 * y - 21.248923337353073 * k + 17.5119270841813)
            + k * (-21.86122147463605 * k - 189.48180835922747);

        double g = 255
            + c * (8.841041422036149 * c + 60.118027045597366 * m + 6.871425592049007 * y + 31.159100130055922 * k - 79.2970844816548)
            + m * (-15.310361306967817 * m + 17.575251261109482 * y + 131.35250912493976 * k - 190.9453302588951)
            + y * (4.444339102852739 * y + 9.8632861493405 * k - 24.86741582555878)
            + k * (-20.737325471181034 * k - 187.80453709719578);

        double b = 255
            + c * (0.8842522430003296 * c + 8.078677503112928 * m + 30.89978309703729 * y - 0.23883238689178934 * k - 14.183576799673286)
            + m * (10.49593273432072 * m + 63.02378494754052 * y + 50.606957656360734 * k - 112.23884253719248)
            + y * (0.03296041114873217 * y + 115.60384449646641 * k - 193.58209356861505)
            + k * (-22.33816807309886 * k - 180.12613974708367);

        rgb[0] = Math.Clamp(r / 255, 0, 1);
        rgb[1] = Math.Clamp(g / 255, 0, 1);
        rgb[2] = Math.Clamp(b / 255, 0, 1);
    }
}

/// <summary>
/// DeviceGray in a PDF/X document: the gray is the black ink of the output condition (ISO 15930), so it goes to RGB
/// as the DeviceCMYK colour 0 0 0 1−g of the output intent (the gray to CMYK rule of 10.4.2). In a CMYK group a solid
/// gray, this one or a plain DeviceGray, enters the inks the same way, as black ink only, and when it overprints it
/// keeps the spot inks (11.7.4.5, table 148). Gray images still enter those inks through RGB.
/// </summary>
internal sealed class GrayAsBlack(IColorSpace cmyk) : ColorSpaceBase("DeviceGray", 1, [0])
{
    public override void ToRgb(ReadOnlySpan<double> c, Span<double> rgb)
    {
        Span<double> ink = stackalloc double[4];
        ink[3] = 1 - Unit(c, 0);
        cmyk.ToRgb(ink, rgb);
    }

    public override IColorSpace ForIntent(RenderingIntent intent)
    {
        var inner = cmyk.ForIntent(intent);
        return ReferenceEquals(inner, cmyk) ? this : Variant(intent, () => new GrayAsBlack(inner));
    }

    public override IColorSpace ForBlackPoint(bool on)
    {
        var inner = cmyk.ForBlackPoint(on);
        return ReferenceEquals(inner, cmyk) ? this : BlackPointVariant(on, () => new GrayAsBlack(inner));
    }
}
