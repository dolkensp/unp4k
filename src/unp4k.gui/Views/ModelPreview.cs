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
/// is shared, so switching renderer or view mode keeps the view. Auto-orbit turns around the
/// model until the view is handled by hand.
/// </summary>
public sealed class ModelPreview : Border
{
	public static readonly StyledProperty<LoadedModel?> ModelProperty = AvaloniaProperty.Register<ModelPreview, LoadedModel?>(nameof(Model));

	public static readonly StyledProperty<ModelViewMode> ModeProperty = AvaloniaProperty.Register<ModelPreview, ModelViewMode>(nameof(Mode));

	/// <summary>
	/// Light the model with its interior lights (when it has any)
	/// </summary>
	public static readonly StyledProperty<Boolean> ShowLightsProperty = AvaloniaProperty.Register<ModelPreview, Boolean>(nameof(ShowLights));

	public Boolean ShowLights
	{
		get => this.GetValue(ShowLightsProperty);
		set => this.SetValue(ShowLightsProperty, value);
	}

	/// <summary>
	/// How bright the interior lights are drawn (1: as authored)
	/// </summary>
	public static readonly StyledProperty<Double> LightBrightnessProperty = AvaloniaProperty.Register<ModelPreview, Double>(nameof(LightBrightness), defaultValue: 1);

	public Double LightBrightness
	{
		get => this.GetValue(LightBrightnessProperty);
		set => this.SetValue(LightBrightnessProperty, value);
	}

	/// <summary>
	/// Use the GPU view when it works (the default); false always uses the CPU view
	/// </summary>
	public static readonly StyledProperty<Boolean> PreferGpuProperty = AvaloniaProperty.Register<ModelPreview, Boolean>(nameof(PreferGpu), defaultValue: true);

	/// <summary>
	/// Turn slowly around the model until the view is dragged or panned (which turns this off; zooming does not)
	/// </summary>
	public static readonly StyledProperty<Boolean> AutoOrbitProperty =
		AvaloniaProperty.Register<ModelPreview, Boolean>(nameof(AutoOrbit), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

	/// <summary>
	/// Auto-orbit speed: about one turn every 18 seconds
	/// </summary>
	private const Double OrbitRadiansPerSecond = 0.35;

	public static readonly DirectProperty<ModelPreview, String> RendererProperty =
		AvaloniaProperty.RegisterDirect<ModelPreview, String>(nameof(Renderer), p => p.Renderer);

	public static readonly DirectProperty<ModelPreview, Boolean> IsFallbackProperty =
		AvaloniaProperty.RegisterDirect<ModelPreview, Boolean>(nameof(IsFallback), p => p.IsFallback);

	private Boolean _isFallback;

	/// <summary>
	/// The GPU was wanted but could not be used: the CPU view is drawing instead
	/// </summary>
	public Boolean IsFallback
	{
		get => this._isFallback;
		private set => this.SetAndRaise(IsFallbackProperty, ref this._isFallback, value);
	}

	/// <summary>
	/// Why the GPU view could not be used, once it has failed (for the rest of the session)
	/// </summary>
	public static String? GpuFailure { get; private set; } = String.Equals(Environment.GetEnvironmentVariable("UNP4K_RENDERER"), "cpu", StringComparison.OrdinalIgnoreCase) ? "turned off (UNP4K_RENDERER=cpu)" : null;

	private readonly ModelCamera _camera = new();
	private String _renderer = String.Empty;
	private Point? _dragFrom;
	private Boolean _panning;
	private Boolean _orbitScheduled;
	private TimeSpan? _lastFrame;

	/// <summary>
	/// The camera both renderers draw with
	/// </summary>
	public ModelCamera Camera => this._camera;

	public Boolean AutoOrbit
	{
		get => this.GetValue(AutoOrbitProperty);
		set => this.SetValue(AutoOrbitProperty, value);
	}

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

		var view = new GlModelView { Model = this.Model, Camera = this._camera, Mode = this.Mode, ShowLights = this.ShowLights, LightBrightness = (Single)this.LightBrightness };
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

		this.Child = new ModelView { Model = this.Model, Camera = this._camera, Mode = this.Mode, ShowLights = this.ShowLights, LightBrightness = (Single)this.LightBrightness };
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
		this.IsFallback = this.Child is ModelView && this.PreferGpu && GpuFailure != null;
	}

	private void Refresh()
	{
		switch (this.Child)
		{
			case GlModelView gpu:
				gpu.Mode = this.Mode;
				gpu.ShowLights = this.ShowLights;
				gpu.LightBrightness = (Single)this.LightBrightness;
				gpu.Refresh();
				break;

			case ModelView cpu:
				cpu.Mode = this.Mode;
				cpu.ShowLights = this.ShowLights;
				cpu.LightBrightness = (Single)this.LightBrightness;
				// Half resolution while moving keeps the CPU renderer smooth
				cpu.Dragging = this._dragFrom != null || this.AutoOrbit;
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
		else if (change.Property == ModeProperty || change.Property == ShowLightsProperty || change.Property == LightBrightnessProperty)
		{
			this.Refresh();
		}
		else if (change.Property == AutoOrbitProperty)
		{
			if (this.AutoOrbit) this.ScheduleOrbit();
			else this.Refresh(); // the CPU view redraws at full resolution
		}
		else if (change.Property == PreferGpuProperty)
		{
			this.ChooseRenderer();
			this.Refresh();
		}
	}

	/// <summary>
	/// Back to the starting view (double-click, F or Home, View > Reset Camera)
	/// </summary>
	public void ResetView()
	{
		this.StopOrbit();
		this.ResetCamera();
		this.Refresh();
	}

	private void ResetCamera()
	{
		var fresh = new ModelCamera();
		this._camera.Yaw = fresh.Yaw;
		this._camera.Pitch = fresh.Pitch;
		this._camera.Distance = fresh.Distance;
		this._camera.Offset = fresh.Offset;
	}

	#region Auto-orbit

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);

		// Moved into a floating window (or back): carry on turning
		if (this.AutoOrbit) this.ScheduleOrbit();
	}

	private void ScheduleOrbit()
	{
		if (this._orbitScheduled || TopLevel.GetTopLevel(this) is not { } top) return;

		this._orbitScheduled = true;
		top.RequestAnimationFrame(this.OnOrbitFrame);
	}

	private void OnOrbitFrame(TimeSpan time)
	{
		this._orbitScheduled = false;

		if (!this.AutoOrbit || TopLevel.GetTopLevel(this) == null)
		{
			this._lastFrame = null;
			return;
		}

		// Frame-rate independent: turn by the time since the last frame (capped after a stall)
		var elapsed = this._lastFrame is { } last ? Math.Min(0.1, (time - last).TotalSeconds) : 0;
		this._lastFrame = time;

		if (this.Model != null && elapsed > 0)
		{
			this._camera.Orbit((Single)(-OrbitRadiansPerSecond * elapsed), 0);
			this.Refresh();
		}

		this.ScheduleOrbit();
	}

	/// <summary>
	/// Handling the view by hand stops the auto-orbit
	/// </summary>
	private void StopOrbit()
	{
		if (!this.AutoOrbit) return;

		this.SetCurrentValue(AutoOrbitProperty, false);
		this._lastFrame = null;
	}

	#endregion

	#region Input

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		this.Focus();
		this.StopOrbit();

		if (e.ClickCount == 2)
		{
			this.ResetView();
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
		if (this._dragFrom == null) return;

		this._dragFrom = null;
		e.Pointer.Capture(null);

		// The CPU view drew at half resolution while dragging
		this.Refresh();
	}

	/// <summary>
	/// Arrows orbit (Shift+arrows pan), + and - zoom: the view can be handled from the keyboard
	/// </summary>
	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.Handled || e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return;

		var pan = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		var step = (Single)Math.Max(20, this.Bounds.Height / 20);

		switch (e.Key)
		{
			case Key.Left when pan: this._camera.Pan(step, 0, (Single)this.Bounds.Height); break;
			case Key.Right when pan: this._camera.Pan(-step, 0, (Single)this.Bounds.Height); break;
			case Key.Up when pan: this._camera.Pan(0, step, (Single)this.Bounds.Height); break;
			case Key.Down when pan: this._camera.Pan(0, -step, (Single)this.Bounds.Height); break;
			case Key.Left: this._camera.Orbit(0.12f, 0); break;
			case Key.Right: this._camera.Orbit(-0.12f, 0); break;
			case Key.Up: this._camera.Orbit(0, -0.12f); break;
			case Key.Down: this._camera.Orbit(0, 0.12f); break;
			case Key.OemPlus or Key.Add: this._camera.Zoom(0.85f); break;
			case Key.OemMinus or Key.Subtract: this._camera.Zoom(1.15f); break;
			default: return;
		}

		if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down) this.StopOrbit();
		this.Refresh();
		e.Handled = true;
	}

	protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
	{
		// Zooming keeps the orbit going (only dragging or panning takes over the view)
		base.OnPointerWheelChanged(e);
		// Trackpads send many small steps, wheels a few large ones
		this._camera.Zoom((Single)Math.Pow(1.1, -Math.Clamp(e.Delta.Y, -4, 4)));
		this.Refresh();
		e.Handled = true;
	}

	#endregion
}
