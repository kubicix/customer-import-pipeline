using MudBlazor;

namespace CustomerImport.Web.Components;

/// <summary>
/// One light theme for an operations tool: deep ink chrome, a petrol primary for actions, a cool grey ground so white
/// work surfaces stand out. Text colours meet WCAG AA on their backgrounds; status is never shown by colour alone.
/// </summary>
public static class AppTheme
{
    private static readonly string[] _fontStack =
        ["\"Segoe UI Variable Text\"", "\"Segoe UI\"", "system-ui", "-apple-system", "Roboto", "\"Helvetica Neue\"", "Arial", "sans-serif"];

    public static MudTheme Theme { get; } = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#0B6466",
            PrimaryContrastText = "#FFFFFF",
            Secondary = "#1F3A4D",
            Tertiary = "#6B4E16",
            Info = "#1D5C96",
            Success = "#2E6B30",
            Warning = "#8A5300",
            Error = "#B3261E",
            Dark = "#16232B",
            Background = "#EEF2F3",
            Surface = "#FFFFFF",
            AppbarBackground = "#16232B",
            AppbarText = "#F2F6F7",
            DrawerBackground = "#FFFFFF",
            DrawerText = "#24343E",
            DrawerIcon = "#4A5C66",
            TextPrimary = "#16232B",
            TextSecondary = "#4A5C66",
            ActionDefault = "#4A5C66",
            LinesDefault = "#D5DDE0",
            LinesInputs = "#8597A0",
            Divider = "#D5DDE0",
            TableLines = "#E3E9EB",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = _fontStack, LetterSpacing = "normal" },
            H4 = new H4Typography { FontFamily = _fontStack, FontWeight = "600", LetterSpacing = "-0.01em" },
            H5 = new H5Typography { FontFamily = _fontStack, FontWeight = "600", LetterSpacing = "-0.005em" },
            H6 = new H6Typography { FontFamily = _fontStack, FontWeight = "600", LetterSpacing = "normal" },
            Button = new ButtonTypography { FontFamily = _fontStack, FontWeight = "600", TextTransform = "none", LetterSpacing = "normal" },
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "6px",
            AppbarHeight = "60px",
        },
    };
}
