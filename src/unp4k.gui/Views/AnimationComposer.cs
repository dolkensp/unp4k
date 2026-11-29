using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using unp4k.gui.ViewModels;

namespace unp4k.gui.Views;

/// <summary>
/// The animation composer: clips as blocks on lanes against a time ruler, like a music sequencer.
/// Drag a block to move it in time or to another lane; right-click it to play it backwards, add its
/// opposite after it, copy or remove it; click a block to choose it (Delete removes it); click the
/// ruler to move the playhead; Ctrl/Cmd+wheel zooms; Ctrl/Cmd+Z undoes. Clips come from the list
/// beside it (dragged, double-clicked, or added with Enter / Shift+Enter).
/// </summary>
public sealed class AnimationComposer : Control
{
	private const Double RulerHeight = 18, LaneHeight = 26, MinPixelsPerSecond = 10, MaxPixelsPerSecond = 600;

	private PreviewViewModel? _preview;
	private Double _pixelsPerSecond = 80;
	private PreviewViewModel.Placement? _dragging;
	private PreviewViewModel.Placement? _selected;
	private Boolean _dragSnapshotTaken;
	private Point _dragFrom;
	private Double _dragStart;
	private Int32 _dragLane;
	private Boolean _seeking;

	public AnimationComposer()
	{
		this.ClipToBounds = true;
		this.Focusable = true;
		Avalonia.Automation.AutomationProperties.SetName(this, "Timeline");
	}

	/// <summary>
	/// Seconds per lane width shown (zoom)
	/// </summary>
	public Double PixelsPerSecond
	{
		get => this._pixelsPerSecond;
		set { this._pixelsPerSecond = Math.Clamp(value, MinPixelsPerSecond, MaxPixelsPerSecond); this.InvalidateMeasure(); this.InvalidateVisual(); }
	}

	protected override void OnDataContextChanged(EventArgs e)
	{
		base.OnDataContextChanged(e);

		if (this._preview != null)
		{
			this._preview.PropertyChanged -= this.OnPreviewChanged;
			this._preview.Composition.CollectionChanged -= this.OnCompositionChanged;
		}

		this._preview = this.DataContext as PreviewViewModel;
		if (this._preview == null) return;

		this._preview.PropertyChanged += this.OnPreviewChanged;
		this._preview.Composition.CollectionChanged += this.OnCompositionChanged;
	}

	private void OnPreviewChanged(Object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is nameof(PreviewViewModel.AnimationFrame) or nameof(PreviewViewModel.AnimationLength)) this.InvalidateVisual();
		if (e.PropertyName == nameof(PreviewViewModel.AnimationLength)) this.InvalidateMeasure();
	}

	private void OnCompositionChanged(Object? sender, NotifyCollectionChangedEventArgs e)
	{
		if (this._selected != null && this._preview?.Composition.Contains(this._selected) != true) this._selected = null;
		if (e.NewItems != null) foreach (PreviewViewModel.Placement p in e.NewItems) p.PropertyChanged += (_, _) => this.InvalidateVisual();
		this.InvalidateMeasure();
		this.InvalidateVisual();
	}

	private Int32 Lanes => Math.Max(3, (this._preview?.Composition.Count > 0 ? this._preview.Composition.Max(p => p.Lane) : 0) + 2);

	protected override Size MeasureOverride(Size availableSize)
	{
		var seconds = Math.Max(5, (this._preview?.AnimationLength ?? 1) + 2);
		return new Size(seconds * this._pixelsPerSecond + 20, RulerHeight + this.Lanes * LaneHeight);
	}

	public Double TimeAt(Double x) => Math.Max(0, (x - 4) / this._pixelsPerSecond);
	public Int32 LaneAt(Double y) => Math.Max(0, (Int32)((y - RulerHeight) / LaneHeight));

	private Rect BlockRect(PreviewViewModel.Placement p) =>
		new(4 + p.Start * this._pixelsPerSecond, RulerHeight + p.Lane * LaneHeight + 2, Math.Max(6, p.Choice.Seconds * this._pixelsPerSecond), LaneHeight - 4);

	private PreviewViewModel.Placement? BlockAt(Point point) =>
		this._preview?.Composition.LastOrDefault(p => this.BlockRect(p).Contains(point));

	public override void Render(DrawingContext context)
	{
		var bounds = new Rect(this.Bounds.Size);
		var muted = this.FindResource("MutedText") as IBrush ?? Brushes.Gray;
		var border = this.FindResource("PaneBorder") as IBrush ?? Brushes.Gray;
		var accent = this.FindResource("AccentButtonBackground") as IBrush ?? Brushes.SteelBlue;
		var playhead = this.FindResource("Playhead") as IBrush ?? Brushes.OrangeRed;
		var text = this.FindResource("SystemControlForegroundBaseHighBrush") as IBrush ?? Brushes.White;
		var typeface = new Typeface(FontFamily.Default);

		context.FillRectangle(Brushes.Transparent, bounds);

		// Lanes
		for (var lane = 0; lane < this.Lanes; lane++)
		{
			var y = RulerHeight + lane * LaneHeight;
			if (lane % 2 == 1) context.FillRectangle(new SolidColorBrush(Color.FromArgb(18, 128, 128, 128)), new Rect(0, y, bounds.Width, LaneHeight));
			context.DrawLine(new Pen(border, 1), new Point(0, y + LaneHeight), new Point(bounds.Width, y + LaneHeight));
		}

		// Ruler: a tick a second (a label every one or more, by zoom)
		var labelEvery = this._pixelsPerSecond >= 60 ? 1 : this._pixelsPerSecond >= 25 ? 2 : 5;
		for (var second = 0; 4 + second * this._pixelsPerSecond < bounds.Width; second++)
		{
			var x = 4 + second * this._pixelsPerSecond;
			context.DrawLine(new Pen(border, 1), new Point(x, RulerHeight - 6), new Point(x, bounds.Height));
			if (second % labelEvery == 0) context.DrawText(new FormattedText($"{second}s", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10, muted), new Point(x + 2, 2));
		}

		// Blocks
		if (this._preview != null)
		{
			foreach (var p in this._preview.Composition)
			{
				var rect = this.BlockRect(p);
				var chosen = p == this._selected;
				context.DrawRectangle(new SolidColorBrush(Color.FromArgb(p == this._dragging || chosen ? (Byte)230 : (Byte)190, 70, 120, 200)), new Pen(chosen ? playhead : accent, chosen ? 2 : 1), rect, 3, 3);

				// Backwards: an arrow at the start
				var label = $"{(p.Reversed ? "◀ " : String.Empty)}{p.Choice.Label}";
				using (context.PushClip(rect.Deflate(3)))
				{
					context.DrawText(new FormattedText(label, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11, Brushes.White), new Point(rect.X + 5, rect.Y + 4));
				}
			}

			// Nothing yet: how to start
			if (this._preview.Composition.Count == 0)
			{
				var hint = new FormattedText("Double-click a clip to add it, or drag it onto a lane", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 12, muted);
				var visible = this.Parent is ScrollViewer viewer ? viewer.Viewport : bounds.Size;
				context.DrawText(hint, new Point(Math.Max(8, (visible.Width - hint.Width) / 2), RulerHeight + Math.Max(8, (Math.Min(visible.Height, bounds.Height) - RulerHeight - hint.Height) / 2)));
			}

			// Playhead
			var at = 4 + this._preview.AnimationFrame * this._pixelsPerSecond;
			context.DrawLine(new Pen(playhead, 2), new Point(at, 0), new Point(at, bounds.Height));
		}
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		if (this._preview == null) return;
		this.Focus();

		var point = e.GetPosition(this);
		var properties = e.GetCurrentPoint(this).Properties;

		// The ruler (or empty space): move the playhead
		if (point.Y < RulerHeight || (this.BlockAt(point) is null && properties.IsLeftButtonPressed))
		{
			this._selected = null;
			this._seeking = true;
			this.Seek(point.X);
			e.Pointer.Capture(this);
			return;
		}

		if (this.BlockAt(point) is not { } block) return;

		this._selected = block;
		if (properties.IsRightButtonPressed)
		{
			this.InvalidateVisual();
			this.MenuFor(block).Open(this);
			e.Handled = true;
			return;
		}

		this._dragging = block;
		this._dragFrom = point;
		this._dragStart = block.Start;
		this._dragLane = block.Lane;
		this._dragSnapshotTaken = false;
		e.Pointer.Capture(this);
		this.InvalidateVisual();
	}

	protected override void OnPointerMoved(PointerEventArgs e)
	{
		base.OnPointerMoved(e);
		var point = e.GetPosition(this);

		if (this._seeking) { this.Seek(point.X); return; }
		if (this._dragging is not { } block) return;

		// Snap to a tenth of a second, or another clip's end (within a few pixels)
		// The first real move is one undo step
		if (!this._dragSnapshotTaken)
		{
			if (Math.Abs(point.X - this._dragFrom.X) + Math.Abs(point.Y - this._dragFrom.Y) < 3) return;
			this._preview!.Snapshot();
			this._dragSnapshotTaken = true;
		}

		var start = Math.Max(0, this._dragStart + (point.X - this._dragFrom.X) / this._pixelsPerSecond);
		start = this.Snap(block, start);
		block.Start = start;
		block.Lane = Math.Max(0, this._dragLane + (Int32)Math.Round((point.Y - this._dragFrom.Y) / LaneHeight));
	}

	private Double Snap(PreviewViewModel.Placement moving, Double start)
	{
		var threshold = 6 / this._pixelsPerSecond;
		foreach (var other in this._preview!.Composition)
		{
			if (other == moving) continue;
			if (Math.Abs(start - other.End) < threshold) return other.End;
			if (Math.Abs(start - other.Start) < threshold) return other.Start;
		}

		return start;
	}

	protected override void OnPointerReleased(PointerReleasedEventArgs e)
	{
		base.OnPointerReleased(e);
		this._seeking = false;
		this._dragging = null;
		e.Pointer.Capture(null);
		this.InvalidateVisual();
	}

	protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
	{
		base.OnPointerCaptureLost(e);
		this._seeking = false;
		this._dragging = null;
	}

	protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
	{
		base.OnPointerWheelChanged(e);
		if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return;

		this.PixelsPerSecond *= Math.Pow(1.15, Math.Clamp(e.Delta.Y, -4, 4));
		e.Handled = true;
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (this._preview == null) return;

		// Delete removes the chosen block
		if (e.Key is Key.Delete or Key.Back && this._selected is { } chosen && this._dragging == null)
		{
			this._preview.Snapshot();
			this._preview.RemoveFromComposition(chosen);
			this._selected = null;
			e.Handled = true;
		}
		else if (UndoKey(e) is { } redo)
		{
			if (redo) this._preview.RedoComposition();
			else this._preview.UndoComposition();
			e.Handled = true;
		}
	}

	/// <summary>
	/// Ctrl/Cmd+Z: false (undo); with Shift, or Ctrl+Y: true (redo); null for other keys
	/// </summary>
	public static Boolean? UndoKey(KeyEventArgs e)
	{
		var command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
		if (!command) return null;
		if (e.Key == Key.Z) return e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		return e.Key == Key.Y ? true : null;
	}

	private void Seek(Double x)
	{
		if (this._preview == null) return;
		this._preview.AnimationFrame = Math.Clamp(this.TimeAt(x), 0, this._preview.AnimationLength);
	}

	private ContextMenu MenuFor(PreviewViewModel.Placement block)
	{
		var menu = new ContextMenu();

		MenuItem Item(String header, Action run)
		{
			var item = new MenuItem { Header = header };
			item.Click += (_, _) => run();
			return item;
		}

		menu.Items.Add(Item(block.Reversed ? "Play Forwards" : "Play Backwards", () => { this._preview!.Snapshot(); block.Reversed = !block.Reversed; }));
		if (block.Choice.Opposite is { } opposite)
		{
			menu.Items.Add(Item($"Add the Opposite After ({opposite.Label})", () => { this._preview!.Snapshot(); this._preview.Compose(opposite, block.End, block.Lane); }));
		}

		menu.Items.Add(Item("Copy After It", () => { this._preview!.Snapshot(); this._preview.Compose(block.Choice, block.End, block.Lane, block.Reversed); }));
		menu.Items.Add(Item("Move to the Playhead", () => { this._preview!.Snapshot(); block.Start = this._preview.AnimationFrame; }));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Remove", () => { this._preview!.Snapshot(); this._preview.RemoveFromComposition(block); }));
		return menu;
	}

	/// <summary>
	/// Adds a clip where it was dropped (a point in this control)
	/// </summary>
	public void Drop(PreviewViewModel.ClipChoice choice, Point point)
	{
		if (this._preview == null) return;

		this._preview.Snapshot();
		var placement = this._preview.Compose(choice, this.TimeAt(point.X), this.LaneAt(point.Y));
		placement.Start = this.Snap(placement, placement.Start);
	}
}
