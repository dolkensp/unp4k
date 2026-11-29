using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using unp4k.gui.ViewModels;

namespace unp4k.gui.Views;

/// <summary>
/// Marks along the timeline where sounds play (a tick per cue; its tooltip lists them)
/// </summary>
public sealed class CueStrip : Control
{
	public static readonly StyledProperty<IReadOnlyList<PreviewViewModel.CueMarker>?> MarkersProperty =
		AvaloniaProperty.Register<CueStrip, IReadOnlyList<PreviewViewModel.CueMarker>?>(nameof(Markers));

	public IReadOnlyList<PreviewViewModel.CueMarker>? Markers
	{
		get => this.GetValue(MarkersProperty);
		set => this.SetValue(MarkersProperty, value);
	}

	static CueStrip() => AffectsRender<CueStrip>(MarkersProperty);

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (change.Property == MarkersProperty)
		{
			var markers = this.Markers ?? Array.Empty<PreviewViewModel.CueMarker>();
			ToolTip.SetTip(this, markers.Count == 0 ? null : String.Join("\n", markers.Take(30).Select(m => m.Label)) + (markers.Count > 30 ? $"\n… and {markers.Count - 30} more" : String.Empty));
		}
	}

	public override void Render(DrawingContext context)
	{
		context.FillRectangle(Brushes.Transparent, new Rect(this.Bounds.Size));
		if (this.Markers is not { Count: > 0 } markers) return;

		var brush = this.FindResource("Playhead") as IBrush ?? Brushes.OrangeRed;
		var pen = new Pen(brush, 2);

		// The slider's thumb travels inside a margin of about half its width
		const Double inset = 10;
		var width = Math.Max(1, this.Bounds.Width - inset * 2);
		foreach (var marker in markers)
		{
			var x = inset + marker.Position * width;
			context.DrawLine(pen, new Point(x, 1), new Point(x, this.Bounds.Height - 1));
		}
	}
}
