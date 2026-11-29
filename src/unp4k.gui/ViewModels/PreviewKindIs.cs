using System.Globalization;
using Avalonia.Data.Converters;

namespace unp4k.gui.ViewModels;

/// <summary>
/// Converters for showing the preview control that matches the preview kind
/// </summary>
public sealed class PreviewKindIs : IValueConverter
{
	public static readonly PreviewKindIs Text = new(PreviewKind.Text);
	public static readonly PreviewKindIs Image = new(PreviewKind.Image);
	public static readonly PreviewKindIs Model = new(PreviewKind.Model);
	public static readonly PreviewKindIs Hex = new(PreviewKind.Hex);
	public static readonly PreviewKindIs Error = new(PreviewKind.Error);
	public static readonly PreviewKindIs Material = new(PreviewKind.Material);
	public static readonly PreviewKindIs Audio = new(PreviewKind.Audio);
	public static readonly PreviewKindIs Flash = new(PreviewKind.Flash);

	/// <summary>
	/// The text editor shows text, and a material file's XML under its materials
	/// </summary>
	public static readonly PreviewKindIs TextOrMaterial = new(PreviewKind.Text, PreviewKind.Material, PreviewKind.Flash);

	private readonly PreviewKind[] _kinds;

	private PreviewKindIs(params PreviewKind[] kinds) => this._kinds = kinds;

	public Object Convert(Object? value, Type targetType, Object? parameter, CultureInfo culture) => value is PreviewKind kind && Array.IndexOf(this._kinds, kind) >= 0;

	public Object ConvertBack(Object? value, Type targetType, Object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
