using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using unp4k.archive.Models;

using unp4k.gui.ViewModels;

namespace unp4k.gui.Views;

/// <summary>
/// CPU 3D preview (input is handled by <see cref="ModelPreview"/>). Frames are drawn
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

	private WriteableBitmap? _bitmap;
	private Boolean _rendering;
	private Boolean _pending;

	/// <summary>
	/// Shared with the host (<see cref="ModelPreview"/>), which handles input
	/// </summary>
	public ModelCamera Camera { get; set; } = new();

	public ModelViewMode Mode { get; set; }

	/// <summary>
	/// Light the model with its interior lights (when it has any)
	/// </summary>
	public Boolean ShowLights { get; set; }

	/// <summary>
	/// How bright the interior lights are drawn (1: as authored)
	/// </summary>
	public Single LightBrightness { get; set; } = 1;

	/// <summary>
	/// While the view is being dragged, frames render at half resolution to keep up
	/// </summary>
	public Boolean Dragging { get; set; }

	static ModelView()
	{
		ClipToBoundsProperty.OverrideDefaultValue<ModelView>(true);
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (change.Property == ModelProperty || change.Property == BoundsProperty) this.RequestRender();
	}

	/// <summary>
	/// Draws the current camera and mode
	/// </summary>
	public void Refresh() => this.RequestRender();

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
		var detail = this.Dragging ? 0.5 : 1.0;
		var width = Math.Max(1, (Int32)(this.Bounds.Width * scaling * detail));
		var height = Math.Max(1, (Int32)(this.Bounds.Height * scaling * detail));
		var camera = new ModelCamera { Yaw = this.Camera.Yaw, Pitch = this.Camera.Pitch, Distance = this.Camera.Distance, Offset = this.Camera.Offset };
		var mode = this.Mode;
		var lights = this.ShowLights;
		var brightness = this.LightBrightness;

		this._rendering = true;

		BackgroundWork.Shared.Run(() =>
		{
			var pixels = new UInt32[width * height];
			ModelRenderer.Render(model, camera, width, height, pixels, mode, lights, brightness);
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
