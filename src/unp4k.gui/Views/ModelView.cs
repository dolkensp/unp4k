using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using unp4k.archive.Models;

namespace unp4k.gui.Views;

/// <summary>
/// Interactive 3D preview: drag to orbit, scroll to zoom, double-click to reset. Frames are drawn
/// by the CPU renderer on a background thread; while dragging they render at half resolution, and
/// only the latest request is rendered when input arrives faster than frames.
/// </summary>
public sealed class ModelView : Control
{
	public static readonly StyledProperty<LoadedModel?> ModelProperty = AvaloniaProperty.Register<ModelView, LoadedModel?>(nameof(Model));

	public LoadedModel? Model
	{
		get => this.GetValue(ModelProperty);
		set => this.SetValue(ModelProperty, value);
	}

	private ModelCamera _camera = new();
	private WriteableBitmap? _bitmap;
	private Point? _dragFrom;
	private Boolean _rendering;
	private Boolean _pending;

	static ModelView()
	{
		FocusableProperty.OverrideDefaultValue<ModelView>(true);
		ClipToBoundsProperty.OverrideDefaultValue<ModelView>(true);
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);

		if (change.Property == ModelProperty)
		{
			this._camera = new ModelCamera();
			this.RequestRender();
		}
		else if (change.Property == BoundsProperty)
		{
			this.RequestRender();
		}
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);

		if (e.ClickCount == 2)
		{
			this._camera = new ModelCamera();
			this.RequestRender();
			return;
		}

		this._dragFrom = e.GetPosition(this);
		e.Pointer.Capture(this);
	}

	protected override void OnPointerMoved(PointerEventArgs e)
	{
		base.OnPointerMoved(e);
		if (this._dragFrom is not { } from) return;

		var to = e.GetPosition(this);
		this._camera.Orbit((Single)(from.X - to.X) * 0.01f, (Single)(to.Y - from.Y) * 0.01f);
		this._dragFrom = to;
		this.RequestRender();
	}

	protected override void OnPointerReleased(PointerReleasedEventArgs e)
	{
		base.OnPointerReleased(e);
		this._dragFrom = null;
		e.Pointer.Capture(null);
		this.RequestRender();
	}

	protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
	{
		base.OnPointerWheelChanged(e);
		this._camera.Zoom(e.Delta.Y > 0 ? 0.9f : 1.1f);
		this.RequestRender();
		e.Handled = true;
	}

	/// <summary>
	/// Renders the current view; if a frame is already in progress, one more follows it
	/// </summary>
	private void RequestRender()
	{
		if (this._rendering)
		{
			this._pending = true;
			return;
		}

		var model = this.Model;
		if (model == null || this.Bounds.Width < 2 || this.Bounds.Height < 2)
		{
			this._bitmap = null;
			this.InvalidateVisual();
			return;
		}

		var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
		var detail = this._dragFrom != null ? 0.5 : 1.0;
		var width = Math.Max(1, (Int32)(this.Bounds.Width * scaling * detail));
		var height = Math.Max(1, (Int32)(this.Bounds.Height * scaling * detail));
		var camera = new ModelCamera { Yaw = this._camera.Yaw, Pitch = this._camera.Pitch, Distance = this._camera.Distance };

		this._rendering = true;

		Task.Run(() =>
		{
			var pixels = new UInt32[width * height];
			ModelRenderer.Render(model, camera, width, height, pixels);
			return pixels;
		}).ContinueWith(task =>
		{
			Dispatcher.UIThread.Post(() =>
			{
				this._rendering = false;

				if (task.IsCompletedSuccessfully && this.Model == model) this.Present(task.Result, width, height);

				if (this._pending)
				{
					this._pending = false;
					this.RequestRender();
				}
			});
		}, TaskScheduler.Default);
	}

	private unsafe void Present(UInt32[] pixels, Int32 width, Int32 height)
	{
		if (this._bitmap == null || this._bitmap.PixelSize.Width != width || this._bitmap.PixelSize.Height != height)
		{
			this._bitmap?.Dispose();
			this._bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
		}

		using (var buffer = this._bitmap.Lock())
		{
			fixed (UInt32* source = pixels)
			{
				for (var y = 0; y < height; y++)
				{
					Buffer.MemoryCopy(source + y * width, (Byte*)buffer.Address + y * buffer.RowBytes, buffer.RowBytes, width * 4);
				}
			}
		}

		this.InvalidateVisual();
	}

	public override void Render(DrawingContext context)
	{
		if (this._bitmap != null) context.DrawImage(this._bitmap, new Rect(this._bitmap.Size), new Rect(this.Bounds.Size));
	}
}
