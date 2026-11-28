using SkiaSharp;

namespace unp4k.gui.Views;

/// <summary>
/// Pictures made with SkiaSharp (already part of Avalonia): SVG drawings and font sample sheets,
/// returned as PNG bytes for the image preview
/// </summary>
public static class ImageRendering
{
	/// <summary>
	/// An SVG drawn at its own size, scaled to fit <paramref name="maxSide"/>
	/// </summary>
	public static (Byte[] Png, String Description) Svg(Byte[] svg, Int32 maxSide = 2048)
	{
		using var document = new Svg.Skia.SKSvg();
		using var stream = new MemoryStream(svg);
		var picture = document.Load(stream) ?? throw new InvalidDataException("Could not read the SVG");

		var bounds = picture.CullRect;
		if (bounds.Width <= 0 || bounds.Height <= 0) throw new InvalidDataException("The SVG has no size");

		var scale = Math.Min(4f, Math.Min(maxSide / bounds.Width, maxSide / bounds.Height));
		var width = Math.Max(1, (Int32)Math.Ceiling(bounds.Width * scale));
		var height = Math.Max(1, (Int32)Math.Ceiling(bounds.Height * scale));

		using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
		using (var canvas = new SKCanvas(bitmap))
		{
			canvas.Clear(SKColors.Transparent);
			canvas.Scale(scale);
			canvas.Translate(-bounds.Left, -bounds.Top);
			canvas.DrawPicture(picture);
		}

		using var image = SKImage.FromBitmap(bitmap);
		using var png = image.Encode(SKEncodedImageFormat.Png, 100);
		return (png.ToArray(), $"SVG, {bounds.Width:0.#}×{bounds.Height:0.#} (drawn at {width}×{height})");
	}

	/// <summary>
	/// A font's name and a sample of its characters at a few sizes
	/// </summary>
	public static (Byte[] Png, String Description) FontSample(Byte[] font)
	{
		using var data = SKData.CreateCopy(font);
		using var typeface = SKTypeface.FromData(data) ?? throw new InvalidDataException("Not a font SkiaSharp can read");

		const Int32 width = 1400;
		var lines = new (String Text, Single Size)[]
		{
			($"{typeface.FamilyName} {typeface.FontStyle.Weight} {(typeface.IsItalic ? "italic" : String.Empty)}", 34),
			("ABCDEFGHIJKLMNOPQRSTUVWXYZ", 28),
			("abcdefghijklmnopqrstuvwxyz", 28),
			("0123456789 .,:;!?@#$%&*()[]{}<>/\\+-=_", 28),
			("The quick brown fox jumps over the lazy dog", 20),
			("The quick brown fox jumps over the lazy dog", 14),
		};

		var height = 40 + (Int32)lines.Sum(l => l.Size * 1.6f);
		using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
		using (var canvas = new SKCanvas(bitmap))
		{
			canvas.Clear(SKColors.White);
			var y = 20f;

			foreach (var (text, size) in lines)
			{
				using var skFont = new SKFont(typeface, size) { Edging = SKFontEdging.Antialias };
				using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
				y += size * 1.3f;
				canvas.DrawText(text, 20, y, SKTextAlign.Left, skFont, paint);
				y += size * 0.3f;
			}
		}

		using var image = SKImage.FromBitmap(bitmap);
		using var png = image.Encode(SKEncodedImageFormat.Png, 100);
		return (png.ToArray(), $"{typeface.FamilyName}, {typeface.GlyphCount:N0} glyphs, weight {typeface.FontStyle.Weight}{(typeface.IsItalic ? ", italic" : String.Empty)}");
	}
}
