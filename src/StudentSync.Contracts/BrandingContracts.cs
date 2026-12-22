namespace StudentSync.Contracts;

// The brand of the app: name, words, logos, colours and fonts (owner request 2026-12-22). The admin changes all of it
// under Admin ▸ Branding; nothing here needs a code change.

/// <summary>The six brand colours, as #RRGGBB. Every other colour on screen is worked out from these.</summary>
/// <param name="Dark">Background of the side menu, the sign-in panel and the phone's status bar.</param>
/// <param name="Ink">Headings and important text on light backgrounds.</param>
/// <param name="Main">Buttons, links and whatever is selected.</param>
/// <param name="Bright">Highlights on dark backgrounds.</param>
/// <param name="Soft">Soft panels and badges.</param>
/// <param name="OnDark">Text on dark backgrounds.</param>
public sealed record BrandColorsDto(string Dark, string Ink, string Main, string Bright, string Soft, string OnDark);

/// <summary>What the admin chooses. A picture left empty uses the built-in artwork.</summary>
public record BrandContentDto
{
    public string Name { get; init; } = BrandDefaults.Name;
    /// <summary>Under the app icon on a phone's home screen, where long names are cut off.</summary>
    public string ShortName { get; init; } = BrandDefaults.Name;
    public string? Tagline { get; init; }
    /// <summary>One line saying what the institute does, shown under the logo.</summary>
    public string? ServiceLine { get; init; }
    public BrandColorsDto Colors { get; init; } = BrandDefaults.Colors;
    public string HeadingFont { get; init; } = BrandDefaults.HeadingFont;
    public string BodyFont { get; init; } = BrandDefaults.BodyFont;
    /// <summary>Wide logo for white and light backgrounds.</summary>
    public Guid? LogoLightId { get; init; }
    /// <summary>Wide logo for dark backgrounds.</summary>
    public Guid? LogoDarkId { get; init; }
    /// <summary>The symbol alone, for light backgrounds.</summary>
    public Guid? SymbolLightId { get; init; }
    /// <summary>The symbol alone, for dark backgrounds.</summary>
    public Guid? SymbolDarkId { get; init; }
    /// <summary>Square picture for the home screen and the browser tab.</summary>
    public Guid? AppIconId { get; init; }
    /// <summary>Width (and height) of the app icon in pixels. Worked out on saving; whatever is sent is ignored.</summary>
    public int? AppIconSize { get; init; }
}

/// <summary>The brand as everyone sees it, signed in or not. <c>Version</c> changes whenever the brand is saved.</summary>
public sealed record BrandDto(BrandContentDto Content, string Version)
{
    public static readonly BrandDto Default = new(BrandDefaults.Content, "0");
}

public sealed record BrandEditorDto(BrandContentDto Content, string? RowVersion);
public sealed record SaveBrandRequest(BrandContentDto Content, string? RowVersion);
public sealed record BrandImageDto(Guid Id);

/// <summary>The built-in brand (BellMates brand book, edition 03 / 2026), used until the admin changes something.</summary>
public static class BrandDefaults
{
    public const string Name = "BellMates";
    public const string Tagline = "Together till the last bell.";
    public const string ServiceLine = "1-to-1 online tutoring";
    public const string HeadingFont = "Poppins";
    public const string BodyFont = "DM Sans";

    /// <summary>Midnight, Ink, Teal, Aqua, Mint and Frost.</summary>
    public static readonly BrandColorsDto Colors = new("#071F3C", "#021E5A", "#009EA0", "#21D8C2", "#ACF7D6", "#F1FFFA");

    public static readonly BrandContentDto Content = new() { Tagline = Tagline, ServiceLine = ServiceLine };

    /// <summary>Fonts the admin can choose from. All are free Google Fonts with the weights the app uses (400 to 700).</summary>
    public static readonly IReadOnlyList<string> Fonts =
        ["Poppins", "DM Sans", "Inter", "Plus Jakarta Sans", "Nunito", "Montserrat", "Lexend", "Manrope"];
}

/// <summary>Colour arithmetic shared by the check on saving and the theme the web app writes out.</summary>
public static class BrandPalette
{
    public static bool IsHex(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    public static (int R, int G, int B) Rgb(string hex) =>
        (Convert.ToInt32(hex.Substring(1, 2), 16), Convert.ToInt32(hex.Substring(3, 2), 16), Convert.ToInt32(hex.Substring(5, 2), 16));

    public static string Hex(double r, double g, double b) =>
        $"#{(int)Math.Round(Math.Clamp(r, 0, 255)):X2}{(int)Math.Round(Math.Clamp(g, 0, 255)):X2}{(int)Math.Round(Math.Clamp(b, 0, 255)):X2}";

    /// <summary>Blends <paramref name="hex"/> toward <paramref name="other"/>: 0 keeps it, 1 gives the other colour.</summary>
    public static string Mix(string hex, string other, double amount)
    {
        var (r, g, b) = Rgb(hex);
        var (r2, g2, b2) = Rgb(other);
        return Hex(r + ((r2 - r) * amount), g + ((g2 - g) * amount), b + ((b2 - b) * amount));
    }

    /// <summary>WCAG relative luminance, 0 (black) to 1 (white).</summary>
    public static double Luminance(string hex)
    {
        var (r, g, b) = Rgb(hex);
        static double Channel(int c) { var v = c / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        return (0.2126 * Channel(r)) + (0.7152 * Channel(g)) + (0.0722 * Channel(b));
    }

    /// <summary>WCAG contrast ratio, 1 to 21. Body text needs 4.5.</summary>
    public static double Contrast(string a, string b)
    {
        var (hi, lo) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    /// <summary>The colour itself when text in it is readable on <paramref name="background"/>, otherwise the nearest
    /// darker (or, on a dark background, lighter) shade that is.</summary>
    public static string Readable(string hex, string background, double ratio = 4.5)
    {
        var toward = Luminance(background) > 0.4 ? "#000000" : "#FFFFFF";
        for (var step = 0; step <= 20; step++)
        {
            var shade = Mix(hex, toward, step / 20.0);
            if (Contrast(shade, background) >= ratio) return shade;
        }
        return toward;
    }
}
