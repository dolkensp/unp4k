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

	private readonly PreviewKind _kind;

	private PreviewKindIs(PreviewKind kind) => this._kind = kind;

	public Object Convert(Object? value, Type targetType, Object? parameter, CultureInfo culture) => value is PreviewKind kind && kind == this._kind;

	public Object ConvertBack(Object? value, Type targetType, Object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
