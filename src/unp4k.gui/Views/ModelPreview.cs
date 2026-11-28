using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using unp4k.archive.Models;

namespace unp4k.gui.Views;

/// <summary>
/// The 3D preview: drag to orbit, right-drag (or middle-drag, Shift+drag) to pan, scroll to zoom,
/// double-click to reset. Shows the model with the
/// GPU view (<see cref="GlModelView"/>) when OpenGL works, else the CPU view (<see cref="ModelView"/>).
/// Once OpenGL has failed, the CPU view is used for the rest of the session; UNP4K_RENDERER=cpu
/// starts with it. Input is handled here (an OpenGL control is not hit-testable), and the camera
/// is shared, so switching renderer or view mode keeps the view.
/// </summary>
public sealed class ModelPreview : Border
{
	public static readonly StyledProperty<LoadedModel?> ModelProperty = AvaloniaProperty.Register<ModelPreview, LoadedModel?>(nameof(Model));

	public static readonly StyledProperty<ModelViewMode> ModeProperty = AvaloniaProperty.Register<ModelPreview, ModelViewMode>(nameof(Mode));

	/// <summary>
	/// Use the GPU view when it works (the default); false always uses the CPU view
	/// </summary>
	public static readonly StyledProperty<Boolean> PreferGpuProperty = AvaloniaProperty.Register<ModelPreview, Boolean>(nameof(PreferGpu), defaultValue: true);

	public static readonly DirectProperty<ModelPreview, String> RendererProperty =
		AvaloniaProperty.RegisterDirect<ModelPreview, String>(nameof(Renderer), p => p.Renderer);

	/// <summary>
	/// Why the GPU view could not be used, once it has failed (for the rest of the session)
	/// </summary>
	public static String? GpuFailure { get; private set; } = String.Equals(Environment.GetEnvironmentVariable("UNP4K_RENDERER"), "cpu", StringComparison.OrdinalIgnoreCase) ? "turned off (UNP4K_RENDERER=cpu)" : null;

	private readonly ModelCamera _camera = new();
	private String _renderer = String.Empty;
	private Point? _dragFrom;
	private Boolean _panning;

	public LoadedModel? Model
	{
		get => this.GetValue(ModelProperty);
		set => this.SetValue(ModelProperty, value);
	}

	public ModelViewMode Mode
	{
		get => this.GetValue(ModeProperty);
		set => this.SetValue(ModeProperty, value);
	}

	public Boolean PreferGpu
	{
		get => this.GetValue(PreferGpuProperty);
		set => this.SetValue(PreferGpuProperty, value);
	}

	/// <summary>
	/// Which renderer is showing the model ("GPU · OpenGL 4.1 · Apple M5", "CPU")
	/// </summary>
	public String Renderer
	{
		get => this._renderer;
		private set => this.SetAndRaise(RendererProperty, ref this._renderer, value);
	}

	/// <summary>
	/// Whether the GPU view is in use
	/// </summary>
	public Boolean IsGpu => this.Child is GlModelView;

	static ModelPreview()
	{
		FocusableProperty.OverrideDefaultValue<ModelPreview>(true);
		ClipToBoundsProperty.OverrideDefaultValue<ModelPreview>(true);
	}

	public ModelPreview()
	{
		// A background makes the whole area receive pointer input
		this.Background = Brushes.Transparent;
		this.ChooseRenderer();
	}

	private void ChooseRenderer()
	{
		if (this.PreferGpu && GpuFailure == null) this.UseGpu();
		else this.UseCpu();
	}

	private void UseGpu()
	{
		if (this.Child is GlModelView) return;

		var view = new GlModelView { Model = this.Model, Camera = this._camera, Mode = this.Mode };
		view.Failed += reason =>
		{
			GpuFailure = reason;
			Console.Error.WriteLine($"ModelPreview: GPU renderer failed ({reason}); using the CPU renderer");
			this.UseCpu();
		};

		view.Started += this.UpdateRendererName;

		this.Child = view;
		this.UpdateRendererName();
	}

	private void UseCpu()
	{
		if (this.Child is ModelView) return;

		this.Child = new ModelView { Model = this.Model, Camera = this._camera, Mode = this.Mode };
		this.UpdateRendererName();
	}

	private void UpdateRendererName()
	{
		this.Renderer = this.Child switch
		{
			GlModelView { Description: { } description } => "GPU · " + description,
			GlModelView => "GPU",
			_ when this.PreferGpu && GpuFailure != null => $"CPU (GPU unavailable: {GpuFailure})",
			_ => "CPU",
		};
	}

	private void Refresh()
	{
		switch (this.Child)
		{
			case GlModelView gpu:
				gpu.Mode = this.Mode;
				gpu.Refresh();
				break;

			case ModelView cpu:
				cpu.Mode = this.Mode;
				cpu.Dragging = this._dragFrom != null;
				cpu.Refresh();
				break;
		}

		this.UpdateRendererName();
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);

		if (change.Property == ModelProperty)
		{
			// A new paint for the same model keeps the view
			if ((change.OldValue as LoadedModel)?.Source is not { } before || before != (change.NewValue as LoadedModel)?.Source) this.ResetCamera();

			switch (this.Child)
			{
				case GlModelView gpu: gpu.Model = this.Model; break;
				case ModelView cpu: cpu.Model = this.Model; break;
			}

			this.UpdateRendererName();
		}
		else if (change.Property == ModeProperty)
		{
			this.Refresh();
		}
		else if (change.Property == PreferGpuProperty)
		{
			this.ChooseRenderer();
			this.Refresh();
		}
	}

	private void ResetCamera()
	{
		var fresh = new ModelCamera();
		this._camera.Yaw = fresh.Yaw;
		this._camera.Pitch = fresh.Pitch;
		this._camera.Distance = fresh.Distance;
		this._camera.Offset = fresh.Offset;
	}

	#region Input

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		this.Focus();

		if (e.ClickCount == 2)
		{
			this.ResetCamera();
			this.Refresh();
			return;
		}

		// Left-drag orbits; right- or middle-drag (or Shift+left) pans
		var point = e.GetCurrentPoint(this).Properties;
		this._panning = point.IsRightButtonPressed || point.IsMiddleButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Shift);

		this._dragFrom = e.GetPosition(this);
		e.Pointer.Capture(this);
		e.Handled = true;
	}

	protected override void OnPointerMoved(PointerEventArgs e)
	{
		base.OnPointerMoved(e);
		if (this._dragFrom is not { } from) return;

		var to = e.GetPosition(this);
		if (this._panning) this._camera.Pan((Single)(to.X - from.X), (Single)(to.Y - from.Y), (Single)this.Bounds.Height);
		else this._camera.Orbit((Single)(from.X - to.X) * 0.01f, (Single)(to.Y - from.Y) * 0.01f);
		this._dragFrom = to;
		this.Refresh();
	}

	protected override void OnPointerReleased(PointerReleasedEventArgs e)
	{
		base.OnPointerReleased(e);
		if (this._dragFrom == null) return;

		this._dragFrom = null;
		e.Pointer.Capture(null);

		// The CPU view drew at half resolution while dragging
		this.Refresh();
	}

	protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
	{
		base.OnPointerWheelChanged(e);
		this._camera.Zoom(e.Delta.Y > 0 ? 0.9f : 1.1f);
		this.Refresh();
		e.Handled = true;
	}

	#endregion
}
