using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using unp4k.archive.Audio;

namespace unp4k.gui.Views;

/// <summary>
/// The sound's waveform (peaks per pixel column), with a line at the playback position
/// </summary>
public sealed class WaveformView : Control
{
	public static readonly StyledProperty<AudioClip?> ClipProperty = AvaloniaProperty.Register<WaveformView, AudioClip?>(nameof(Clip));

	/// <summary>
	/// Playback position, 0 to 1 (negative: not playing)
	/// </summary>
	public static readonly StyledProperty<Double> PositionProperty = AvaloniaProperty.Register<WaveformView, Double>(nameof(Position), -1);

	public AudioClip? Clip { get => this.GetValue(ClipProperty); set => this.SetValue(ClipProperty, value); }
	public Double Position { get => this.GetValue(PositionProperty); set => this.SetValue(PositionProperty, value); }

	private (Single Min, Single Max)[]? _peaks;

	static WaveformView()
	{
		AffectsRender<WaveformView>(ClipProperty, PositionProperty);
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (change.Property == ClipProperty || change.Property == BoundsProperty) this._peaks = null;
	}

	public override void Render(DrawingContext context)
	{
		var width = (Int32)this.Bounds.Width;
		var height = this.Bounds.Height;
		if (this.Clip is not { } clip || width < 2 || height < 2) return;

		this._peaks ??= clip.Peaks(width);
		var middle = height / 2;
		var brush = this.FindResource("AccentButtonBackground") as IBrush ?? Brushes.SteelBlue;
		var pen = new Pen(brush, 1);

		for (var x = 0; x < this._peaks.Length; x++)
		{
			var (min, max) = this._peaks[x];
			context.DrawLine(pen, new Point(x + 0.5, middle - max * middle), new Point(x + 0.5, middle - min * middle + 1));
		}

		if (this.Position >= 0)
		{
			var at = this.Position * width;
			context.DrawLine(new Pen(Brushes.OrangeRed, 1.5), new Point(at, 0), new Point(at, height));
		}
	}
}
