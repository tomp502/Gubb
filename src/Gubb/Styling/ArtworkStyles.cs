using Gubb.Assets;

namespace Gubb.Styling;

/// <summary>Creates style declarations that replace built-in control artwork.</summary>
/// <remarks>Pass the returned declarations to a rule or style sheet. Passing null explicitly removes the corresponding supplied artwork; these helpers do not load image files.</remarks>
public static class ArtworkStyles
{
    /// <summary>Sets or suppresses artwork drawn in an ordinary Button's caption area.</summary>
    /// <remarks>Use <see cref="Gubb.Controls.Button.Icon"/> when an image should appear beside text.</remarks>
    /// <param name="image">The replacement image, or null to suppress the theme artwork.</param>
    /// <param name="tintWithCurrentColor">Whether to tint supported monochrome pixels with the resolved foreground colour.</param>
    /// <param name="important">Whether the declaration takes important cascade priority.</param>
    public static IStyleDeclaration ButtonImage(IconImage? image, bool tintWithCurrentColor = false, bool important = false) =>
        new StyleDeclaration<CssArtworkImage?>(StyleProperties.ButtonArtworkImage,
            StyleValue<CssArtworkImage?>.From(image is null ? null : new CssArtworkImage(image, tintWithCurrentColor)), important);

    /// <summary>Sets or suppresses the filled-star image used by <see cref="Gubb.Controls.Rating"/>.</summary>
    /// <param name="image">The replacement image, or null to suppress the supplied filled-star image.</param>
    /// <param name="tintWithCurrentColor">Whether to tint supported monochrome pixels with the resolved foreground colour.</param>
    /// <param name="important">Whether the declaration takes important cascade priority.</param>
    public static IStyleDeclaration RatingFilledImage(IconImage? image, bool tintWithCurrentColor = false, bool important = false) =>
        new StyleDeclaration<CssArtworkImage?>(StyleProperties.RatingFilledImage,
            StyleValue<CssArtworkImage?>.From(image is null ? null : new CssArtworkImage(image, tintWithCurrentColor)), important);

    /// <summary>Sets or suppresses the empty-star image used by <see cref="Gubb.Controls.Rating"/>.</summary>
    /// <param name="image">The replacement image, or null to suppress the supplied empty-star image.</param>
    /// <param name="tintWithCurrentColor">Whether to tint supported monochrome pixels with the resolved foreground colour.</param>
    /// <param name="important">Whether the declaration takes important cascade priority.</param>
    public static IStyleDeclaration RatingEmptyImage(IconImage? image, bool tintWithCurrentColor = false, bool important = false) =>
        new StyleDeclaration<CssArtworkImage?>(StyleProperties.RatingEmptyImage,
            StyleValue<CssArtworkImage?>.From(image is null ? null : new CssArtworkImage(image, tintWithCurrentColor)), important);

    /// <summary>Sets or suppresses artwork for Gubb-drawn window caption buttons.</summary>
    /// <param name="image">The replacement image, or null to suppress the supplied caption artwork.</param>
    /// <param name="tintWithCurrentColor">Whether to tint supported monochrome pixels with the resolved foreground colour.</param>
    /// <param name="important">Whether the declaration takes important cascade priority.</param>
    public static IStyleDeclaration CaptionImage(IconImage? image, bool tintWithCurrentColor = false, bool important = false) =>
        new StyleDeclaration<CssArtworkImage?>(StyleProperties.CaptionArtworkImage,
            StyleValue<CssArtworkImage?>.From(image is null ? null : new CssArtworkImage(image, tintWithCurrentColor)), important);

    /// <summary>Sets or suppresses the checkbox and radio-button choice mark image.</summary>
    /// <param name="image">The replacement mark image, or null to suppress the theme image.</param>
    /// <param name="important">Whether the declaration takes important cascade priority.</param>
    public static IStyleDeclaration ChoiceMarkImage(IconImage? image, bool important = false) =>
        new StyleDeclaration<IconImage?>(StyleProperties.ChoiceMarkImage,
            StyleValue<IconImage?>.From(image), important);

    /// <summary>Sets or suppresses the fallback image for file rows in a ListBox.</summary>
    /// <param name="image">The replacement file image, or null to suppress the fallback image.</param>
    /// <param name="important">Whether the declaration takes important cascade priority.</param>
    public static IStyleDeclaration ListBoxFileImage(IconImage? image, bool important = false) =>
        new StyleDeclaration<IconImage?>(StyleProperties.ListBoxFileImage,
            StyleValue<IconImage?>.From(image), important);

    /// <summary>Sets or suppresses the fallback image for folder rows in a ListBox.</summary>
    /// <param name="image">The replacement folder image, or null to suppress the fallback image.</param>
    /// <param name="important">Whether the declaration takes important cascade priority.</param>
    public static IStyleDeclaration ListBoxFolderImage(IconImage? image, bool important = false) =>
        new StyleDeclaration<IconImage?>(StyleProperties.ListBoxFolderImage,
            StyleValue<IconImage?>.From(image), important);
}
