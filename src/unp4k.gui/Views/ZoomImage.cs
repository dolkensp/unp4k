using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace unp4k.gui.Views;

/// <summary>
/// An image that fits the area until zoomed: scroll (or +/-) zooms around the pointer, drag pans,
/// double-click (or F / 0) switches between fit and 100%. A checkerboard shows transparency.
/// </summary>
public sealed class ZoomImage : Control
{
	public static readonly StyledProperty<Bitmap?> SourceProperty = AvaloniaProperty.Register<ZoomImage, Bitmap?>(nameof(Source));

	public static readonly DirectProperty<ZoomImage, String> ZoomTextProperty =
		AvaloniaProperty.RegisterDirect<ZoomImage, String>(nameof(ZoomText), z => z.ZoomText);

	private const Double MinZoom = 1 / 64.0, MaxZoom = 64;

	/// <summary>
	/// Pixels on screen per image pixel; null fits the image in the area (never enlarging it)
	/// </summary>
	private Double? _zoom;
	private Vector _offset;
	private Point? _dragFrom;
	private String _zoomText = String.Empty;
	private IBrush? _checker;

	static ZoomImage()
	{
		AffectsRender<ZoomImage>(SourceProperty);
		FocusableProperty.OverrideDefaultValue<ZoomImage>(true);
		ClipToBoundsProperty.OverrideDefaultValue<ZoomImage>(true);
	}

	public Bitmap? Source
	{
		get => this.GetValue(SourceProperty);
		set => this.SetValue(SourceProperty, value);
	}

	/// <summary>
	/// "Fit (42%)" or "200%"
	/// </summary>
	public String ZoomText
	{
		get => this._zoomText;
		private set => this.SetAndRaise(ZoomTextProperty, ref this._zoomText, value);
	}

	public IBrush? Checker
	{
		get => this._checker;
		set { this._checker = value; this.InvalidateVisual(); }
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);

		// A new image (not just another channel of the same one) starts fitted
		if (change.Property == SourceProperty && (change.OldValue as Bitmap)?.PixelSize != (change.NewValue as Bitmap)?.PixelSize) this.Fit();
		if (change.Property == SourceProperty || change.Property == BoundsProperty) this.UpdateZoomText();
	}

	private Double FitScale => this.Source is { } source && source.PixelSize.Width > 0 && source.PixelSize.Height > 0 && this.Bounds.Width > 0
		? Math.Min(1, Math.Min((this.Bounds.Width - 16) / source.PixelSize.Width, (this.Bounds.Height - 16) / source.PixelSize.Height))
		: 1;

	private Double Scale => this._zoom ?? this.FitScale;

	public void Fit()
	{
		this._zoom = null;
		this._offset = default;
		this.UpdateZoomText();
		this.InvalidateVisual();
	}

	public void ActualSize() => this.ZoomTo(1, null);

	public void ZoomBy(Double factor, Point? around = null) => this.ZoomTo(this.Scale * factor, around);

	/// <summary>
	/// Fit, or 100% if fitted
	/// </summary>
	public void ToggleFit()
	{
		if (this._zoom == null) this.ActualSize();
		else this.Fit();
	}

	private void ZoomTo(Double scale, Point? around)
	{
		var before = this.Scale;
		scale = Math.Clamp(scale, MinZoom, MaxZoom);

		// Keep the point under the pointer still
		var centre = new Point(this.Bounds.Width / 2, this.Bounds.Height / 2);
		var at = (around ?? centre) - centre - this._offset;
		this._offset += at - at * (scale / before);

		this._zoom = scale;
		this.UpdateZoomText();
		this.InvalidateVisual();
	}

	private void UpdateZoomText() => this.ZoomText = this.Source == null ? String.Empty : this._zoom == null ? $"Fit ({this.FitScale:P0})" : $"{this.Scale:P0}";

	public override void Render(DrawingContext context)
	{
		if (this.Source is not { } source) return;

		var scale = this.Scale;
		var size = new Size(source.PixelSize.Width * scale, source.PixelSize.Height * scale);
		var origin = new Point((this.Bounds.Width - size.Width) / 2, (this.Bounds.Height - size.Height) / 2) + this._offset;
		var rect = new Rect(origin, size);

		if (this._checker != null) context.FillRectangle(this._checker, rect);

		// Pixels stay sharp when enlarged (to inspect them), smooth when reduced
		var mode = scale >= 2 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality;
		using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = mode }))
		{
			context.DrawImage(source, new Rect(source.Size), rect);
		}
	}

	protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
	{
		base.OnPointerWheelChanged(e);
		if (this.Source == null) return;

		// Trackpads send many small steps, wheels a few large ones
		this.ZoomBy(Math.Pow(1.25, Math.Clamp(e.Delta.Y, -4, 4)), e.GetPosition(this));
		e.Handled = true;
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		this.Focus();

		if (e.ClickCount == 2)
		{
			this.ToggleFit();
			return;
		}

		this._dragFrom = e.GetPosition(this);
		e.Pointer.Capture(this);
		this.Cursor = new Cursor(StandardCursorType.SizeAll);
	}

	protected override void OnPointerMoved(PointerEventArgs e)
	{
		base.OnPointerMoved(e);
		if (this._dragFrom is not { } from) return;

		var to = e.GetPosition(this);
		this._offset += to - from;
		this._dragFrom = to;
		this.InvalidateVisual();
	}

	/// <summary>
	/// Capture taken away (another window, a menu): the drag ends
	/// </summary>
	protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
	{
		base.OnPointerCaptureLost(e);
		this._dragFrom = null;
	}

	protected override void OnPointerReleased(PointerReleasedEventArgs e)
	{
		base.OnPointerReleased(e);
		this._dragFrom = null;
		e.Pointer.Capture(null);
		this.Cursor = Cursor.Default;
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.Handled || this.Source == null || e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;

		switch (e.Key)
		{
			case Key.OemPlus or Key.Add: this.ZoomBy(1.25); break;
			case Key.OemMinus or Key.Subtract: this.ZoomBy(0.8); break;
			case Key.D0 or Key.NumPad0 or Key.F or Key.Home: this.Fit(); break;
			case Key.D1 or Key.NumPad1: this.ActualSize(); break;
			case Key.Left: this._offset += new Vector(40, 0); this.InvalidateVisual(); break;
			case Key.Right: this._offset -= new Vector(40, 0); this.InvalidateVisual(); break;
			case Key.Up: this._offset += new Vector(0, 40); this.InvalidateVisual(); break;
			case Key.Down: this._offset -= new Vector(0, 40); this.InvalidateVisual(); break;
			default: return;
		}

		e.Handled = true;
	}
}
